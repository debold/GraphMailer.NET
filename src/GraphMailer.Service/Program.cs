using GraphMailer.Service;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Backup;
using GraphMailer.Service.Infrastructure.Certificates;
using GraphMailer.Service.Infrastructure.Encryption;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Infrastructure.Rules;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Infrastructure.Security.Amsi;
using GraphMailer.Service.Infrastructure.Smtp;
using GraphMailer.Service.Services;
using GraphMailer.Service.Infrastructure.Validation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Serilog;
using SmtpServer.Authentication;
using SmtpServer.Storage;

// Handle CLI arguments before building the host
if (args.Length > 0)
{
    return args[0].ToLowerInvariant() switch
    {
        "--install" => ServiceManager.Install(),
        "--uninstall" => ServiceManager.Uninstall(),
        "--status" => ServiceManager.Status(),
        "--harden" => InstallationHardening.RunFromSetup(),
        _ => 0
    };
}

// A service has no console, so console-only bootstrap output is lost — and everything that can go
// wrong before the configured logger exists (another instance holding the lock, an unreadable
// config, a missing key ring) would fail completely silently. The file sink keeps that visible.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(AppPaths.LogsDir, "startup-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 7)
    .CreateBootstrapLogger();

try
{
    // Machine-wide single-instance lock: a second GraphMailer.exe (e.g. started
    // manually while the Windows service is running) must not compete for the
    // SMTP ports and the mail queue. CLI commands above are exempt.
    // The grace period covers a restart: the outgoing process holds the lock until it exits, which
    // is a moment after Windows already reported the service as stopped.
    using var singleInstance = new SingleInstanceGuard("GraphMailer.Service", TimeSpan.FromSeconds(15));
    if (!singleInstance.IsPrimaryInstance)
    {
        Log.Fatal("[GraphMailer] Another instance of the GraphMailer service is already running – exiting");
        return 1;
    }

    Log.Information("[GraphMailer] Starting up... version {Version} (runtime: {Runtime})",
        BuildInfo.FileVersion, System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);

    var builder = Host.CreateApplicationBuilder(args);

    // -----------------------------------------------------------------------
    // Configuration sources (in order – later sources override earlier ones):
    //   1. C# property initialisers  (hardcoded defaults)
    //   2. appsettings.json          (bundled defaults, do not edit)
    //   3. appsettings.{env}.json    (environment-specific overrides)
    //   4. config/graphmailer.json   (user-writable overrides, ENC[...] values decrypted)
    //   5. Environment variables     (prefix: GRAPHMAILER_, __ = section separator)
    //   6. Command-line arguments
    // -----------------------------------------------------------------------

    // Restrict the data directory and the key ring before anything is read from them: both are
    // created at run time and would otherwise stay readable — and the folders writable — for
    // every local user. Repairs installations made by earlier versions on their first start.
    // Reported twice: now, for startup-*.log, and again after Build() for the main log.
    var startupNotices = new StartupNotices();
    InstallationHardening.Run((severity, message) =>
    {
        LogHardening(severity, message);
        startupNotices.Add(severity, message);
    });

    // Build a protector early – config must be decrypted before full DI is ready.
    // Uses the same Registry key ring as the protector registered below in DI.
    var configProtector = DataProtectionExtensions.BuildConfigProtector();

    var userConfigPath = AppPaths.ConfigFilePath;

    // A syntactically corrupt user config (truncated hand-edit) would otherwise throw
    // inside host.Build() on EVERY start — quarantine it and start on built-in defaults
    // (first-run provisioning below re-seeds the listeners) instead of staying down.
    var quarantined = GraphMailer.Service.Infrastructure.Config.ConfigMigrator.QuarantineIfCorrupt(userConfigPath);
    // These notices are logged before the configured logger exists, so they are kept and written
    // again to the main log (and, from Warning up, the event log) once the host is built.
    void Notice(HardeningSeverity severity, string message)
    {
        LogHardening(severity, message);
        startupNotices.Add(severity, message);
    }

    if (quarantined is not null)
        Notice(HardeningSeverity.Error,
            $"[GraphMailer] graphmailer.json contains invalid JSON and was quarantined to {quarantined} — " +
            "starting with built-in defaults. Repair the quarantined file and rename it back to restore the configuration.");

    // Migrate the config schema up to the version this build understands BEFORE it is read.
    // Backs up the original; no-op when already current. Newer-than-build is used as-is.
    var configMigration = GraphMailer.Service.Infrastructure.Config.ConfigMigrator.MigrateFile(userConfigPath, protector: configProtector);
    if (configMigration.Incompatible)
        Notice(HardeningSeverity.Error,
            $"[GraphMailer] graphmailer.json schema v{configMigration.From} is newer than this build " +
            $"(v{GraphMailer.Service.Infrastructure.Config.ConfigSchema.Current}): it was written by a newer version of GraphMailer. " +
            "The service runs with it as it is, but settings this version does not know are ignored, and the " +
            "Configuration Tool will not save it. " +
            "Install the newer version again, or restore the configuration backup from before the update (config\\backups, if there is one).");
    else if (configMigration.Migrated)
        Notice(HardeningSeverity.Information,
            $"[GraphMailer] Migrated graphmailer.json schema v{configMigration.From} → v{configMigration.To} (backup: {configMigration.BackupPath})");

    // First run (no graphmailer.json yet): seed the default listeners + IP whitelist and
    // generate/bind a self-signed TLS certificate, so the service starts with a sensible,
    // working configuration. No-op once the file exists. Must run before the config is loaded.
    GraphMailer.Service.Infrastructure.Config.FirstRunProvisioner.EnsureProvisioned(userConfigPath, configProtector);

    if (File.Exists(userConfigPath))
        Log.Information("[GraphMailer] Loading user config from {Path}", userConfigPath);
    else
        Log.Debug("[GraphMailer] No user config found at {Path} – using built-in defaults", userConfigPath);
    builder.Configuration.AddEncryptedJsonFile(userConfigPath, configProtector, optional: true, reloadOnChange: true);
    builder.Configuration.AddEnvironmentVariables(prefix: "GRAPHMAILER_");

    // Sinks and assemblies for the logging pipeline are taken from the bundled appsettings.json
    // only (see EncryptedJsonConfigurationProvider) — say so once if the user file has some.
    var ignoredLogSettings = ((IConfigurationRoot)builder.Configuration).Providers
        .OfType<EncryptedJsonConfigurationProvider>()
        .SelectMany(p => p.IgnoredSerilogSettings)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
    if (ignoredLogSettings.Count > 0)
    {
        var notice =
            "[GraphMailer] graphmailer.json contains Serilog settings that are no longer read from it and were ignored: " +
            $"{string.Join(", ", ignoredLogSettings)}. Only Serilog:MinimumLevel is taken from that file; log sinks are fixed.";
        LogHardening(HardeningSeverity.Warning, notice);
        startupNotices.Add(HardeningSeverity.Warning, notice);
    }

    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = ServiceRegistration.Name;
    });

    // A single faulted background service (e.g. a monitoring worker) must not stop
    // the whole host — the default StopHost behaviour would take SMTP relaying and
    // queue processing down with it. Faults are still logged by the hosting
    // infrastructure; SmtpRelayService and QueueProcessor additionally guard their
    // own loops. The shutdown timeout is explicit so a queue batch mid-drain has a
    // predictable stop window under the Windows SCM.
    builder.Services.Configure<HostOptions>(options =>
    {
        options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
        options.ShutdownTimeout = TimeSpan.FromSeconds(30);
    });

    // Log retention is read once here: the file sinks are built at startup, so a changed value
    // takes effect after a service restart (the ConfigTool shows its restart badge for it).
    // Retention is by age — a file older than the configured days is deleted on the next roll —
    // with a file-count cap so a log flood rolling many size-limited files cannot fill the disk.
    var logFiles = builder.Configuration.GetSection(LogFilesOptions.SectionName).Get<LogFilesOptions>()
                   ?? new LogFilesOptions();

    builder.Services.AddSerilog((services, lc) => lc
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        // rollOnFileSizeLimit: a day exceeding the size limit rolls to a _001 file
        // instead of silently dropping the rest of that day's log output.
        .WriteTo.File(
            Path.Combine(AppPaths.LogsDir, "graphmailer-.log"),
            rollingInterval: Serilog.RollingInterval.Day,
            retainedFileCountLimit: LogFilesOptions.FileCountLimit(logFiles.RetentionDays),
            retainedFileTimeLimit: LogFilesOptions.TimeLimit(logFiles.RetentionDays),
            fileSizeLimitBytes: 104_857_600,
            rollOnFileSizeLimit: true,
            outputTemplate: SmtpSessionLog.FileOutputTemplate)
        .WriteTo.File(
            Path.Combine(AppPaths.LogsDir, "error-.log"),
            rollingInterval: Serilog.RollingInterval.Day,
            retainedFileCountLimit: LogFilesOptions.FileCountLimit(logFiles.ErrorRetentionDays),
            retainedFileTimeLimit: LogFilesOptions.TimeLimit(logFiles.ErrorRetentionDays),
            fileSizeLimitBytes: 104_857_600,
            rollOnFileSizeLimit: true,
            outputTemplate: SmtpSessionLog.FileOutputTemplate,
            restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Error));

    // Register all strongly-typed options sections
    builder.Services.Configure<CertificateOptions>(builder.Configuration.GetSection(CertificateOptions.SectionName));
    builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection(SmtpOptions.SectionName));
    builder.Services.Configure<GraphApiOptions>(builder.Configuration.GetSection(GraphApiOptions.SectionName));
    builder.Services.Configure<MailQueueOptions>(builder.Configuration.GetSection(MailQueueOptions.SectionName));
    builder.Services.Configure<IpBlockingProtectionOptions>(builder.Configuration.GetSection(IpBlockingProtectionOptions.SectionName));
    builder.Services.Configure<CertificateMonitoringOptions>(builder.Configuration.GetSection(CertificateMonitoringOptions.SectionName));
    builder.Services.Configure<DiskSpaceMonitoringOptions>(builder.Configuration.GetSection(DiskSpaceMonitoringOptions.SectionName));
    builder.Services.Configure<PortMonitoringOptions>(builder.Configuration.GetSection(PortMonitoringOptions.SectionName));
    builder.Services.Configure<QueueMonitoringOptions>(builder.Configuration.GetSection(QueueMonitoringOptions.SectionName));
    builder.Services.Configure<GraphApiMonitoringOptions>(builder.Configuration.GetSection(GraphApiMonitoringOptions.SectionName));
    builder.Services.Configure<UpdateCheckOptions>(builder.Configuration.GetSection(UpdateCheckOptions.SectionName));
    builder.Services.Configure<TelemetryOptions>(builder.Configuration.GetSection(TelemetryOptions.SectionName));
    builder.Services.Configure<MetricsOptions>(builder.Configuration.GetSection(MetricsOptions.SectionName));
    builder.Services.Configure<AdminNotificationsOptions>(builder.Configuration.GetSection(AdminNotificationsOptions.SectionName));
    builder.Services.Configure<NdrOptions>(builder.Configuration.GetSection(NdrOptions.SectionName));
    builder.Services.Configure<SenderValidationOptions>(builder.Configuration.GetSection(SenderValidationOptions.SectionName));
    builder.Services.Configure<SenderRoutingOptions>(builder.Configuration.GetSection(SenderRoutingOptions.SectionName));
    builder.Services.Configure<BackupOptions>(builder.Configuration.GetSection(BackupOptions.SectionName));
    builder.Services.Configure<RecommendationOptions>(builder.Configuration.GetSection(RecommendationOptions.SectionName));
    builder.Services.Configure<MalwareScanOptions>(builder.Configuration.GetSection(MalwareScanOptions.SectionName));
    builder.Services.Configure<MessageRulesOptions>(builder.Configuration.GetSection(MessageRulesOptions.SectionName));
    builder.Services.Configure<LogFilesOptions>(builder.Configuration.GetSection(LogFilesOptions.SectionName));

    // Servers list (not a single-section option – bound directly as IList)
    builder.Services.Configure<List<SmtpServerEntry>>(builder.Configuration.GetSection("Servers"));

    // Access-control lists are each a separate top-level JSON array;
    // bind the whole config root so IOptionsMonitor reloads on file changes.
    builder.Services.Configure<SmtpAccessOptions>(builder.Configuration);

    // Validate critical options at startup
    builder.Services.AddSingleton<IValidateOptions<GraphApiOptions>, GraphApiOptionsValidator>();
    builder.Services.AddSingleton<IValidateOptions<SmtpOptions>, SmtpOptionsValidator>();
    builder.Services.AddSingleton<IValidateOptions<MalwareScanOptions>, MalwareScanOptionsValidator>();
    builder.Services.AddSingleton<IValidateOptions<MessageRulesOptions>, MessageRulesOptionsValidator>();

    // Data Protection (for dashboard encrypt/decrypt in Phase 5, same key ring as above)
    builder.Services.AddDataProtection()
        .SetApplicationName(DataProtectionExtensions.ApplicationName)
        .PersistKeysToSharedRegistry();

    // Phase 2 – Security infrastructure
    // The snapshot path is what makes the current blocks visible to the ConfigTool
    builder.Services.AddSingleton(sp => new IpBlockingService(
        sp.GetRequiredService<IOptionsMonitor<IpBlockingProtectionOptions>>(),
        sp.GetRequiredService<ILogger<IpBlockingService>>(),
        clock: null,
        snapshotPath: BlockedIpSnapshot.FilePath));
    builder.Services.AddSingleton<AuthHandler>();
    builder.Services.AddSingleton<IPasswordCaptureService, PasswordCaptureService>();
    builder.Services.AddHostedService<PasswordCaptureExpiryService>();
    builder.Services.AddSingleton<ICertificateLoader, CertificateStoreService>();
    builder.Services.AddSingleton<CertificateStoreService>();

    // Phase 2 – SmtpServer handler registrations (resolved by SmtpServer’s IServiceProvider)
    builder.Services.AddSingleton<IUserAuthenticator, SmtpUserAuthenticator>();
    builder.Services.AddSingleton<QueueStorageGuard>();
    builder.Services.AddSingleton<IMailboxFilter, SmtpMailboxFilter>();
    builder.Services.AddSingleton<IMessageStore, SmtpMessageStore>();

    // Malware scanning (AMSI). Singleton: the AMSI context is created once at startup and
    // shared, and the provider enumeration behind IsAvailable is a startup fact.
    builder.Services.AddSingleton<IMailContentScanner, AmsiContentScanner>();
    builder.Services.AddSingleton<BlockedMessageRecorder>();

    // Message rules. Stateless apart from the compiled-regex cache, so one instance serves
    // every SMTP session; the rule set itself is read per message from IOptionsMonitor.
    builder.Services.AddSingleton<MessageRuleProcessor>();

    // Phase 2 – Queue writer + SMTP relay service
    builder.Services.AddSingleton<QueueWakeSignal>();
    builder.Services.AddSingleton<MailQueueWriter>();
    builder.Services.AddSingleton<PortProbeRegistry>();

    // Whitelist, blacklist, automatic block and connection limits, applied when a client
    // connects. SmtpServer picks the listener factory up from the service provider.
    builder.Services.AddSingleton<ConnectionGate>();
    builder.Services.AddSingleton<SmtpServer.Net.IEndpointListenerFactory, GuardedEndpointListenerFactory>();
    // Registered before the SMTP and queue services on purpose: hosted services stop in reverse
    // order, so this one stops after them and also sends the batched notifications for failures
    // that happened while they were shutting down.
    builder.Services.AddHostedService<NotificationFlushOnStop>();
    builder.Services.AddHostedService<SmtpRelayService>();

    // Phase 3 – Graph API delivery
    builder.Services.AddSingleton<GraphClientProvider>();
    builder.Services.AddSingleton<IGraphApiClient, GraphApiClient>();
    builder.Services.AddSingleton<QueueActivity>();
    builder.Services.AddHostedService<QueueProcessor>();

    // Phase 3 – Tenant sender validation (MAIL FROM against tenant directory)
    builder.Services.AddSingleton<IGraphDirectoryGateway, GraphDirectoryGateway>();
    builder.Services.AddSingleton<ITenantSenderDirectory, TenantSenderDirectory>();
    builder.Services.AddSingleton<ISenderRouter, SenderRouter>();
    builder.Services.AddHostedService<SenderDirectorySyncService>();

    // Phase 4 – Metrics (concrete type also registered for MetricsCollectorService)
    builder.Services.AddSingleton<MetricsService>();
    builder.Services.AddSingleton<IMetricsService>(sp => sp.GetRequiredService<MetricsService>());
    builder.Services.AddHostedService<MetricsCollectorService>();

    // Phase 4 – Admin notifications. The alert state store is what makes every state-based
    // monitor share one notification cadence, so it must be a singleton.
    builder.Services.AddSingleton<IAlertStateStore, AlertStateStore>();
    builder.Services.AddSingleton<IAdminNotificationService, AdminNotificationService>();

    // Periodic operations report (weekly/monthly HTML email to admin recipients)
    builder.Services.AddSingleton<GraphMailer.Service.Services.Reporting.ReportDataCollector>();
    builder.Services.AddHostedService<GraphMailer.Service.Services.Reporting.ScheduledReportService>();

    // Startup integrity check: verify all ENC[...] config secrets decrypt with the
    // current Data Protection key ring (catches a key-ring/config mismatch eagerly
    // instead of failing silently at the first Graph call or SMTP login).
    builder.Services.AddHostedService<SecretIntegrityCheckService>();

    // Configuration backups: shared builder/restorer + scheduled background service.
    builder.Services.AddSingleton<IConfigBackupService>(sp =>
        new ConfigBackupService(
            sp.GetRequiredService<IDataProtectionProvider>()
              .CreateProtector(DataProtectionExtensions.ConfigPurpose)));
    builder.Services.AddHostedService<BackupBackgroundService>();

    // Phase 4 – Monitoring services
    builder.Services.AddSingleton<IGraphConnectivityProbe, GraphConnectivityProbe>();
    builder.Services.AddHostedService<CertificateMonitoringService>();
    builder.Services.AddHostedService<DiskSpaceMonitoringService>();
    builder.Services.AddHostedService<PortMonitoringService>();
    builder.Services.AddHostedService<QueueMonitoringService>();
    builder.Services.AddHostedService<GraphApiMonitoringService>();

    // Opt-in weekly GitHub release check (status file for the ConfigTool + optional admin mail)
    builder.Services.AddSingleton<GraphMailer.Service.Services.UpdateCheck.IUpdateChecker,
        GraphMailer.Service.Services.UpdateCheck.GitHubUpdateChecker>();
    builder.Services.AddHostedService<GraphMailer.Service.Services.UpdateCheck.UpdateCheckService>();

    // Opt-in anonymous telemetry: daily heartbeat + PII-free error reports to the
    // developer's Application Insights. The sink is picked up by Serilog via
    // ReadFrom.Services(...) above; it only forwards while Telemetry.Enabled is true.
    builder.Services.AddSingleton<GraphMailer.Service.Services.Telemetry.ErrorReportCollector>();
    builder.Services.AddSingleton<Serilog.Core.ILogEventSink, GraphMailer.Service.Services.Telemetry.TelemetrySink>();
    builder.Services.AddSingleton<GraphMailer.Service.Services.Telemetry.ITelemetrySender,
        GraphMailer.Service.Services.Telemetry.AppInsightsTelemetrySender>();
    builder.Services.AddHostedService<GraphMailer.Service.Services.Telemetry.TelemetryService>();

    builder.Services.AddHostedService<Worker>();

    var host = builder.Build();

    // Logged after Build() so it reaches the file sinks (the bootstrap line above is
    // console-only). Version is derived from the assembly — no manual upkeep.
    Log.Information("[GraphMailer] GraphMailer service {Version} ({InformationalVersion}) starting on {Machine}",
        BuildInfo.FileVersion, BuildInfo.InformationalVersion, Environment.MachineName);

    // What was found before the configured logger existed, repeated where an operator reads.
    startupNotices.Replay(LogHardening);

    // The scanner reports its own state from its constructor — the providers it found, or a loud
    // error when none is registered. Resolved here rather than left to the first SMTP session, so
    // that report lands in the startup log where an operator looks right after enabling scanning;
    // otherwise a machine that receives no mail for a day looks identical to a working one.
    // Skipped when scanning is off: initialising AMSI then would be wasted work, and the
    // "no provider registered" error would be an alarm about a feature nobody switched on.
    if (host.Services.GetRequiredService<IOptionsMonitor<MalwareScanOptions>>().CurrentValue.Mode
        != MalwareScanMode.Off)
    {
        _ = host.Services.GetRequiredService<IMailContentScanner>();
    }

    // Folders outside the data directory are the operator's: reported when open to ordinary
    // users, never changed.
    InstallationHardening.WarnAboutExternalDirectory(
        "MailQueue.MailDir",
        host.Services.GetRequiredService<IOptionsMonitor<MailQueueOptions>>().CurrentValue.MailDir,
        LogHardening);
    InstallationHardening.WarnAboutExternalDirectory(
        "Backup.Directory",
        host.Services.GetRequiredService<IOptionsMonitor<BackupOptions>>().CurrentValue.Directory,
        LogHardening);

    host.Run();

    return 0;
}
catch (KeyRingUnavailableException ex)
{
    // No file-key fallback by design: an unreachable shared key ring means no ENC[...] secret can be
    // decrypted, so the service is non-functional. Fail loudly with an actionable message rather than
    // start with silently-broken secrets. The service runs as SYSTEM, which always reaches HKLM.
    Log.Fatal(ex, "[GraphMailer] Cannot access the shared Data Protection key ring — the service must run as SYSTEM (or elevated)");
    return 1;
}
catch (Exception ex)
{
    Log.Fatal(ex, "[GraphMailer] Terminated unexpectedly");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

static void LogHardening(HardeningSeverity severity, string message)
{
    switch (severity)
    {
        case HardeningSeverity.Error: Log.Error("{Message:l}", message); break;
        case HardeningSeverity.Warning: Log.Warning("{Message:l}", message); break;
        default: Log.Information("{Message:l}", message); break;
    }
}
