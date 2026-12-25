using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Fosheptic.Scanner.UI;

/// <summary>
/// A message that remembers both languages. Results of a tool stay on the page, and without this they would stay in the
/// language they were written in when the user switches.
/// </summary>
internal static class SpokenText
{
    private static readonly DependencyProperty BothProperty = DependencyProperty.RegisterAttached(
        "Both", typeof(Both), typeof(SpokenText), new PropertyMetadata(null));

    private sealed record Both(string Tr, string En);

    internal static void Say(this TextBlock text, string tr, string en)
    {
        text.SetValue(BothProperty, new Both(tr, en));
        text.Text = UiText.Pick(tr, en);
    }

    internal static void Say(this TextBox box, string tr, string en)
    {
        box.SetValue(BothProperty, new Both(tr, en));
        box.Text = UiText.Pick(tr, en);
    }

    /// <summary>Repeats the messages that are still shown in the language that is set now.</summary>
    internal static void Repeat(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            // Something else may have been written since a message; then the text itself knows whether it is this app's.
            var both = child.GetValue(BothProperty) as Both;
            if (child is TextBlock text && both is not null && (text.Text == both.Tr || text.Text == both.En)) text.Text = UiText.Pick(both.Tr, both.En);
            else if (child is TextBox box && both is not null && (box.Text == both.Tr || box.Text == both.En)) box.Text = UiText.Pick(both.Tr, both.En);
            else if (child is TextBlock) Again(child, TextBlock.TextProperty);
            else if (child is TextBox) Again(child, TextBox.TextProperty);
            else if (child is ContentControl) Again(child, ContentControl.ContentProperty);
            else if (child is ItemsControl list and not ComboBox) Again(list);
            Repeat(child);
        }
    }

    private static void Again(DependencyObject element, DependencyProperty property)
    {
        if (BindingOperations.IsDataBound(element, property) || element.GetValue(property) is not string shown) return;
        var now = UiText.Again(shown);
        if (now != shown) element.SetValue(property, now);
    }

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> TextsOfRow = new();

    /// <summary>The rows of a table keep the words they were filled with, so those are said again as well.</summary>
    private static void Again(ItemsControl list)
    {
        if (list.ItemsSource is null || list.Items.Count == 0 || ((IEditableCollectionView)list.Items) is { IsEditingItem: true } or { IsAddingNew: true }) return;
        // The whole source, so that rows a filter hides now are right when they come back
        var rows = (list.ItemsSource is ICollectionView view ? view.SourceCollection : list.ItemsSource).OfType<object>().ToList();
        var changes = (from row in rows
                       from text in TextsOfRow.GetOrAdd(row.GetType(), TextProperties)
                       let shown = text.GetValue(row) as string
                       where shown is not null
                       let now = UiText.Again(shown)
                       where now != shown
                       select (row, text, now)).ToList();
        if (changes.Count == 0) return;

        // Rows are records: their hash changes with their words, and a selection remembers rows by hash.
        var table = list as System.Windows.Controls.Primitives.MultiSelector;
        var single = table is null ? list as System.Windows.Controls.Primitives.Selector : null;
        var chosen = table?.SelectedItems.Cast<object>().Select(list.Items.IndexOf).ToList();
        var index = single?.SelectedIndex ?? -1;
        table?.UnselectAll();
        if (single is not null) single.SelectedIndex = -1;
        foreach (var (row, text, now) in changes) text.SetValue(row, now);
        list.Items.Refresh();
        if (single is not null) single.SelectedIndex = index;
        if (chosen is null) return;
        foreach (var i in chosen.Where(i => i >= 0 && i < list.Items.Count))
        {
            if (table is DataGrid { SelectionMode: DataGridSelectionMode.Single }) table.SelectedIndex = i;
            else table!.SelectedItems.Add(list.Items[i]);
        }
    }

    private static PropertyInfo[] TextProperties(Type row) => row.Namespace?.StartsWith("Fosheptic", StringComparison.Ordinal) != true ? []
        : row.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string) && p.SetMethod is not null && p.GetIndexParameters().Length == 0).ToArray();
}
