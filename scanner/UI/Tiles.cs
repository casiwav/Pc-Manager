using System.Windows;
using System.Windows.Controls;

namespace Fosheptic.Scanner.UI;

/// <summary>Equal tiles next to each other, in as many columns as fit. In a small window they go below each other instead of being cut off.</summary>
public sealed class Tiles : Panel
{
    /// <summary>The most columns.</summary>
    public int Most { get; set; } = 3;
    public double MinTile { get; set; } = 240;
    public double Gap { get; set; } = 10;

    internal static int ColumnsFor(double width, int count, int most, double minTile, double gap)
    {
        most = Math.Clamp(most, 1, Math.Max(1, count));
        if (double.IsInfinity(width)) return most;
        var columns = Math.Clamp((int)((width + gap) / (minTile + gap)), 1, most);
        while (columns > 1 && count % columns == 1) columns--; // no single tile left over in the last row
        return columns;
    }

    private List<UIElement> Shown() => [.. InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed)];

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren)
            if (child.Visibility == Visibility.Collapsed) child.Measure(default);
        var shown = Shown();
        if (shown.Count == 0) return default;
        var columns = ColumnsFor(available.Width, shown.Count, Most, MinTile, Gap);
        var width = double.IsInfinity(available.Width) ? MinTile : Math.Max(0, (available.Width - Gap * (columns - 1)) / columns);
        foreach (var child in shown) child.Measure(new Size(width, double.PositiveInfinity));
        var rows = shown.Chunk(columns).ToList();
        return new Size(width * columns + Gap * (columns - 1), rows.Sum(r => r.Max(c => c.DesiredSize.Height)) + Gap * (rows.Count - 1));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var shown = Shown();
        if (shown.Count == 0) return final;
        var columns = ColumnsFor(final.Width, shown.Count, Most, MinTile, Gap);
        var width = Math.Max(0, (final.Width - Gap * (columns - 1)) / columns);
        var top = 0.0;
        foreach (var row in shown.Chunk(columns))
        {
            var height = row.Max(c => c.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++) row[i].Arrange(new Rect(i * (width + Gap), top, width, height));
            top += height + Gap;
        }
        return final;
    }
}
