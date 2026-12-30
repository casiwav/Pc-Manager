using System.Windows;
using System.Windows.Media;

namespace Fosheptic.Scanner.UI;

/// <summary>
/// The last half minute of a percentage, newest on the right. Draws itself into the room it gets, so it needs no
/// measuring from outside and is right from the first frame, at any window size.
/// </summary>
internal sealed class Sparkline : FrameworkElement
{
    internal const int Samples = 30;
    private const double Thickness = 1.8;

    private static readonly Brush Below = Frozen(new LinearGradientBrush(Color.FromArgb(0x44, 255, 255, 255), Color.FromArgb(0x04, 255, 255, 255), 90));
    private static readonly Pen Line = FrozenPen();

    private double[] _values = [];

    internal IReadOnlyList<double> Values => _values;

    internal void Show(IEnumerable<double> values)
    {
        _values = values.Where(double.IsFinite).TakeLast(Samples).Select(v => Math.Clamp(v, 0, 100)).ToArray();
        InvalidateVisual();
    }

    /// <summary>A single value is a level line: there is nothing to compare it with yet.</summary>
    internal static IReadOnlyList<Point> Place(IReadOnlyList<double> values, Size room)
    {
        // Half the pen stays free above and below, so 0% and 100% are not cut in half.
        double Y(double value) => Thickness / 2 + (1 - value / 100) * Math.Max(0, room.Height - Thickness);
        if (values.Count == 1) return [new(0, Y(values[0])), new(room.Width, Y(values[0]))];
        var step = room.Width / (Samples - 1);
        return values.Select((v, i) => new Point((Samples - values.Count + i) * step, Y(v))).ToList();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (_values.Length == 0 || RenderSize.Width < 1 || RenderSize.Height < 1) return;
        var points = Place(_values, RenderSize);
        drawing.DrawGeometry(Below, null, Shape([new(points[0].X, RenderSize.Height), .. points, new(points[^1].X, RenderSize.Height)], closed: true));
        drawing.DrawGeometry(null, Line, Shape(points, closed: false));
    }

    private static StreamGeometry Shape(IReadOnlyList<Point> points, bool closed)
    {
        var shape = new StreamGeometry();
        using (var pen = shape.Open())
        {
            pen.BeginFigure(points[0], isFilled: closed, isClosed: closed);
            pen.PolyLineTo(points.Skip(1).ToList(), isStroked: true, isSmoothJoin: true);
        }
        shape.Freeze();
        return shape;
    }

    private static Pen FrozenPen()
    {
        var pen = new Pen(Brushes.White, Thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
