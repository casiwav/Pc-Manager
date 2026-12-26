using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class TranslationCoverageTests
{
    /// <summary>Names, commands and words that are written the same way in Turkish.</summary>
    private static readonly HashSet<string> SameInBoth = new(StringComparer.Ordinal)
    {
        "Fosheptic PC Manager", "FOSHEPTIC PC MANAGER", "Ctrl+K", "Ctrl K", "Switch Language (English / Türkçe)",
        "VID / PID", "FORMAT", "MODEL", "PROTO", "PLATFORM", "BUGCHECK",
        "SFC /scannow", "DISM /RestoreHealth", "DISM /AnalyzeComponentStore"
    };

    [Fact]
    public void Every_text_in_the_window_changes_with_the_language()
    {
        var untranslated = new List<string>();
        WpfHost.Run(() =>
        {
            var turkish = UiText.IsTurkish;
            var window = new ScanWindow();
            try
            {
                var english = TextsIn(window, turkish: false);
                untranslated.AddRange(TextsIn(window, turkish: true).Intersect(english)
                    .Where(t => t.Count(char.IsLetter) > 3 && !SameInBoth.Contains(t)));
            }
            finally
            {
                window.Close();
                UiText.IsTurkish = turkish;
            }
        });

        Assert.True(untranslated.Count == 0, "The same in English and Turkish:\n" + string.Join("\n", untranslated));
    }

    private static HashSet<string> TextsIn(ScanWindow window, bool turkish)
    {
        UiText.IsTurkish = turkish;
        window.ApplyLanguage();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        Collect(window);
        return texts;

        void Collect(DependencyObject node)
        {
            if (node is TextBlock { Inlines.Count: <= 1 } text) texts.Add(text.Text);
            if (node is ContentControl { Content: string content }) texts.Add(content);
            if (node is HeaderedItemsControl { Header: string header }) texts.Add(header);
            if (node is TextBox { Tag: string placeholder }) texts.Add(placeholder);
            if (node is FrameworkElement { ToolTip: string tip }) texts.Add(tip);
            if (node is DataGrid grid) texts.UnionWith(grid.Columns.Select(c => c.Header).OfType<string>());
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Collect(child);
        }
    }
}
