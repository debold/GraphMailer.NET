using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Certificates;
using GraphMailer.Service.Infrastructure.Encryption;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Infrastructure.Rules;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Infrastructure.Security.Amsi;
using GraphMailer.Service.Infrastructure.Smtp;
using GraphMailer.Service.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Kiota.Abstractions.Authentication;
using Serilog;
using SmtpServer.Authentication;
using SmtpServer.Storage;

namespace GraphMailer.PerfHarness;

internal sealed record ServeSettings(
    string WorkDir,
    int Port,
    bool StartTls,
    int GraphLatencyMs,
    double GraphBandwidthMbit,
    double ThrottleRate,
    int RetryAfterSeconds,
    int BatchSize,
    int PollingSeconds,
    bool ArchiveSent,
    string LogLevel,
    int MaxConnections,
    int MaxConnectionsPerIp,
    long MaxSizeBytes,
    bool QueueProcessor,
    bool NoDelay = false);

/// <summary>
/// The service's mail path, registered as in Program.cs: SMTP listener with connection gate,
/// message store, queue writer, QueueProcessor, the real GraphApiClient (fed a GraphServiceClient
/// whose transport is <see cref="FakeGraphHandler"/>), MetricsService on SQLite and the metrics
/// collector, Serilog file logging. Left out: Windows-only parts (registry key ring, certificate
/// store, AMSI, event log) and the monitoring/report/update/telemetry workers, which do not sit
/// on the mail path.
/// </summary>
internal static class ServiceUnderTest
{
    public static (IHost Host, FakeGraphHandler Graph, X509Certificate2? Cert) Build(ServeSettings s)
    {
        Directory.CreateDirectory(s.WorkDir);
        var mailDir = Path.Combine(s.WorkDir, "mail");
        var keysDir = Directory.CreateDirectory(Path.Combine(s.WorkDir, "keys"));

        var config = new Dictionary<string, string?>
        {
            ["Serilog:MinimumLevel:Default"] = s.LogLevel,
            ["Serilog:MinimumLevel:Override:Microsoft"] = "Warning",
            ["Serilog:MinimumLevel:Override:System"] = "Warning",
            ["MailQueue:MailDir"] = mailDir,
            ["MailQueue:BatchSize"] = s.BatchSize.ToString(),
            ["MailQueue:PollingIntervalSeconds"] = s.PollingSeconds.ToString(),
            ["MailQueue:ArchiveSentEmails"] = s.ArchiveSent ? "true" : "false",
            ["Metrics:BasePath"] = s.WorkDir,
            ["Servers:0:Name"] = "Perf",
            ["Servers:0:Port"] = s.Port.ToString(),
            ["Servers:0:Mode"] = s.StartTls ? "StartTls" : "Plain",
            ["Servers:0:AuthRequired"] = "false",
            ["Smtp:MaxConnections"] = s.MaxConnections.ToString(),
            ["Smtp:MaxConnectionsPerIp"] = s.MaxConnectionsPerIp.ToString(),
            ["Smtp:MaxSizeBytes"] = s.MaxSizeBytes.ToString(),
            ["Smtp:Banner"] = "perf.local",
            ["IpWhitelist:0"] = "127.0.0.1",
            ["GraphApi:TenantId"] = "00000000-0000-0000-0000-000000000001",
            ["GraphApi:ClientId"] = "00000000-0000-0000-0000-000000000002",
            ["GraphApi:ClientSecret"] = "perf-harness-secret",
            ["MalwareScan:Mode"] = "Off",
            ["MessageRules:Enabled"] = "false",
            ["AdminNotifications:Enabled"] = "false",
            ["SenderValidation:Enabled"] = "false",
        };

        var graph = new FakeGraphHandler(s.GraphLatencyMs, s.GraphBandwidthMbit, s.ThrottleRate, s.RetryAfterSeconds);
        X509Certificate2? cert = s.StartTls ? CreateCertificate() : null;

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(config);
        builder.Logging.ClearProviders();

        builder.Services.Configure<HostOptions>(o =>
        {
            o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
            o.ShutdownTimeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddSerilog((services, lc) => lc
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .WriteTo.File(Path.Combine(s.WorkDir, "logs", "graphmailer-.log"),
                rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 104_857_600, rollOnFileSizeLimit: true)
            .WriteTo.File(Path.Combine(s.WorkDir, "logs", "error-.log"),
                rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 104_857_600, rollOnFileSizeLimit: true,
                restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Error));

        var c = builder.Configuration;
        var sv = builder.Services;
        sv.Configure<CertificateOptions>(c.GetSection(CertificateOptions.SectionName));
        sv.Configure<SmtpOptions>(c.GetSection(SmtpOptions.SectionName));
        sv.Configure<GraphApiOptions>(c.GetSection(GraphApiOptions.SectionName));
        sv.Configure<MailQueueOptions>(c.GetSection(MailQueueOptions.SectionName));
        sv.Configure<IpBlockingProtectionOptions>(c.GetSection(IpBlockingProtectionOptions.SectionName));
        sv.Configure<MetricsOptions>(c.GetSection(MetricsOptions.SectionName));
        sv.Configure<AdminNotificationsOptions>(c.GetSection(AdminNotificationsOptions.SectionName));
        sv.Configure<NdrOptions>(c.GetSection(NdrOptions.SectionName));
        sv.Configure<SenderValidationOptions>(c.GetSection(SenderValidationOptions.SectionName));
        sv.Configure<SenderRoutingOptions>(c.GetSection(SenderRoutingOptions.SectionName));
        sv.Configure<MalwareScanOptions>(c.GetSection(MalwareScanOptions.SectionName));
        sv.Configure<MessageRulesOptions>(c.GetSection(MessageRulesOptions.SectionName));
        sv.Configure<List<SmtpServerEntry>>(c.GetSection("Servers"));
        sv.Configure<SmtpAccessOptions>(c);

        sv.AddDataProtection()
            .SetApplicationName(DataProtectionExtensions.ApplicationName)
            .PersistKeysToFileSystem(keysDir);

        sv.AddSingleton<IpBlockingService>();
        sv.AddSingleton<AuthHandler>();
        sv.AddSingleton<IPasswordCaptureService, PasswordCaptureService>();
        sv.AddSingleton<ICertificateLoader>(new FixedCertificateLoader(cert));
        sv.AddSingleton<IUserAuthenticator, SmtpUserAuthenticator>();
        sv.AddSingleton<IMailboxFilter, SmtpMailboxFilter>();
        sv.AddSingleton<IMessageStore, SmtpMessageStore>();
        sv.AddSingleton<IMailContentScanner>(new NoScanner());
        sv.AddSingleton<BlockedMessageRecorder>();
        sv.AddSingleton<MessageRuleProcessor>();
        sv.AddSingleton<QueueWakeSignal>();
        sv.AddSingleton<MailQueueWriter>();
        sv.AddSingleton<PortProbeRegistry>();
        sv.AddSingleton<ConnectionGate>();
        if (s.NoDelay)
            sv.AddSingleton<SmtpServer.Net.IEndpointListenerFactory>(sp => new GuardedEndpointListenerFactory(
                new NoDelayListenerFactory(), sp.GetRequiredService<ConnectionGate>(), sp.GetRequiredService<PortProbeRegistry>(),
                sp.GetRequiredService<IMetricsService>(), sp.GetRequiredService<ILogger<GuardedEndpointListenerFactory>>(), TimeProvider.System));
        else
            sv.AddSingleton<SmtpServer.Net.IEndpointListenerFactory, GuardedEndpointListenerFactory>();
        sv.AddHostedService<SmtpRelayService>();

        sv.AddSingleton(sp => InjectFakeGraph(new GraphClientProvider(
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GraphClientProvider>>()), graph, c));
        sv.AddSingleton<IGraphApiClient, GraphApiClient>();
        if (s.QueueProcessor)
            sv.AddHostedService<QueueProcessor>();

        sv.AddSingleton<ITenantSenderDirectory>(new PermissiveSenderDirectory());
        sv.AddSingleton<ISenderRouter>(new PassthroughSenderRouter());

        sv.AddSingleton<MetricsService>();
        sv.AddSingleton<IMetricsService>(sp => sp.GetRequiredService<MetricsService>());
        sv.AddHostedService<MetricsCollectorService>();

        sv.AddSingleton<IAlertStateStore>(sp => new AlertStateStore(Path.Combine(s.WorkDir, "alert-state.json"),
            sp.GetRequiredService<ILogger<AlertStateStore>>()));
        sv.AddSingleton<IAdminNotificationService, AdminNotificationService>();

        return (builder.Build(), graph, cert);
    }

    /// <summary>
    /// GraphClientProvider builds its client from the credentials; the harness hands it one that
    /// talks to the fake instead, under the cache key the provider itself would compute.
    /// </summary>
    private static GraphClientProvider InjectFakeGraph(GraphClientProvider provider, FakeGraphHandler handler, IConfiguration c)
    {
        var http = GraphClientFactory.Create(finalHandler: handler);
        var client = new GraphServiceClient(http, new AnonymousAuthenticationProvider(), "https://graph.microsoft.com/v1.0");
        var secretHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c["GraphApi:ClientSecret"]!)));
        var key = $"{c["GraphApi:TenantId"]}:{c["GraphApi:ClientId"]}:secret:{secretHash}";
        var t = typeof(GraphClientProvider);
        t.GetField("_graphClient", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(provider, client);
        t.GetField("_currentConfigKey", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(provider, key);
        return provider;
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        san.AddDnsName("localhost");
        req.CertificateExtensions.Add(san.Build());
        using var temp = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(temp.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable);
    }

    private sealed class FixedCertificateLoader(X509Certificate2? cert) : ICertificateLoader
    {
        public X509Certificate2? LoadCertificate() => cert;
        public bool IsConfigured() => cert is not null;
    }

    private sealed class NoScanner : IMailContentScanner
    {
        public bool IsAvailable => false;
        public IReadOnlyList<AmsiProvider> Providers => [];
        public Task<ScanResult> ScanAsync(ReadOnlyMemory<byte> eml, string messageId, CancellationToken ct = default)
            => Task.FromResult(ScanResult.Unavailable());
    }

    private sealed class PermissiveSenderDirectory : ITenantSenderDirectory
    {
        public Task<SenderLookupResult> ValidateAsync(string address, CancellationToken ct = default)
            => Task.FromResult(SenderLookupResult.Valid);
        public bool TryResolveGraphUserKey(string address, out string graphUserKey) { graphUserKey = ""; return false; }
        public bool TryResolveSender(string address, out string graphUserKey, out TenantRecipientKind kind)
        { graphUserKey = ""; kind = TenantRecipientKind.Mailbox; return false; }
        public IReadOnlyList<TenantUser> Recipients() => [];
        public IReadOnlyList<string> MailDomains() => [];
        public Task<SenderDirectoryRefreshResult> RefreshAsync(CancellationToken ct = default)
            => Task.FromResult(new SenderDirectoryRefreshResult(true, 0, 0, null));
    }

    private sealed class PassthroughSenderRouter : ISenderRouter
    {
        public SenderRoute Resolve(string envelopeFrom) => new(envelopeFrom, false, null, false, "perf passthrough");
        public void MarkMailboxUnavailable(string envelopeFrom) { }
        public bool HasExplicitRoute(string envelopeFrom) => false;
    }
}
