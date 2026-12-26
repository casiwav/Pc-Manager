using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class SearchTests
{
    [Theory]
    [InlineData("imza", true)]
    [InlineData("KILAVUZ", true)]
    [InlineData("kilavuzu imza", true)]
    [InlineData("imza defender", false)]
    public void Case_and_Turkish_letters_do_not_matter(string query, bool found) =>
        Assert.Equal(found, SmartTriage.ContainsWords(query, "İmza Kılavuzu", null));

    [Fact]
    public void The_palette_has_every_page_and_finds_them_by_other_words_too()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            var window = new ScanWindow();
            try
            {
                UiText.Lang = "tr";
                window.ApplyLanguage();
                var pages = window.PageCommands().ToList();
                var tabs = new[] { "SubNavSecurity", "SubNavClean", "SubNavSpeed", "SubNavSystem", "SubNavExpert", "SubNavSettings" }
                    .SelectMany(p => ((Panel)window.FindName(p)!).Children.OfType<RadioButton>()).ToList();

                Assert.Equal(tabs.Count + 2, pages.Count);
                Assert.All(tabs, t => Assert.Contains(pages, p => p.Title == (string)t.Content));
                Assert.All(pages.Skip(2), p => Assert.NotEmpty(p.Words));

                Assert.Equal("Hile Koruması", ScanWindow.FindCommands(pages, "valorant").Single().Title);
                Assert.Equal("İmzalar", ScanWindow.FindCommands(pages, "imza").First().Title);
                Assert.Empty(ScanWindow.FindCommands(pages, "zzqq"));
            }
            finally { UiText.Lang = before; window.Close(); }
        });
    }

    [Fact]
    public void Scanned_items_are_found_by_folder_and_by_the_Turkish_label()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            try
            {
                UiText.Lang = "tr";
                var now = DateTimeOffset.UtcNow;
                var report = new ScanReport(2, Scope.Version, now, now,
                [
                    new Evidence("user-files", "collected", "executable") { Name = "tool.exe", FullPath = @"C:\Users\demo\Downloads\Araçlar\tool.exe", Signature = "unsigned", LocationClass = "downloads" }
                ]) { Collectors = [new("user-files", "collected", 1, null)] };
                var triage = SmartTriage.Evaluate(report, EvidenceAnalysis.Create(report), []);

                foreach (var query in new[] { "araclar", "imzasız", "imzasiz" })
                    Assert.Single(SmartTriage.FilterRows(triage, searchQuery: query, fuzzy: false, shown: EvidenceRowVm.ShownText));
            }
            finally { UiText.Lang = before; }
        });
    }

    [Fact]
    public void The_uninstaller_list_can_be_searched_and_shows_everything_again()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var box = (TextBox)window.FindName("InstalledAppsSearchBox")!;
            var grid = (DataGrid)window.FindName("InstalledAppsGrid")!;
            window.ShowInstalledApps([App("Işık Editörü", "Örnek"), App("Player", "Sample")]);

            box.Text = "isik ornek";
            Assert.Equal("Işık Editörü", Assert.Single(grid.Items.Cast<InstalledProgramEntry>()).DisplayName);
            box.Text = "";
            Assert.Equal(2, grid.Items.Count);
            window.Close();
        });
    }

    private static InstalledProgramEntry App(string name, string publisher) => new(name, publisher, "1.0", "", "", 0);
}
