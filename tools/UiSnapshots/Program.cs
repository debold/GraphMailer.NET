using System.IO;
using System.Text.Json;

namespace GraphMailer.UiSnapshots;

/// <summary>
/// Two commands:
/// <list type="bullet">
///   <item><c>render --out DIR [--only TEXT] [--scale 1.5] [--label TEXT]</c> renders every scene of
///   <see cref="Catalog"/> into DIR (PNG files plus <c>manifest.json</c>).</item>
///   <item><c>compare --before DIR --after DIR --out DIR</c> combines two render runs into a static
///   comparison site (index.html, the images and data.js).</item>
/// </list>
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: render --out DIR [--only TEXT] [--scale N] [--label TEXT] [--variant FILE.xaml]");
            Console.Error.WriteLine("       compare --before DIR --after DIR --out DIR [--before-label T] [--after-label T] [--variants key=Label=DIR;...]");
            return 2;
        }

        var options = ParseOptions(args.Skip(1));
        return args[0] switch
        {
            "render" => Render(options),
            "compare" => CompareSite.Build(
                Required(options, "before"), Required(options, "after"), Required(options, "out"),
                options.GetValueOrDefault("before-label") ?? "Vorher",
                options.GetValueOrDefault("after-label") ?? "Nachher",
                ParseVariants(options.GetValueOrDefault("variants"))),
            _ => Fail($"unknown command '{args[0]}'"),
        };
    }

    /// <summary>"key=Label=DIR;key2=Label 2=DIR2" → extra after-runs for the comparison.</summary>
    private static List<(string Key, string Label, string Dir)> ParseVariants(string? spec)
        => string.IsNullOrWhiteSpace(spec) || spec == "true" ? []
            : [.. spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => part.Split('=', 3))
                .Select(p => p.Length == 3 ? (p[0], p[1], p[2]) : throw new ArgumentException($"bad --variants entry '{string.Join('=', p)}'"))];

    private static int Render(Dictionary<string, string> options)
    {
        var outDir = Path.GetFullPath(Required(options, "out"));
        Directory.CreateDirectory(outDir);
        var scale = double.Parse(options.GetValueOrDefault("scale") ?? "1.5", System.Globalization.CultureInfo.InvariantCulture);
        var only = options.GetValueOrDefault("only");

        // Must happen before anything touches AppPaths: its base directory is read once, from
        // this variable, and every page reads config, metrics and logs through it.
        var dataDir = Path.Combine(Path.GetTempPath(), "graphmailer-uisnapshots-" + Guid.NewGuid().ToString("N")[..8]);
        Environment.SetEnvironmentVariable("GRAPHMAILER_DATA_DIR", dataDir);
        DemoData.Seed(dataDir);
        Console.WriteLine($"Demo data: {dataDir}");
        Console.WriteLine($"Screen: {System.Windows.SystemParameters.PrimaryScreenWidth}x{System.Windows.SystemParameters.PrimaryScreenHeight}, work area {System.Windows.SystemParameters.WorkArea}, high contrast {System.Windows.SystemParameters.HighContrast}");

        // Application.Run is never called (see SceneContext.App), so nothing installs the
        // dispatcher's synchronization context — without it every "await" in the pages resumes
        // on a pool thread and touches the UI from there.
        SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));

        var results = new List<ShotResult>();
        // A design variant: a loose ResourceDictionary merged over the app's themes.
        var variant = options.GetValueOrDefault("variant");
        using (var ctx = new SceneContext(outDir, scale, results, variant is null ? null : Path.GetFullPath(variant)))
        {
            foreach (var scene in Catalog.All())
            {
                if (only is not null && !scene.Id.Contains(only, StringComparison.OrdinalIgnoreCase))
                    continue;
                ctx.Run(scene);
            }
        }

        var manifest = new Manifest
        {
            Label = options.GetValueOrDefault("label") ?? "",
            GeneratedAtUtc = DateTime.UtcNow,
            Scale = scale,
            Shots = results,
        };
        File.WriteAllText(Path.Combine(outDir, "manifest.json"),
            JsonSerializer.Serialize(manifest, Manifest.JsonOptions));

        var failed = results.Count(r => r.Error is not null);
        Console.WriteLine($"{results.Count} shots, {failed} with errors → {outDir}");
        return 0;   // errors are reported per shot; the comparison page shows them
    }

    private static Dictionary<string, string> ParseOptions(IEnumerable<string> args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? key = null;
        foreach (var a in args)
        {
            if (a.StartsWith("--", StringComparison.Ordinal)) { key = a[2..]; dict[key] = "true"; }
            else if (key is not null) { dict[key] = a; key = null; }
        }
        return dict;
    }

    private static string Required(Dictionary<string, string> options, string key)
        => options.TryGetValue(key, out var v) ? v : throw new ArgumentException($"--{key} is required");

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}

/// <summary>What one render run produced: written as manifest.json next to the images.</summary>
internal sealed class Manifest
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string Label { get; init; } = "";
    public DateTime GeneratedAtUtc { get; init; }
    public double Scale { get; init; }
    public List<ShotResult> Shots { get; init; } = [];
}

/// <summary>One image (or one failed attempt at one).</summary>
internal sealed class ShotResult
{
    /// <summary>Stable id, e.g. <c>page/smtp/full</c>; pairs the before and after image.</summary>
    public string Id { get; init; } = "";
    /// <summary>"Seiten", "Dialoge" or "Meldungen".</summary>
    public string Group { get; init; } = "";
    /// <summary>Scene title, e.g. "Servers &amp; TLS".</summary>
    public string Scene { get; init; } = "";
    /// <summary>Variant within the scene, e.g. "Fenster", "Ganze Seite", "Tab: Overview".</summary>
    public string Variant { get; init; } = "";
    public string? File { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? Note { get; set; }
    public string? Error { get; set; }
}
