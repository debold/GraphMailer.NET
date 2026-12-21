using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace GraphMailer.Tests.Unit;

/// <summary>
/// Keeps docs/TEST_DOCUMENTATION.md complete: every test method in the three test projects must
/// appear there in backticks. The rows themselves (scenario, expected result) stay hand-written,
/// because they explain why a test exists, which a name alone does not.
/// </summary>
public sealed partial class TestDocumentationTests
{
    private static string RepoRoot([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    // An attribute line, optional further attribute or comment lines, then the method signature.
    [GeneratedRegex("""
        ^\s*\[(?:Fact|Theory|LiveFact)\b[^\n]*\n
        (?:\s*(?:\[|//)[^\n]*\n)*
        \s*(?:public|internal|private)?\s*(?:static\s+)?(?:async\s+)?[\w<>\[\]?]+\s+(?<name>\w+)\s*\(
        """, RegexOptions.Multiline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex TestMethod();

    [Fact]
    public void Every_test_method_is_documented()
    {
        var root = RepoRoot();
        var doc = File.ReadAllText(Path.Combine(root, "docs", "TEST_DOCUMENTATION.md"));
        var sep = Path.DirectorySeparatorChar;
        var files = Directory.GetFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"));

        var missing = new List<string>();
        var found = 0;
        foreach (var file in files)
        {
            foreach (Match m in TestMethod().Matches(File.ReadAllText(file)))
            {
                found++;
                var name = m.Groups["name"].Value;
                if (!doc.Contains($"`{name}`", StringComparison.Ordinal))
                    missing.Add($"{Path.GetRelativePath(root, file)}: {name}");
            }
        }

        found.Should().BeGreaterThan(1000, "the scan must find the test methods, or it checks nothing");
        missing.Should().BeEmpty("every test gets a row in docs/TEST_DOCUMENTATION.md");
    }
}
