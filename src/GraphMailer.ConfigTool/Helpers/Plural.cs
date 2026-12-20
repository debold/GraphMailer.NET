namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Counted nouns for visible texts: "1 rule", "3 rules". Replaces the "rule(s)" spelling, which
/// reads as a form and not as a sentence.
/// </summary>
internal static class Plural
{
    /// <summary>The number with its noun: <c>Of(1, "rule", "rules")</c> gives "1 rule".</summary>
    internal static string Of(long count, string one, string many)
        => $"{count:N0} {(count == 1 ? one : many)}";

    /// <summary>Only the noun, for texts that place the number themselves.</summary>
    internal static string Noun(long count, string one, string many)
        => count == 1 ? one : many;
}
