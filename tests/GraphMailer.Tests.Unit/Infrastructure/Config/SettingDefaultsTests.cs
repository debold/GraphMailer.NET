using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Config;

namespace GraphMailer.Tests.Unit.Infrastructure.Config;

/// <summary>
/// A default value lives in three places: the service's <c>*Options</c> class, the Configuration
/// Tool's <see cref="ConfigDocument"/> section and the shipped <c>appsettings.json</c>. These tests
/// compare them, so a default changed in one place fails the build instead of behaving
/// differently depending on whether the Configuration Tool has saved the file.
/// </summary>
public sealed class SettingDefaultsTests
{
    private static readonly ConfigDocument Doc = new();

    /// <summary>ConfigDocument section and the options class it is saved as, where the property names match.</summary>
    public static TheoryData<string, object, object> SectionsWithMatchingNames => new()
    {
        { nameof(ConfigDocument.GraphApi), Doc.GraphApi, new GraphApiOptions() },
        { nameof(ConfigDocument.Smtp), Doc.Smtp, new SmtpOptions() },
        { nameof(ConfigDocument.Certificate), Doc.Certificate, new CertificateOptions() },
        { nameof(ConfigDocument.MailQueue), Doc.MailQueue, new MailQueueOptions() },
        { nameof(ConfigDocument.MalwareScan), Doc.MalwareScan, new MalwareScanOptions() },
        { nameof(ConfigDocument.MessageRules), Doc.MessageRules, new MessageRulesOptions() },
        { nameof(ConfigDocument.Metrics), Doc.Metrics, new MetricsOptions() },
        { nameof(ConfigDocument.Ndr), Doc.Ndr, new NdrOptions() },
        { nameof(ConfigDocument.SenderValidation), Doc.SenderValidation, new SenderValidationOptions() },
        { nameof(ConfigDocument.SenderRouting), Doc.SenderRouting, new SenderRoutingOptions() },
        { nameof(ConfigDocument.Backup), Doc.Backup, new BackupOptions() },
        { nameof(ConfigDocument.Logging), Doc.Logging, new LogFilesOptions() },
        { nameof(ConfigDocument.IpBlocking), Doc.IpBlocking, new IpBlockingProtectionOptions() },
    };

    private static bool IsSimple(Type t) => t.IsPrimitive || t == typeof(string) || t.IsEnum;

    /// <summary>Some sections prefix their properties with the page (NdrEnabled, SvEnabled, SrEnabled).</summary>
    private static readonly string[] SectionPrefixes = ["Ndr", "Sv", "Sr"];

    private static PropertyInfo? OptionsProperty(Type options, string docName)
        => options.GetProperty(docName)
           ?? SectionPrefixes.Where(prefix => docName.Length > prefix.Length && docName.StartsWith(prefix, StringComparison.Ordinal))
                .Select(prefix => options.GetProperty(docName[prefix.Length..]))
                .FirstOrDefault(p => p is not null);

    [Theory]
    [MemberData(nameof(SectionsWithMatchingNames))]
    public void ConfigDocument_and_options_have_the_same_defaults(string section, object docSection, object options)
    {
        var compared = 0;
        foreach (var p in docSection.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var o = OptionsProperty(options.GetType(), p.Name);
            if (o is null || o.PropertyType != p.PropertyType || !IsSimple(p.PropertyType)) continue;
            compared++;
            p.GetValue(docSection).Should().Be(o.GetValue(options), $"{section}.{p.Name} has one default");
        }
        compared.Should().BeGreaterThan(0, $"{section} must share at least one setting with its options class");
    }

    [Fact]
    public void Monitoring_defaults_match_the_monitoring_options()
    {
        var m = Doc.Monitoring;
        var cert = new CertificateMonitoringOptions();
        var disk = new DiskSpaceMonitoringOptions();
        var port = new PortMonitoringOptions();
        var graph = new GraphApiMonitoringOptions();

        m.CertMonitoringEnabled.Should().Be(cert.Enabled);
        m.CertCheckIntervalHours.Should().Be(cert.CheckIntervalHours);
        m.CertWarnDays.Should().Be(cert.WarningThresholdDays);
        m.DiskMonitoringEnabled.Should().Be(disk.Enabled);
        m.DiskCheckIntervalMinutes.Should().Be(disk.CheckIntervalMinutes);
        m.DiskWarnPct.Should().Be(disk.ThresholdPercent);
        m.PortMonitoringEnabled.Should().Be(port.Enabled);
        m.PortCheckIntervalMinutes.Should().Be(port.CheckIntervalMinutes);
        m.PortOutageThresholdMinutes.Should().Be(port.OutageAlertThresholdMinutes);
        m.GraphMonitoringEnabled.Should().Be(graph.Enabled);
        m.GraphCheckIntervalMinutes.Should().Be(graph.CheckIntervalMinutes);
    }

    private static string ServiceDir([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "..", "src", "GraphMailer.Service"));

    [Theory]
    [MemberData(nameof(SectionsWithMatchingNames))]
    public void Appsettings_values_match_the_options_defaults(string section, object docSection, object options)
    {
        _ = docSection;
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(ServiceDir(), "appsettings.json")),
            documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        var sectionName = options.GetType().GetField("SectionName")?.GetValue(null) as string;
        sectionName.Should().NotBeNull($"{options.GetType().Name} names its configuration section");

        foreach (var o in options.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!IsSimple(o.PropertyType) || o.PropertyType.IsEnum) continue;
            if (json[sectionName!]?[o.Name] is not JsonValue value) continue;
            object? shipped = Type.GetTypeCode(o.PropertyType) switch
            {
                TypeCode.Int32 => value.GetValue<int>(),
                TypeCode.Int64 => value.GetValue<long>(),
                TypeCode.Double => value.GetValue<double>(),
                TypeCode.Boolean => value.GetValue<bool>(),
                TypeCode.String => value.GetValue<string>(),
                _ => null,
            };
            if (shipped is null) continue;
            shipped.Should().Be(o.GetValue(options), $"appsettings.json {sectionName}:{o.Name} is the shipped default ({section})");
        }
    }
}
