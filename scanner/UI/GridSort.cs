using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Fosheptic.Scanner.UI;

/// <summary>
/// Sorts tables by what a cell means. Without it "900 KB" comes after "2 GB", because the tables show finished text.
/// </summary>
internal static partial class GridSort
{
    // Follows the table's rows, so a table that is filled again keeps the order the user chose.
    private static readonly DependencyProperty RowsProperty = DependencyProperty.RegisterAttached(
        "Rows", typeof(IEnumerable), typeof(GridSort), new PropertyMetadata(null, OnRowsChanged));

    private static readonly DependencyProperty ChoiceProperty = DependencyProperty.RegisterAttached(
        "Choice", typeof(Choice), typeof(GridSort), new PropertyMetadata(null));

    private sealed record Choice(DataGridColumn Column, ListSortDirection Direction);

    internal static void Attach(DataGrid grid)
    {
        // A column drawn as a badge does not say what it shows, so its headers would not react to a click.
        foreach (var column in grid.Columns.OfType<DataGridTemplateColumn>())
        {
            if (string.IsNullOrEmpty(column.SortMemberPath) && column.CellTemplate?.LoadContent() is { } cell && ShownPath(cell) is { Length: > 0 } path)
                column.SortMemberPath = path;
        }

        grid.Sorting += OnSorting;
        grid.SetBinding(RowsProperty, new Binding(nameof(ItemsControl.ItemsSource)) { Source = grid });
    }

    private static string? ShownPath(DependencyObject part) =>
        part is TextBlock text && BindingOperations.GetBinding(text, TextBlock.TextProperty) is { Path.Path: var path }
            ? path
            : LogicalTreeHelper.GetChildren(part).OfType<DependencyObject>().Select(ShownPath).FirstOrDefault(p => p is not null);

    /// <summary>The cells of a row as one sentence; a screen reader would otherwise read out the row's class.</summary>
    internal static string Describe(DataGrid grid, object? row) => string.Join(", ", grid.Columns
        .Where(c => c.Visibility == Visibility.Visible && !string.IsNullOrEmpty(c.SortMemberPath))
        .OrderBy(c => c.DisplayIndex)
        .Select(c => Convert.ToString(Read(row, c.SortMemberPath.Split('.')), CultureInfo.CurrentCulture))
        .Where(t => !string.IsNullOrWhiteSpace(t) && t is not "—"));

    private static object? Read(object? row, string[] path)
    {
        foreach (var name in path) row = row?.GetType().GetProperty(name)?.GetValue(row);
        return row;
    }

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        var grid = (DataGrid)sender;
        var direction = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        var choice = new Choice(e.Column, direction);
        if (!Sort(grid, choice)) return;
        grid.SetValue(ChoiceProperty, choice);
        e.Handled = true;
    }

    private static void OnRowsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not null && sender is DataGrid grid && grid.GetValue(ChoiceProperty) is Choice choice) Sort(grid, choice);
    }

    internal static bool Sort(DataGrid grid, DataGridColumn column, ListSortDirection direction) => Sort(grid, new Choice(column, direction));

    private static bool Sort(DataGrid grid, Choice choice)
    {
        var path = choice.Column.SortMemberPath;
        if (string.IsNullOrEmpty(path) || CollectionViewSource.GetDefaultView(grid.ItemsSource) is not ListCollectionView view ||
            view.IsAddingNew || view.IsEditingItem) return false;

        view.CustomSort = new RowComparer(path, choice.Direction == ListSortDirection.Descending);
        foreach (var column in grid.Columns) column.SortDirection = ReferenceEquals(column, choice.Column) ? choice.Direction : null;
        return true;
    }

    private sealed class RowComparer(string path, bool descending) : IComparer
    {
        private readonly string[] _path = path.Split('.');

        public int Compare(object? x, object? y)
        {
            var result = CompareValues(Read(x, _path), Read(y, _path));
            return descending ? -result : result;
        }
    }

    internal static int CompareValues(object? x, object? y)
    {
        if (x is not string && y is not string && x is IComparable first && y is not null && x.GetType() == y.GetType()) return first.CompareTo(y);

        var a = Cell.Parse(x);
        var b = Cell.Parse(y);
        if (a.Kind != b.Kind) return a.Kind.CompareTo(b.Kind);
        return a.Kind == CellKind.Text
            ? CultureInfo.CurrentCulture.CompareInfo.Compare(a.Text, b.Text, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering)
            : a.Number.CompareTo(b.Number);
    }

    // The order matters: a row without a value ("Unknown") stays at the small end.
    private enum CellKind { Empty, Text, Number, Date }

    private readonly partial record struct Cell(CellKind Kind, double Number, string Text)
    {
        private static readonly Dictionary<string, int> Severities = new(StringComparer.Ordinal)
        {
            ["BİLGİ"] = 0, ["INFO"] = 0, ["DÜŞÜK"] = 1, ["LOW"] = 1, ["ORTA"] = 2, ["MEDIUM"] = 2,
            ["YÜKSEK"] = 3, ["HIGH"] = 3, ["KRİTİK"] = 4, ["CRITICAL"] = 4
        };

        internal static Cell Parse(object? value)
        {
            var text = (value as string ?? Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty).Trim();
            if (text.Length == 0 || text is "—" or "-") return new(CellKind.Empty, 0, string.Empty);

            if (Severities.TryGetValue(text, out var severity)) return new(CellKind.Number, severity, text);

            var match = Measure().Match(text);
            if (match.Success) return new(CellKind.Number, Decimal(match.Groups["n"].Value) * Factor(match.Groups["u"].Value), text);
            if (Whole().IsMatch(text)) return new(CellKind.Number, double.Parse(text.Replace(".", "").Replace(",", ""), CultureInfo.InvariantCulture), text);

            // Asks for a separator and a year first: DateTime.TryParse accepts far too much, "1.2" for example.
            if (LooksLikeDate().IsMatch(text) &&
                (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var date) ||
                 DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)))
                return new(CellKind.Date, date.Ticks, text);

            return new(CellKind.Text, 0, text);
        }

        // With a unit behind it there is at most one separator, and it is the decimal one in either language.
        private static double Decimal(string number) => double.Parse(number.Replace(',', '.'), CultureInfo.InvariantCulture);

        private static double Factor(string unit) => unit switch
        {
            "KB" => 1024d,
            "MB" => 1024d * 1024,
            "GB" => 1024d * 1024 * 1024,
            "TB" => 1024d * 1024 * 1024 * 1024,
            "s" or "sn" => 1000d,
            _ => 1d
        };

        [GeneratedRegex(@"^(?:En çok |Up to )?(?<n>\d+(?:[.,]\d+)?) ?(?<u>B|KB|MB|GB|TB|ms|sn|s|%|°C)$", RegexOptions.CultureInvariant)]
        private static partial Regex Measure();

        [GeneratedRegex(@"^(?:\d+|\d{1,3}(?:[.,]\d{3})+)$", RegexOptions.CultureInvariant)]
        private static partial Regex Whole();

        [GeneratedRegex(@"^(?:\d{4}[-./]\d{1,2}[-./]\d{1,2}|\d{1,2}[-./]\d{1,2}[-./]\d{4})(?:[ T].*)?$", RegexOptions.CultureInvariant)]
        private static partial Regex LooksLikeDate();
    }
}
