using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner;

// Keeps what a page shows equal to what Windows has. A page reads again each time it opens and when the user comes
// back from another program, because the same setting can be changed on another page or in Windows itself.
public partial class ScanWindow
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(2);

    private readonly Dictionary<string, long> _readAt = [];
    private readonly Dictionary<string, int> _turns = [];
    private string _openTab = "overview";

    /// <summary>True when the last read is older than <paramref name="age"/>; counts as read from then on.</summary>
    private bool Due(string what, TimeSpan age)
    {
        var now = Environment.TickCount64;
        if (_readAt.TryGetValue(what, out var last) && now - last < age.TotalMilliseconds) return false;
        _readAt[what] = now;
        return true;
    }

    /// <summary>Of two reads at the same time only the one that began last may show its result.</summary>
    private int BeginRead(string what) => _turns[what] = _turns.GetValueOrDefault(what) + 1;

    private bool IsLatest(string what, int turn) => _turns.GetValueOrDefault(what) == turn;

    /// <summary>A list that did not change is left alone, with its selection and scroll position.</summary>
    private static bool Shows<T>(ItemsControl list, IReadOnlyList<T> rows) =>
        list.ItemsSource is IEnumerable<T> shown && shown.SequenceEqual(rows);

    private void OnAppActivated(object? sender, EventArgs args)
    {
        if (_isStudioMode && !_running && IsVisible && WindowState != WindowState.Minimized)
            SyncPage(_openTab, returning: true);
    }

    /// <param name="returning">The page was open all along, so slow lists and lists with ticks in them stay as they are.</param>
    private void SyncPage(string tag, bool returning)
    {
        switch (tag)
        {
            case "performance" when Due(tag, Quick):
                _ = RefreshPerformanceAsync();
                break;
            case "deeptweaks" when Due(tag, Quick):
                _ = RefreshDeepTweaksAsync();
                break;
            case "startup" when Due(tag, Quick):
                _ = LoadStartupEntriesAsync();
                break;
            case "pro-privacy" when Due(tag, Quick):
                _privacyLoaded = true;
                _ = RefreshPrivacyAsync();
                ShowHostsIfChanged();
                if (IsLoaded) ShowCameraAndMicUsage();
                break;
            case "pro-guard" when Due(tag, Quick):
                _ = RefreshFirewallRulesAsync();
                break;
            case "securitycenter" when Due(tag, Quick):
                _securityLoaded = true;
                _ = SyncDefenderExclusionsAsync();
                RefreshQuarantineVaultList();
                break;
            case "anticheat" when Due(tag, Quick):
                RefreshRollbackLogList();
                break;
            case "clean-repair" when Due(tag, Quick):
                _ = RefreshRestorePointsListAsync();
                break;
            case "pro-boot" when Due(tag, Quick):
                _ = ShowBenchmarkDrivesAsync();
                break;
            case "netgamediag" when _netGameLoaded && Due(tag, Quick):
                ShowNetworkAdapters();
                _ = RefreshPowerAndBatteryInfoAsync(onlyIfShown: true);
                break;
            case "settings" when IsLoaded && Due(tag, Quick):
                _ = ShowAutoStartStateAsync();
                break;
            case "deepinspect" when !returning:
                SyncDeepInspect();
                break;
            case "clean-cache" when !returning && Due(tag, TimeSpan.FromMinutes(2)):
                _ = RefreshCachesAsync();
                break;
            case "clean-apps" when IsLoaded && Due(tag, TimeSpan.FromSeconds(10)):
                _ = SyncInstalledAppsAsync();
                break;
            case "updateshub" when IsLoaded && !returning && BtnScanDriversUpd.IsEnabled && Due(tag, TimeSpan.FromMinutes(10)):
                OnScanDriverUpdatesClick(BtnScanDriversUpd, new RoutedEventArgs());
                break;
        }
    }

    private void SyncDeepInspect()
    {
        if (SubPanelNet.Visibility == Visibility.Visible && Due("deep-net", TimeSpan.FromSeconds(10))) _ = RefreshLiveNetAsync();
        if (SubPanelDrivers.Visibility == Visibility.Visible && Due("deep-drivers", TimeSpan.FromMinutes(5))) _ = RefreshDriversAsync();
        if (SubPanelProcTree.Visibility == Visibility.Visible && Due("deep-tree", TimeSpan.FromSeconds(10))) _ = RefreshProcTreeAsync();
    }

    private async Task SyncDefenderExclusionsAsync()
    {
        var turn = BeginRead("exclusions");
        var exclusions = await Task.Run(_defender.ReadDefenderExclusions);
        if (!IsLatest("exclusions", turn) || Shows(DefenderExclusionsGrid, exclusions)) return;
        if (_jobs.IsRunning("defender"))
            DefenderExclusionsGrid.ItemsSource = exclusions; // the line below the list is telling about the scan
        else
            ShowDefenderExclusions(exclusions);
    }

    private async Task SyncInstalledAppsAsync()
    {
        const string job = "uninstaller";
        if (_jobs.IsRunning(job)) return;
        if (_installedApps.Count == 0)
        {
            OnLoadInstalledAppsClick(BtnLoadInstalledApps, new RoutedEventArgs());
            return;
        }

        static (string, string, string, bool) Key(InstalledProgramEntry a) => (a.DisplayName, a.Version, a.UninstallString, a.Removed);
        var turn = BeginRead("apps");
        var apps = await Task.Run(_uninstallerService.ListInstalledAndRemoved);
        if (!IsLatest("apps", turn) || _jobs.IsRunning(job) || apps.Select(Key).SequenceEqual(_installedApps.Select(Key))) return;

        var listed = UninstallerStatusText.Text == _appsListedText;
        var selected = InstalledAppsGrid.SelectedItem is InstalledProgramEntry app ? Key(app) : default;
        ShowInstalledApps(apps);
        InstalledAppsGrid.SelectedItem = InstalledAppsGrid.Items.OfType<InstalledProgramEntry>().FirstOrDefault(a => Key(a) == selected);
        if (listed) SayAppsListed(apps);
    }

    // ---- HOSTS: rules typed here and not saved yet are never read over ---------------------------------

    private IReadOnlyList<HostsEntry> _hostsRead = [];
    private IReadOnlyList<HostsEntry> _hostsShown = [];
    private bool _hostsLoaded;

    internal bool HostsEdited =>
        CollectionViewSource.GetDefaultView(_hostsItems) is System.ComponentModel.IEditableCollectionView { IsEditingItem: true } or
            System.ComponentModel.IEditableCollectionView { IsAddingNew: true } ||
        !_hostsItems.Select(i => i.ToEntry()).SequenceEqual(_hostsShown);

    private void ShowHostsIfChanged()
    {
        if (_hostsLoaded && (HostsEdited || PrivacyAndHostsManager.ReadHostsEntries(null).SequenceEqual(_hostsRead))) return;
        ShowHosts(_privacyManager.ReadHostsEntries());
    }

    // ---- Privacy boxes: a box the user changed and did not apply yet keeps the change ------------------

    private readonly Dictionary<CheckBox, bool> _shieldShown = [];

    internal void ShowPrivacyShield(PrivacyToggleState state, bool dropEdits = false)
    {
        foreach (var (box, value) in new[]
                 {
                     (ChkPrivTelemetry, state.TelemetryDisabled),
                     (ChkPrivAdId, state.AdvertisingIdDisabled),
                     (ChkPrivActivity, state.ActivityHistoryDisabled),
                     (ChkPrivTailored, state.TailoredExperiencesDisabled),
                     (ChkPrivBing, state.BingWebSearchDisabled)
                 })
        {
            if (dropEdits || !_shieldShown.TryGetValue(box, out var shown) || box.IsChecked == shown)
                box.IsChecked = value;
            _shieldShown[box] = value;
        }
    }

    private async Task ShowAutoStartStateAsync()
    {
        if (await Task.Run(WindowsAutoStartService.ReadTaskState) is not { } task) return;
        _suppressAutoOptEvents = true;
        ChkStartWithWindowsTray.IsChecked = task is { Exists: true, Enabled: true };
        _suppressAutoOptEvents = false;
    }
}
