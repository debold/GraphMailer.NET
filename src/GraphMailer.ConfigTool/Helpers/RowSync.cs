using System.Collections.ObjectModel;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Brings a shown list up to date in place instead of replacing it: rows that stay keep their
/// row containers, so the focused cell, the screen reader's position and the scroll position
/// survive a refresh (Logs). Rows are matched by value equality.
/// </summary>
internal static class RowSync
{
    /// <summary>
    /// Turns <paramref name="shown"/> into <paramref name="target"/> with inserts and removals.
    /// Returns false without touching <paramref name="shown"/> when that would take more than
    /// <paramref name="maxChanges"/> steps (a new filter, another file): then a fresh list is
    /// cheaper than thousands of change notifications.
    /// </summary>
    internal static bool TryApply<T>(ObservableCollection<T> shown, IReadOnlyList<T> target, int maxChanges)
    {
        var plan = Plan(shown, target, maxChanges);
        if (plan is null) return false;
        foreach (var (index, removeCount, insert) in plan)
        {
            for (var i = 0; i < removeCount; i++) shown.RemoveAt(index);
            if (insert is not null) shown.Insert(index, insert);
        }
        return true;
    }

    /// <summary>The steps (index, rows to remove there, row to insert there), or null if too many.</summary>
    internal static List<(int Index, int Remove, T? Insert)>? Plan<T>(IReadOnlyList<T> shown, IReadOnlyList<T> target, int maxChanges)
    {
        var comparer = EqualityComparer<T>.Default;
        var work = new List<T>(shown);
        var steps = new List<(int, int, T?)>();
        var changes = 0;
        var at = 0;
        foreach (var row in target)
        {
            if (at < work.Count && comparer.Equals(work[at], row))
            {
                at++;
                continue;
            }
            var found = -1;
            for (var j = at + 1; j < work.Count; j++)
                if (comparer.Equals(work[j], row)) { found = j; break; }
            if (found >= 0)
            {
                // Rows in between are gone.
                var gone = found - at;
                work.RemoveRange(at, gone);
                steps.Add((at, gone, default));
                changes += gone;
                at++;
            }
            else
            {
                work.Insert(at, row);
                steps.Add((at, 0, row));
                changes++;
                at++;
            }
            if (changes > maxChanges) return null;
        }
        if (at < work.Count)
        {
            changes += work.Count - at;
            if (changes > maxChanges) return null;
            steps.Add((at, work.Count - at, default));
        }
        return steps;
    }
}
