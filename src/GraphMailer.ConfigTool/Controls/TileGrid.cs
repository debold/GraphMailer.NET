using System.Windows;
using System.Windows.Controls;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// A row of equal tiles (Status: "Today" and "System health") that breaks into balanced rows
/// when a tile would get narrower than <see cref="MinTileWidth"/>: five tiles become 3 + 2,
/// four become 2 + 2, so values like "Stopped" or "Not checked" never get cut off in the
/// smallest window (960 × 680). Tiles in one row share its height.
/// </summary>
public class TileGrid : Panel
{
    public static readonly DependencyProperty MinTileWidthProperty = DependencyProperty.Register(
        nameof(MinTileWidth), typeof(double), typeof(TileGrid),
        new FrameworkPropertyMetadata(150.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(TileGrid),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Narrowest a tile may get before the row breaks.</summary>
    public double MinTileWidth
    {
        get => (double)GetValue(MinTileWidthProperty);
        set => SetValue(MinTileWidthProperty, value);
    }

    /// <summary>Space between tiles, across and down.</summary>
    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    private int _columns = 1;
    private double[] _rowHeights = [];

    /// <summary>Columns for <paramref name="count"/> tiles in <paramref name="width"/>, rows filled evenly.</summary>
    internal static int ColumnsFor(int count, double width, double minTileWidth, double gap)
    {
        if (count == 0) return 1;
        if (double.IsInfinity(width)) return count;
        var fit = (int)Math.Floor((width + gap) / (minTileWidth + gap));
        fit = Math.Clamp(fit, 1, count);
        var rows = (int)Math.Ceiling(count / (double)fit);
        return (int)Math.Ceiling(count / (double)rows);
    }

    private List<UIElement> VisibleChildren() =>
        InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();

    protected override Size MeasureOverride(Size availableSize)
    {
        var tiles = VisibleChildren();
        _columns = ColumnsFor(tiles.Count, availableSize.Width, MinTileWidth, Gap);
        var rows = tiles.Count == 0 ? 0 : (int)Math.Ceiling(tiles.Count / (double)_columns);
        var tileWidth = double.IsInfinity(availableSize.Width)
            ? double.PositiveInfinity
            : Math.Max(0, (availableSize.Width - Gap * (_columns - 1)) / _columns);

        _rowHeights = new double[rows];
        double widest = 0;
        foreach (var child in InternalChildren.Cast<UIElement>().Where(c => c.Visibility == Visibility.Collapsed))
            child.Measure(new Size(0, 0));
        for (var i = 0; i < tiles.Count; i++)
        {
            tiles[i].Measure(new Size(tileWidth, double.PositiveInfinity));
            var row = i / _columns;
            _rowHeights[row] = Math.Max(_rowHeights[row], tiles[i].DesiredSize.Height);
            widest = Math.Max(widest, tiles[i].DesiredSize.Width);
        }

        var width = double.IsInfinity(availableSize.Width)
            ? widest * _columns + Gap * (_columns - 1)
            : availableSize.Width;
        var height = _rowHeights.Sum() + Gap * Math.Max(0, rows - 1);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var tiles = VisibleChildren();
        var tileWidth = Math.Max(0, (finalSize.Width - Gap * (_columns - 1)) / _columns);
        double y = 0;
        for (var i = 0; i < tiles.Count; i++)
        {
            var row = i / _columns;
            var column = i % _columns;
            if (column == 0 && row > 0) y += _rowHeights[row - 1] + Gap;
            var height = row < _rowHeights.Length ? _rowHeights[row] : tiles[i].DesiredSize.Height;
            tiles[i].Arrange(new Rect(column * (tileWidth + Gap), y, tileWidth, height));
        }
        return finalSize;
    }
}
