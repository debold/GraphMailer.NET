using System.IO;
using System.Reflection;
using System.Text.Json;

namespace GraphMailer.UiSnapshots;

/// <summary>
/// Combines two render runs into a static site: index.html (viewer), data.js (the pairs) and the
/// images under before/ and after/. Pairs are matched by shot id; byte-identical PNGs count as
/// unchanged.
/// </summary>
internal static class CompareSite
{
    public static int Build(string beforeDir, string afterDir, string outDir, string beforeLabel, string afterLabel)
    {
        // Same run on both sides (no baseline yet): show it once instead of twice.
        var single = Path.GetFullPath(beforeDir).TrimEnd('\\', '/') == Path.GetFullPath(afterDir).TrimEnd('\\', '/');
        var before = single ? new Manifest() : Load(beforeDir);
        var after = Load(afterDir);
        Directory.CreateDirectory(outDir);

        var ids = before.Shots.Select(s => s.Id)
            .Concat(after.Shots.Select(s => s.Id).Where(id => before.Shots.All(b => b.Id != id)))
            .ToList();

        var pairs = new List<object>();
        foreach (var id in ids)
        {
            var b = before.Shots.FirstOrDefault(s => s.Id == id);
            var a = after.Shots.FirstOrDefault(s => s.Id == id);
            var meta = a ?? b!;
            var bFile = Copy(beforeDir, b, outDir, "before");
            var aFile = Copy(afterDir, a, outDir, "after");

            string state;
            if (b?.Error is not null || a?.Error is not null) state = "error";
            else if (single) state = "same";
            else if (b is null) state = "new";
            else if (a is null) state = "removed";
            else if (bFile is not null && aFile is not null &&
                     File.ReadAllBytes(Path.Combine(outDir, bFile)).AsSpan()
                         .SequenceEqual(File.ReadAllBytes(Path.Combine(outDir, aFile)))) state = "same";
            else state = "changed";

            pairs.Add(new
            {
                id,
                group = meta.Group,
                scene = meta.Scene,
                variant = meta.Variant,
                state,
                note = meta.Note,
                before = b is null ? null : new { file = bFile, w = b.Width, h = b.Height, error = b.Error },
                after = a is null ? null : new { file = aFile, w = a.Width, h = a.Height, error = a.Error },
            });
        }

        var data = new
        {
            beforeLabel,
            afterLabel,
            beforeInfo = single ? "" : before.Label,
            afterInfo = after.Label,
            generatedAtUtc = DateTime.UtcNow,
            scale = after.Scale,
            pairs,
        };
        File.WriteAllText(Path.Combine(outDir, "data.js"),
            "window.GALLERY = " + JsonSerializer.Serialize(data, Manifest.JsonOptions) + ";\n");

        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in new[] { "index.html" })
        {
            using var src = asm.GetManifestResourceStream("compare/" + name)
                ?? throw new InvalidOperationException($"embedded compare/{name} missing");
            using var dst = File.Create(Path.Combine(outDir, name));
            src.CopyTo(dst);
        }

        Console.WriteLine($"{pairs.Count} pairs → {outDir}");
        return 0;
    }

    private static Manifest Load(string dir)
        => JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")), Manifest.JsonOptions)
           ?? throw new InvalidOperationException($"{dir}/manifest.json is empty");

    private static string? Copy(string fromDir, ShotResult? shot, string outDir, string side)
    {
        if (shot?.File is null) return null;
        var src = Path.Combine(fromDir, shot.File);
        if (!File.Exists(src)) return null;
        var rel = side + "/" + shot.File;
        var dst = Path.Combine(outDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Copy(src, dst, overwrite: true);
        return rel;
    }
}
