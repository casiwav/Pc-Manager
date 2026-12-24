using System.IO;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class UndoCenterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fosheptic-undo-").FullName;
    private readonly bool _turkish = UiText.IsTurkish;

    public UndoCenterTests() => UiText.IsTurkish = false;

    public void Dispose()
    {
        UiText.IsTurkish = _turkish;
        Directory.Delete(_root, true);
    }

    private sealed class FakeRegistry : IPrivacyRegistryStore
    {
        internal readonly Dictionary<string, int> Values = [];
        private static string Key(bool lm, string sub, string name) => $"{lm}|{sub}|{name}";
        public (bool Exists, int? Value) ReadDword(bool localMachine, string subKey, string valueName) =>
            Values.TryGetValue(Key(localMachine, subKey, valueName), out var v) ? (true, v) : (false, null);
        public bool TryWriteDword(bool localMachine, string subKey, string valueName, int value, out string? error)
        {
            Values[Key(localMachine, subKey, valueName)] = value;
            error = null;
            return true;
        }
        public bool TryDeleteValue(bool localMachine, string subKey, string valueName, out string? error)
        {
            Values.Remove(Key(localMachine, subKey, valueName));
            error = null;
            return true;
        }
    }

    private static UndoEntry Entry(string id, UndoCategory category, Func<UndoOutcome> undo, int daysAgo = 0) =>
        new(id, category, id, string.Empty, DateTimeOffset.Now.AddDays(-daysAgo), false, undo);

    [Fact]
    public void An_unreadable_backup_does_not_hide_the_others()
    {
        var service = new UndoCenterService([
            () => throw new System.Text.Json.JsonException("broken"),
            () => [Entry("old", UndoCategory.Tweaks, () => new(true, ""), 3), Entry("new", UndoCategory.Tweaks, () => new(true, ""))]
        ]);
        Assert.Equal(["new", "old"], service.List().Select(e => e.Id));
    }

    [Fact]
    public void Undo_all_leaves_quarantined_files_and_reports_what_failed()
    {
        var undone = new List<string>();
        UndoOutcome Done(string id) { undone.Add(id); return new(true, ""); }
        var service = new UndoCenterService([
            () => [
                Entry("a", UndoCategory.Performance, () => Done("a")),
                Entry("virus", UndoCategory.Files, () => Done("virus")),
                Entry("b", UndoCategory.Network, () => throw new IOException("disk")),
                Entry("c", UndoCategory.Windows, () => new(false, "no permission"))]
        ]);

        var result = service.UndoAllSettings();

        Assert.Equal(1, result.Restored);
        Assert.Equal(["a"], undone);
        Assert.Equal(["b: disk", "c: no permission"], result.Failed.Order());
    }

    [Fact]
    public void Uninstall_puts_settings_back_but_leaves_hosts_and_quarantine()
    {
        var undone = new List<string>();
        UndoOutcome Done(string id) { undone.Add(id); return new(true, ""); }
        var service = new UndoCenterService([
            () => [
                Entry("dns", UndoCategory.Network, () => Done("dns")),
                Entry("hosts", UndoCategory.Network, () => Done("hosts")),
                Entry("virus", UndoCategory.Files, () => Done("virus")),
                Entry("tweak", UndoCategory.Tweaks, () => Done("tweak"))]
        ]);

        Assert.Equal(2, Fosheptic.Scanner.Entry.UndoCount(service));
        Assert.Equal(0, Fosheptic.Scanner.Entry.UndoSettings(service));
        Assert.Equal(["dns", "tweak"], undone.Order());
        Assert.Equal(0, Fosheptic.Scanner.Entry.UndoCount(new UndoCenterService([])));
    }

    [Fact]
    public void Performance_entry_lists_only_what_was_changed_and_goes_away_after_undo()
    {
        var registry = new FakeRegistry();
        var perf = new PerformanceOptimizer(Path.Combine(_root, "perf.json"), registryStore: registry, toolRunner: (_, _) => (true, "", ""));
        Assert.Empty(UndoCenterService.FromPerformance(perf));

        Assert.True(perf.SetGameMode(true).Success);
        var entry = Assert.Single(UndoCenterService.FromPerformance(perf));
        Assert.Contains("Game Mode", entry.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("power plan", entry.Detail, StringComparison.Ordinal);
        Assert.False(entry.RestartNeeded);

        Assert.True(UndoCenterService.Run(entry).Success);
        Assert.Empty(UndoCenterService.FromPerformance(perf));
        Assert.Empty(UndoCenterService.FromPrivacy(new PrivacyAndHostsManager(perf, registry), perf));
    }

    [Fact]
    public void Hosts_entry_uses_the_first_backup_and_disappears_when_the_file_is_back()
    {
        var hosts = Path.Combine(_root, "hosts");
        var backups = Directory.CreateDirectory(Path.Combine(_root, "backup")).FullName;
        Assert.Empty(UndoCenterService.FromHosts(hosts, Path.Combine(_root, "missing")));

        File.WriteAllText(Path.Combine(backups, "hosts-20260101-000000.bak"), "original");
        File.WriteAllText(Path.Combine(backups, "hosts-20260201-000000.bak"), "edited once");
        File.WriteAllText(hosts, "edited twice");

        var entry = Assert.Single(UndoCenterService.FromHosts(hosts, backups));
        Assert.True(UndoCenterService.Run(entry).Success);
        Assert.Equal("original", File.ReadAllText(hosts));
        Assert.Empty(UndoCenterService.FromHosts(hosts, backups));
    }

    [Fact]
    public void Panel_asks_once_more_before_a_quarantined_file_comes_back()
    {
        WpfHost.Run(() =>
        {
            var calls = 0;
            var panel = new UndoCenterPanel(new UndoCenterService([]));
            panel.Show([
                Entry("file", UndoCategory.Files, () => { calls++; return new(true, ""); }),
                Entry("dns", UndoCategory.Network, () => new(true, ""))]);

            Assert.Equal(["Network", "Files in quarantine"], panel.Rows.Select(r => r.Header));
            var file = panel.Rows[1];
            Assert.Equal("Undo", file.ButtonText);
            _ = panel.UndoAsync(file);
            Assert.Equal("Are you sure?", file.ButtonText);
            Assert.Equal(0, calls);
            Assert.Equal(Visibility.Visible, ((Button)panel.FindName("AllButton")!).Visibility);

            // Quarantined files alone offer no "undo all".
            panel.Show([Entry("file", UndoCategory.Files, () => new(true, ""))]);
            Assert.Equal(Visibility.Collapsed, ((Button)panel.FindName("AllButton")!).Visibility);
            panel.Show([]);
            Assert.Equal("Nothing to undo", ((TextBlock)panel.FindName("HeadText")!).Text);
        });
    }

    [Theory]
    [InlineData("clean-guided")]
    [InlineData("undo")]
    public void New_pages_belong_to_the_clean_hub(string tag) => Assert.Equal("cleanhub", ScanWindow.HubForTab(tag));

    [Fact]
    public void Long_notifications_stay_long_enough_to_read()
    {
        Assert.Equal(2.5, ScanWindow.ToastDuration("OK").TotalSeconds);
        Assert.InRange(ScanWindow.ToastDuration(new string('x', 100)).TotalSeconds, 7, 9);
        Assert.Equal(9, ScanWindow.ToastDuration(new string('x', 900)).TotalSeconds);
    }
}
