using System.Reflection;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.UI;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class FindingsPageTests
{
    private static StoredScanRecord Record(params Evidence[] evidence)
    {
        var now = DateTimeOffset.UtcNow;
        var report = new ScanReport(2, Scope.Version, now, now, evidence)
        {
            Collectors = [.. Scope.ExtendedCollectors.Select(id => new CollectorResult(id, "collected", evidence.Count(e => e.Source == id), null))]
        };
        var analysis = EvidenceAnalysis.Create(report);
        return new("scan-1", now, 10, "PC-1", "no_indicators", "", "", evidence.Length, analysis.Indicators.Length, 0, 0, report, analysis);
    }

    private static readonly Evidence[] Checks =
    [
        new("defender-status", "collected", "disabled") { Name = "RealTimeProtectionEnabled" },
        new("windows-security", "collected", "poor") { Name = "antivirus-provider-health" }
    ];

    [Fact]
    public void What_the_home_page_asks_to_check_is_listed_and_the_title_bar_agrees()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            var window = new ScanWindow();
            try
            {
                UiText.Lang = "tr";
                Show(window, Record(Checks));

                var triage = (SmartTriageResult)typeof(ScanWindow).GetField("_activeTriage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                Assert.Equal("review", triage.VerdictKey);
                Assert.NotEmpty(triage.OpenIndicators);
                Assert.Equal("İncele", ((TextBlock)window.FindName("HeaderVerdictText")!).Text);

                var grid = (DataGrid)window.FindName("FindingsGrid")!;
                Assert.Equal(triage.OpenIndicators.Count, grid.Items.Count);
                Assert.All(grid.Items.Cast<FindingRowVm>(), r => Assert.True(r.IsIndicator));

                ((TextBox)window.FindName("FindingsSearchBox")!).Text = "zzqqxx";
                Assert.Empty(grid.Items);
            }
            finally { UiText.Lang = before; window.Close(); }
        });
    }

    [Fact]
    public void Hints_are_never_moved_or_cleaned_with_select_all()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            Show(window, Record([.. Checks, new Evidence("user-files", "collected", "executable")
            {
                Name = "my-tool.exe", FullPath = @"C:\Users\someone\AppData\Local\Temp\my-tool.exe", Signature = "unsigned", LocationClass = "temporary"
            }]));
            var grid = (DataGrid)window.FindName("FindingsGrid")!;
            Assert.Contains(grid.Items.Cast<FindingRowVm>(), r => r.IsIndicator && r.Path.EndsWith("my-tool.exe", StringComparison.Ordinal));

            grid.SelectAll();
            Assert.False(((ButtonBase)window.FindName("BtnFindingRecycle")!).IsEnabled);
            Assert.False(((ButtonBase)window.FindName("BtnFindingCleanTrace")!).IsEnabled);
            window.Close();
        });
    }

    [Fact]
    public void A_clean_scan_still_says_clean()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            var window = new ScanWindow();
            try
            {
                UiText.Lang = "tr";
                Show(window, Record(new Evidence("windows-security", "collected", "good") { Name = "antivirus-provider-health" }));
                Assert.Equal("Temiz", ((TextBlock)window.FindName("HeaderVerdictText")!).Text);
            }
            finally { UiText.Lang = before; window.Close(); }
        });
    }

    [Fact]
    public void An_allowed_file_leaves_the_findings_at_once_and_comes_back_when_the_rule_goes()
    {
        WpfHost.Run(() =>
        {
            var folder = Directory.CreateTempSubdirectory("fosheptic-test-");
            var window = new ScanWindow { AllowlistStore = new LocalAllowlistStore(Path.Combine(folder.FullName, "allowlist.json")) };
            try
            {
                Show(window, Record(new Evidence("user-files", "collected", "executable")
                {
                    Name = "my-tool.exe", FullPath = @"C:\Users\someone\AppData\Local\Temp\my-tool.exe", Signature = "unsigned", LocationClass = "temporary"
                }));
                var findings = (DataGrid)window.FindName("FindingsGrid")!;
                findings.SelectedItem = Assert.Single(findings.Items.Cast<FindingRowVm>());

                void Call(string handler) => typeof(ScanWindow).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [window, new System.Windows.RoutedEventArgs()]);
                Call("OnAllowlistSelectedFindingClick");
                Assert.Empty(findings.Items);

                var rules = (DataGrid)window.FindName("AllowlistGrid")!;
                rules.SelectedItem = Assert.Single(rules.Items.Cast<AllowlistRuleVm>());
                Call("OnRemoveAllowlistRuleClick");
                Assert.Single(findings.Items);
            }
            finally { window.Close(); folder.Delete(recursive: true); }
        });
    }

    private static void Show(ScanWindow window, StoredScanRecord record) =>
        typeof(ScanWindow).GetMethod("BindScanRecord", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [record]);
}
