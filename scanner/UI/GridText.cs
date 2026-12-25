using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fosheptic.Scanner.UI;

/// <summary>
/// Behaviour shared by all tables: columns sort by value (<see cref="GridSort"/>), text that does not fit ends in "…" and is shown in full when the pointer
/// rests on it, and the small result tables stay away until they have a result.
/// </summary>
internal static class GridText
{
    private static readonly Style Trimmed = CreateStyle();

    internal static void Apply(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is DataGrid grid)
            {
                GridSort.Attach(grid);
                grid.LoadingRow += (_, e) =>
                    System.Windows.Automation.AutomationProperties.SetName(e.Row, GridSort.Describe(grid, e.Row.Item));

                // Tables that grow with their rows have a height limit; the others fill their page and keep their place.
                if (!double.IsPositiveInfinity(grid.MaxHeight))
                {
                    grid.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(ItemsControl.HasItems))
                    {
                        Source = grid,
                        Converter = new BooleanToVisibilityConverter()
                    });
                }

                // The column that takes the remaining space would shrink to nothing in a small window; the table scrolls instead.
                foreach (var column in grid.Columns)
                {
                    // The others would be squeezed for its sake, so they keep most of their own width.
                    var least = column.Width.IsStar ? 120 : column.Width.IsAbsolute ? column.Width.Value * (column.Width.Value <= 100 ? 1 : 0.75) : 0;
                    if (column.MinWidth < least) column.MinWidth = least;
                }

                foreach (var column in grid.Columns.OfType<DataGridTextColumn>())
                {
                    // Columns with a style of their own already wrap or trim.
                    if (ReferenceEquals(column.ElementStyle, DataGridTextColumn.DefaultElementStyle)) column.ElementStyle = Trimmed;
                }
            }
            Apply(child);
        }
    }

    internal static bool IsCutOff(TextBlock text)
    {
        var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
        var full = new FormattedText(text.Text, CultureInfo.CurrentUICulture, text.FlowDirection, typeface, text.FontSize,
            Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip);
        return full.WidthIncludingTrailingWhitespace > text.ActualWidth + 0.5;
    }

    private static Style CreateStyle()
    {
        var style = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,
            new System.Windows.Data.Binding(nameof(TextBlock.Text)) { RelativeSource = System.Windows.Data.RelativeSource.Self }));
        style.Setters.Add(new EventSetter(FrameworkElement.ToolTipOpeningEvent, new ToolTipEventHandler(OnToolTipOpening)));
        style.Seal();
        return style;
    }

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is TextBlock text && !IsCutOff(text)) e.Handled = true;
    }
}
