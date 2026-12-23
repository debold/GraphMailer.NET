using System.Collections.ObjectModel;
using FluentAssertions;
using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The Logs refresh updates the shown rows in place so the focused row keeps its cell: the
/// result must equal the new list, rows that stay must be the same objects, and a large change
/// falls back to a fresh list.
/// </summary>
public sealed class RowSyncTests
{
    private sealed record Row(string Text);

    [Fact]
    public void TryApply_NewRowsOnTop_InsertsThemAndKeepsTheOthers()
    {
        var a = new Row("a"); var b = new Row("b");
        var shown = new ObservableCollection<Row> { a, b };

        RowSync.TryApply(shown, [new Row("new"), new Row("a"), new Row("b")], 10).Should().BeTrue();

        shown.Select(r => r.Text).Should().Equal("new", "a", "b");
        shown[1].Should().BeSameAs(a);
        shown[2].Should().BeSameAs(b);
    }

    [Fact]
    public void TryApply_RowsDroppedAndAdded_MatchesTheTarget()
    {
        var shown = new ObservableCollection<Row> { new("a"), new("b"), new("c"), new("d") };

        RowSync.TryApply(shown, [new Row("x"), new Row("a"), new Row("c"), new Row("y")], 10).Should().BeTrue();

        shown.Select(r => r.Text).Should().Equal("x", "a", "c", "y");
    }

    [Fact]
    public void TryApply_Unchanged_RaisesNoChange()
    {
        var shown = new ObservableCollection<Row> { new("a"), new("b") };
        var changes = 0;
        shown.CollectionChanged += (_, _) => changes++;

        RowSync.TryApply(shown, [new Row("a"), new Row("b")], 10).Should().BeTrue();

        changes.Should().Be(0);
    }

    [Fact]
    public void TryApply_MoreChangesThanAllowed_ReturnsFalseAndLeavesTheList()
    {
        var shown = new ObservableCollection<Row> { new("a"), new("b") };

        RowSync.TryApply(shown, [new Row("x"), new Row("y"), new Row("z")], 2).Should().BeFalse();

        shown.Select(r => r.Text).Should().Equal("a", "b");
    }

    [Fact]
    public void TryApply_TargetEmpty_RemovesAll()
    {
        var shown = new ObservableCollection<Row> { new("a"), new("b") };

        RowSync.TryApply(shown, [], 10).Should().BeTrue();

        shown.Should().BeEmpty();
    }
}
