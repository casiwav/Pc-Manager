using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner;

public partial class ScanWindow
{
    private readonly StartupAndHostsGuardService _guardService = new();
    private readonly FirewallAndNetworkGuardService _firewallNetService = new();
    private readonly PrivacyAndBrowserAuditService _privacyAuditService = new();
    private readonly WindowsUpdateAndHealthRepairService _wuRepairService = new();
    private readonly AppUninstallerAndLeftoverService _uninstallerService = new();
    private readonly FileUnlockerAndWingetService _unlockerWingetService = new();
    private readonly BootAndDiskBenchmarkService _bootDiskService = new();
    private readonly SmartCareAndThermalService _smartCareService = new();
    private readonly DriverAndWindowsUpdateService _driverWinUpdService = new();
    private readonly ThermalMonitor _thermalMonitor = new(85.0, 5);

    private MiniHudWindow? _miniHud;
    private CommandDockWindow? _commandDock;
    private bool _isAttachedToDock;
    private string? _attachedDockTab;
    private IReadOnlyList<CommandPaletteItem> _allCommands = [];

    internal sealed record CommandPaletteItem(string Title, Action Execute, string Words = "")
    {
        /// <summary>What a screen reader says for the row.</summary>
        public override string ToString() => Title;
    }

    private sealed record GuardResultRowVm(string Kind, string Target, string Detail, StartupGuardItem? StartupItem = null);
    private sealed record CamMicRowVm(
        string DeviceType,
        string AppIdentifier,
        string ActiveText,
        string LastUsedText,
        bool IsActive,
        Brush ActiveBg,
        Brush ActiveBorder,
        Brush ActiveFg);
    private sealed record BrowserExtRowVm(string Browser, string Name, string Version, string RiskText, string RiskReason, BrowserExtensionEntry Raw);
    private sealed record LeftoverRowVm(string Name, string Scope, string SizeText, string Path, LeftoverItemEntry Item);
    private sealed record GamePingRowVm(string TargetName, string Host, string AvgMsText, string JitterMsText, string LossText);
    private sealed record SlowBootAppRowVm(string Name, string DegradationMsText, string TotalMsText);


    private void CheckThermalAlert(double? cpuTempC, double? gpuTempC)
    {
        if (ChkThermalAlert.IsChecked != true) return;
        var alert = _thermalMonitor.RecordReading(cpuTempC, gpuTempC);
        if (alert is null) return;
        var message = UiText.Pick(
            UiText.Write($"{alert.SensorName} sıcaklığı {alert.TemperatureC:0.0} °C değerine ulaştı (eşik {alert.ThresholdC.ToString("0", CultureInfo.InvariantCulture)} °C)."),
            alert.Message);
        if (IsVisible && WindowState != WindowState.Minimized)
            ShowToast(message);
        else
            _trayIcon?.ShowBalloon(UiText.Pick("Fosheptic Sıcaklık Uyarısı", "Fosheptic Thermal Alert"), message);
    }

    // =========================================================================
    // 1-CLICK SMART CARE (OVERVIEW)
    // =========================================================================

    private async void OnSmartCareAuditClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("smartcare", async () =>
        {
            SmartCareSummaryText.Say("Akıllı Bakım denetimi çalıştırılıyor...", "Running Smart Care audit...");
            var report = await _smartCareService.RunSmartCareAuditAsync(_settings.Load().ExcludedCacheEntries);
            SmartCareScoreText.Text = $"{report.HealthScore}/100";
            SmartCareSummaryText.Text = report.Summary;
            ShowToast(UiText.Pick($"Akıllı Bakım Skoru: {report.HealthScore}/100", $"Smart Care Score: {report.HealthScore}/100"));
        }, BtnSmartCareAudit, BtnSmartCareFix);

    private async void OnSmartCareFixClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("smartcare", async () =>
        {
            SmartCareSummaryText.Say("Akıllı Bakım temizliği uygulanıyor...", "Applying 1-Click Smart Care fix...");
            var settings = _settings.Load();
            var fix = await _smartCareService.RunSmartCareFixAsync(settings.ExcludedCacheEntries, settings.AutoTrimIdleProcesses);
            // The score on screen belongs to the PC as it is now, not as it was before the fix.
            var report = await _smartCareService.RunSmartCareAuditAsync(settings.ExcludedCacheEntries);
            SmartCareScoreText.Text = $"{report.HealthScore}/100";
            SmartCareSummaryText.Text = fix.Summary;
            ShowToast(fix.Summary);
        }, BtnSmartCareAudit, BtnSmartCareFix);

    // =========================================================================
    // WINDOWS UPDATE REMNANTS & FULL SYSTEM HEALTH REPAIR (STORAGE TAB)
    // =========================================================================

    private CancellationTokenSource? _fullRepairCts;

    // Shares the "repair" lock with the single SFC and DISM buttons: Windows cannot run two of them at once.
    private async void OnRunFullHealthRepairClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("repair", async () =>
        {
            using var cts = new CancellationTokenSource();
            _fullRepairCts = cts;
            BtnCancelFullHealthRepair.IsEnabled = true;
            HealthRepairLogText.Clear();
            var progress = new Progress<string>(line =>
            {
                HealthRepairLogText.AppendText(line + Environment.NewLine);
                HealthRepairLogText.ScrollToEnd();
            });
            try
            {
                var res = await _wuRepairService.RunFullHealthRepairAsync(progress, cts.Token);
                HealthRepairLogText.AppendText(res.SummaryMessage + Environment.NewLine);
                HealthRepairLogText.ScrollToEnd();
                ShowToast(res.SummaryMessage);
            }
            finally
            {
                _fullRepairCts = null;
                BtnCancelFullHealthRepair.IsEnabled = false;
            }
        }, BtnRunFullHealthRepair, BtnRepairSfc, BtnRepairDism, BtnRepairDismAnalyze, BtnRepairIconCache);

    private void OnCancelFullHealthRepairClick(object sender, RoutedEventArgs args) => _fullRepairCts?.Cancel();

    // =========================================================================
    // PRO GUARD & TOOLS TAB
    // =========================================================================

    private void OnGuardCaptureClick(object sender, RoutedEventArgs args)
    {
        if (_guardService.LoadBaseline() is { } old && !ConfirmChange(
                UiText.Pick(
                    $"{old.CapturedAtUtc.ToLocalTime():g} tarihli kayıt yenisiyle değiştirilecek (eskisinin kopyası saklanır). Şu anki durumun güvenli olduğundan emin misiniz?",
                    $"The record of {old.CapturedAtUtc.ToLocalTime():g} will be replaced (a copy is kept). Are you sure things are fine as they are now?"),
                UiText.Pick("Yeni Kayıt", "New Record")))
            return;
        try
        {
            var snap = _guardService.CaptureBaseline();
            GuardStatusText.Say(
                $"Kaydedildi: {snap.StartupEntries.Count} başlangıç öğesi, {snap.HostsLines.Count} HOSTS satırı.",
                $"Recorded: {snap.StartupEntries.Count} startup entry(s), {snap.HostsLines.Count} HOSTS line(s).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GuardStatusText.Say($"Kaydedilemedi: {ex.Message}", $"Could not save: {ex.Message}");
        }
        ShowToast(GuardStatusText.Text);
    }

    private void OnGuardCheckClick(object sender, RoutedEventArgs args)
    {
        var report = _guardService.CheckForChanges();
        if (!report.HasBaseline)
        {
            GuardStatusText.Say("Henüz bir kayıt yok. Önce 'Şu Anki Hâli Kaydet' düğmesine basın.", "Nothing is recorded yet. Press 'Remember How It Is Now' first.");
            return;
        }
        var rows = new List<GuardResultRowVm>();
        foreach (var s in report.NewStartupEntries)
            rows.Add(new GuardResultRowVm("Startup", $"{s.Hive}\\{s.ValueName.TrimStart('\\')}", s.Command, s));
        foreach (var h in report.AddedHostsLines)
            rows.Add(new GuardResultRowVm("HOSTS +", "hosts", h));
        foreach (var h in report.RemovedHostsLines)
            rows.Add(new GuardResultRowVm("HOSTS −", "hosts", h));
        GuardResultsGrid.ItemsSource = rows;
        var hosts = report.HostsUnreadable
            ? UiText.Pick("HOSTS okunamadı.", "HOSTS could not be read.")
            : report.HostsModified
                ? UiText.Pick($"HOSTS: {report.AddedHostsLines.Count} satır eklenmiş, {report.RemovedHostsLines.Count} satır silinmiş.", $"HOSTS: {report.AddedHostsLines.Count} line(s) added, {report.RemovedHostsLines.Count} removed.")
                : UiText.Pick("HOSTS değişmemiş.", "HOSTS is unchanged.");
        var status = UiText.Pick($"{report.NewStartupEntries.Count} yeni başlangıç öğesi.", $"{report.NewStartupEntries.Count} new startup item(s).") + " " + hosts;
        if (report.OldBaseline)
            status += " " + UiText.Pick(
                "Kayıt eski sürümden: yalnızca iki Run anahtarı karşılaştırıldı. Klasör ve görevler için 'Şu Anki Hâli Kaydet' düğmesine yeniden basın.",
                "The record is from an older version: only two Run keys were compared. Remember the current state again to cover folders and tasks.");
        GuardStatusText.Text = status;
    }

    private void OnGuardBlockSelectedClick(object sender, RoutedEventArgs args)
    {
        var selected = GuardResultsGrid.SelectedItems.OfType<GuardResultRowVm>().Where(r => r.StartupItem is not null).ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Engellenecek başlangıç satırı seçin.", "Select startup row(s) to block."));
            return;
        }
        var list = string.Join(Environment.NewLine, selected.Select(r => $"{r.Target}: {r.Detail}"));
        if (!ConfirmChange(
                UiText.Pick(
                    $"Bu öğeler açılışta çalışmayacak:\n\n{list}\n\nAçılış Programları sayfasından geri açabilirsiniz (RunOnce girdileri yedeklenip silinir). Devam edilsin mi?",
                    $"These will no longer start with Windows:\n\n{list}\n\nYou can switch them on again on the Startup Apps page (RunOnce entries are saved and deleted). Continue?"),
                UiText.Pick("Başlangıcı Engelle", "Block Startup")))
            return;
        var results = selected.Select(r => _guardService.BlockStartupEntry(r.StartupItem!)).ToList();
        var message = string.Join("\n", results.Select(r => r.Message));
        OnGuardCheckClick(sender, args);
        GuardStatusText.Text = message;
        ShowToast(UiText.Pick($"{results.Count(r => r.Success)}/{selected.Count} başlangıç öğesi engellendi.", $"Blocked {results.Count(r => r.Success)}/{selected.Count} startup item(s)."));
    }

    private void OnGuardRestoreHostsClick(object sender, RoutedEventArgs args)
    {
        if (_guardService.PreviewHostsRestore() is { } diff)
        {
            if (diff.Returns.Count == 0 && diff.Drops.Count == 0)
            {
                GuardStatusText.Say("HOSTS kayıtlı haliyle aynı; bir şey değişmedi.", "HOSTS already matches the saved copy; nothing changed.");
                ShowToast(GuardStatusText.Text);
                return;
            }
            var lines = string.Join(Environment.NewLine,
                diff.Returns.Take(10).Select(l => "+ " + l).Concat(diff.Drops.Take(10).Select(l => "− " + l)));
            if (!ConfirmChange(
                    UiText.Pick(
                        $"HOSTS kayıtlı haline döndürülecek: {diff.Returns.Count} satır geri gelecek, {diff.Drops.Count} satır gidecek.\n\n{lines}\n\nŞimdiki dosyanın kopyası saklanır. Devam edilsin mi?",
                        $"HOSTS will go back to the saved copy: {diff.Returns.Count} line(s) return, {diff.Drops.Count} go.\n\n{lines}\n\nA copy of the current file is kept. Continue?"),
                    UiText.Pick("HOSTS Geri Yükleme", "Restore HOSTS")))
                return;
        }
        var res = _guardService.RestoreHostsBackup();
        GuardStatusText.Text = res.Message;
        ShowToast(res.Message);
    }

    private void OnFirewallBrowseClick(object sender, RoutedEventArgs args)
    {
        var dlg = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe|All files (*.*)|*.*", CheckFileExists = true };
        if (dlg.ShowDialog(this) == true)
            TxtFirewallExePath.Text = dlg.FileName;
    }

    private async void OnFirewallBlockClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var res = await _firewallNetService.BlockExecutableInternetAsync(TxtFirewallExePath.Text.Trim());
        ShowToast(res.Message);
        if (res.Success) await RefreshFirewallRulesAsync();
    }

    private async void OnFirewallUnblockClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        if (FirewallRulesGrid.SelectedItem is not FirewallRuleEntry rule)
        {
            ShowToast(UiText.Pick("Kaldırılacak güvenlik duvarı kuralı seçin.", "Select a firewall rule to unblock."));
            return;
        }
        var res = await _firewallNetService.UnblockExecutableInternetAsync(rule.RuleName);
        ShowToast(res.Message);
        if (res.Success) await RefreshFirewallRulesAsync();
    }

    private async void OnFirewallRefreshClick(object sender, RoutedEventArgs args)
    {
        await RefreshFirewallRulesAsync();
        if (!FirewallRulesGrid.HasItems) ShowToast(UiText.Pick("Buradan engellenmiş bir program yok.", "No program is blocked from here."));
    }

    private async Task RefreshFirewallRulesAsync()
    {
        var turn = BeginRead("firewall");
        var rules = await _firewallNetService.ListFoshepticFirewallRulesAsync();
        if (IsLatest("firewall", turn) && !Shows(FirewallRulesGrid, rules)) FirewallRulesGrid.ItemsSource = rules;
    }

    private void OnRefreshCamMicClick(object sender, RoutedEventArgs args)
    {
        ShowCameraAndMicUsage();
        if (!CamMicGrid.HasItems) ShowToast(UiText.Pick("Kamera ya da mikrofon kullanan bir uygulama kaydı yok.", "No app is recorded as having used the camera or microphone."));
    }

    private void ShowCameraAndMicUsage()
    {
        var entries = _privacyAuditService.GetCameraAndMicUsage()
            .OrderByDescending(e => e.IsActiveNow)
            .ThenByDescending(e => e.LastUsedStartUtc ?? DateTimeOffset.MinValue)
            .ToList();

        var activeBg = new SolidColorBrush(Color.FromRgb(0x12, 0x2B, 0x1A));
        var activeBorder = new SolidColorBrush(Color.FromRgb(0x28, 0x6B, 0x3A));
        var activeFg = new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0x87));
        var idleBg = (Brush)FindResource("StatusInfoBg");
        var idleBorder = (Brush)FindResource("StatusInfoBorder");
        var idleFg = (Brush)FindResource("TextMutedBrush");

        CamMicGrid.ItemsSource = entries.Select(e => new CamMicRowVm(
            e.DeviceType,
            e.AppIdentifier,
            e.IsActiveNow ? UiText.Pick("AKTİF", "ACTIVE") : UiText.Pick("Pasif", "Idle"),
            e.LastUsedStartUtc?.LocalDateTime.ToString("g") ?? "—",
            e.IsActiveNow,
            e.IsActiveNow ? activeBg : idleBg,
            e.IsActiveNow ? activeBorder : idleBorder,
            e.IsActiveNow ? activeFg : idleFg)).ToList();
    }

    private async void OnScanExtensionsClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("extensions", async () =>
        {
            ExtensionsStatusText.Say("Tarayıcı eklentileri taranıyor...", "Scanning browser extensions...");
            var exts = await Task.Run(() => _privacyAuditService.ScanBrowserExtensions());
            ExtensionsGrid.ItemsSource = exts.Select(e => new BrowserExtRowVm(
                e.Profile.Length == 0 ? e.Browser : $"{e.Browser} ({e.Profile})",
                e.Name,
                e.Version,
                e.IsHighRisk ? UiText.Pick("Yüksek Risk", "High Risk") : UiText.Pick("Normal", "Normal"),
                e.RiskReason,
                e)).ToList();
            ExtensionsStatusText.Say($"{exts.Count} eklenti bulundu.", $"Found {exts.Count} extension(s).");
        }, BtnScanExtensions);

    private void OnRemoveExtensionClick(object sender, RoutedEventArgs args)
    {
        var selected = ExtensionsGrid.SelectedItems.OfType<BrowserExtRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Kaldırılacak eklenti seçin.", "Select browser extension(s) to remove."));
            return;
        }
        var names = string.Join("\n", selected.Select(r => $"• {r.Name} — {r.Browser}"));
        if (!ConfirmChange(
                UiText.Pick(
                    $"Bu eklentilerin dosyaları Geri Dönüşüm Kutusu'na taşınacak. Tarayıcı kapalı olmalı.\n\n{names}\n\nDevam edilsin mi?",
                    $"The files of these extensions will be moved to the Recycle Bin. The browser has to be closed.\n\n{names}\n\nContinue?"),
                UiText.Pick("Eklenti kaldırma onayı", "Confirm extension removal")))
            return;

        var results = selected.Select(row => (row.Name, Result: PrivacyAndBrowserAuditService.RemoveExtension(row.Raw))).ToList();
        var ok = results.Count(r => r.Result.Success);
        MessageBox.Show(
            this,
            UiText.Pick($"{ok}/{selected.Count} eklentinin dosyaları geri dönüşüme taşındı.", $"Moved the files of {ok}/{selected.Count} extension(s) to the Recycle Bin.") +
            "\n\n" + string.Join("\n", results.Select(r => r.Result.Success ? "• " + r.Result.Message : $"• {r.Name}: {r.Result.Message}")),
            "Fosheptic", MessageBoxButton.OK, MessageBoxImage.Information);
        OnScanExtensionsClick(sender, args);
    }

    private void OnApplyPrivacyClick(object sender, RoutedEventArgs args)
    {
        // A box nobody touched must not undo what was changed elsewhere since the page opened.
        ShowPrivacyShield(_privacyAuditService.GetPrivacyToggles());
        var st = new PrivacyToggleState(
            ChkPrivTelemetry.IsChecked == true,
            ChkPrivAdId.IsChecked == true,
            ChkPrivActivity.IsChecked == true,
            ChkPrivTailored.IsChecked == true,
            ChkPrivBing.IsChecked == true);
        var res = _privacyAuditService.ApplyPrivacyToggles(st);
        _ = RefreshPrivacyAsync(dropEdits: true);
        ShowToast(res.Message);
    }

    private void OnRestorePrivacyShieldClick(object sender, RoutedEventArgs args)
    {
        var res = _privacyAuditService.RestorePrivacyDefaults();
        _ = RefreshPrivacyAsync(dropEdits: true);
        ShowToast(res.Message);
    }

    private async void OnScanUsbShieldClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("usb-scan", async () =>
        {
            var drive = TxtUsbDrive.Text.Trim();
            if (!Directory.Exists(drive))
            {
                UsbFindingsGrid.ItemsSource = null;
                ShowToast(UiText.Pick($"Sürücü bulunamadı: {drive}", $"Drive not found: {drive}"));
                return;
            }
            var notScanned = new List<string>();
            var findings = await Task.Run(() => PrivacyAndBrowserAuditService.ScanRemovableDrive(drive, notScanned));
            UsbFindingsGrid.ItemsSource = findings;
            var message = findings.Count == 0
                ? UiText.Pick("Bakılan yerlerde şüpheli bir öğe bulunmadı.", "Nothing suspicious was found where the scan looked.")
                : UiText.Pick($"{findings.Count} şüpheli USB öğesi bulundu.", $"Found {findings.Count} suspicious USB item(s).");
            if (notScanned.Count == 0)
                ShowToast(message);
            else
                MessageBox.Show(this, message + "\n\n" + UiText.Pick("Taranmayanlar:", "Not scanned:") + "\n" + string.Join("\n", Shortened(notScanned)),
                    "Fosheptic", MessageBoxButton.OK, MessageBoxImage.Information);
        }, BtnScanUsb);

    private void OnQuarantineUsbClick(object sender, RoutedEventArgs args)
    {
        var selected = UsbFindingsGrid.SelectedItems.OfType<UsbThreatFinding>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Karantinaya alınacak bir USB satırı seçin.", "Select a USB row to quarantine."));
            return;
        }
        if (!ConfirmChange(
                UiText.Pick("Şu dosyalar karantinaya taşınacak (geri alınabilir):", "These files will be moved to quarantine (reversible):") +
                "\n\n" + string.Join("\n", Shortened(selected.Select(f => f.FilePath).ToList())),
                UiText.Pick("Karantina Onayı", "Confirm Quarantine")))
            return;

        var results = selected.Select(f => (f.FilePath, Result: _defender.QuarantineFile(f.FilePath, "USB: " + f.Category))).ToList();
        var gone = results.Where(r => r.Result.Success).Select(r => r.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (UsbFindingsGrid.ItemsSource is IEnumerable<UsbThreatFinding> rows)
            UsbFindingsGrid.ItemsSource = rows.Where(f => !gone.Contains(f.FilePath)).ToList();
        MessageBox.Show(
            this,
            UiText.Pick($"{gone.Count}/{results.Count} dosya karantinaya alındı.", $"Quarantined {gone.Count}/{results.Count} file(s).") +
            string.Concat(results.Where(r => !r.Result.Success).Select(r => $"\n{r.FilePath}: {r.Result.Message}")),
            "Fosheptic", MessageBoxButton.OK, MessageBoxImage.Information);
        RefreshQuarantineVaultList();
    }

    private Task RunUninstallerJobAsync(Func<Task> work) =>
        RunExclusiveAsync("uninstaller", work, BtnLoadInstalledApps, BtnScanLeftovers, BtnCleanLeftovers);

    private async void OnLoadInstalledAppsClick(object sender, RoutedEventArgs args) => await RunUninstallerJobAsync(async () =>
    {
        UninstallerStatusText.Say("Yüklü uygulamalar okunuyor...", "Reading installed apps...");
        SayAppsListed(await ReloadInstalledAppsAsync());
    });

    private string _appsListedText = "";

    private void SayAppsListed(IReadOnlyList<InstalledProgramEntry> apps)
    {
        var removed = apps.Count(a => a.Removed);
        UninstallerStatusText.Say(
            $"{apps.Count - removed} yüklü uygulama listelendi" + (removed > 0 ? $"; kaldırılmış {removed} uygulama listenin sonunda." : "."),
            $"Loaded {apps.Count - removed} installed app(s)" + (removed > 0 ? $"; {removed} removed one(s) are at the end of the list." : "."));
        _appsListedText = UninstallerStatusText.Text;
    }

    private async Task<IReadOnlyList<InstalledProgramEntry>> ReloadInstalledAppsAsync()
    {
        BeginRead("apps");
        var apps = await Task.Run(() => _uninstallerService.ListInstalledAndRemoved());
        ShowInstalledApps(apps);
        return apps;
    }

    private IReadOnlyList<InstalledProgramEntry> _installedApps = [];

    internal void ShowInstalledApps(IReadOnlyList<InstalledProgramEntry> apps)
    {
        _installedApps = apps;
        InstalledAppsSearchBox.Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OnInstalledAppsSearchChanged(this, new RoutedEventArgs());
    }

    private void OnInstalledAppsSearchChanged(object sender, RoutedEventArgs args)
    {
        var q = InstalledAppsSearchBox.Text;
        InstalledAppsGrid.ItemsSource = string.IsNullOrWhiteSpace(q)
            ? _installedApps
            : _installedApps.Where(a => SmartTriage.ContainsWords(q, a.DisplayName, a.Publisher, a.InstallLocation)).ToList();
    }

    private void OnLaunchUninstallerClick(object sender, RoutedEventArgs args)
    {
        if (InstalledAppsGrid.SelectedItem is not InstalledProgramEntry app)
        {
            ShowToast(UiText.Pick("Kaldırılacak uygulamayı seçin.", "Select an installed app first."));
            return;
        }
        if (app.Removed)
        {
            ShowToast(UiText.Pick("Bu program zaten kaldırılmış. Artıklarını tarayabilirsiniz.", "This program is already removed. You can scan for its leftovers."));
            return;
        }
        var res = AppUninstallerAndLeftoverService.LaunchUninstaller(app);
        ShowToast(res.Message);
        if (!res.Success) return;
        UninstallerStatusText.Say(
            $"'{app.DisplayName}' kaldırılınca artıkları kendiliğinden gösterilecek.",
            $"When '{app.DisplayName}' has been removed, its leftovers will be shown here.");
        _ = ShowLeftoversWhenRemovedAsync(app);
    }

    private CancellationTokenSource? _uninstallWatch;

    private async Task ShowLeftoversWhenRemovedAsync(InstalledProgramEntry app)
    {
        _uninstallWatch?.Cancel();
        var watch = _uninstallWatch = new CancellationTokenSource();
        try
        {
            if (!await _uninstallerService.WaitUntilRemovedAsync(app, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(30), watch.Token))
                return;
            // The entry goes first; the uninstaller is still deleting files for a moment.
            await Task.Delay(TimeSpan.FromSeconds(5), watch.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RunUninstallerJobAsync(async () =>
        {
            var apps = await ReloadInstalledAppsAsync();
            var gone = apps.FirstOrDefault(a => a.Removed && RemovedProgramStore.SameProgram(a, app)) ?? app;
            InstalledAppsSearchBox.Text = string.Empty;
            InstalledAppsGrid.SelectedItem = gone;
            await ShowLeftoversAsync(gone);
            ShowToast(UninstallerStatusText.Text);
        });
    }

    private InstalledProgramEntry? _leftoverApp;

    private async void OnScanAppLeftoversClick(object sender, RoutedEventArgs args) => await RunUninstallerJobAsync(async () =>
    {
        if (InstalledAppsGrid.SelectedItem is not InstalledProgramEntry app)
        {
            ShowToast(UiText.Pick("Artıkları taranacak uygulamayı seçin.", "Select an app to scan leftovers."));
            return;
        }
        await ShowLeftoversAsync(app);
    });

    private async Task ShowLeftoversAsync(InstalledProgramEntry app)
    {
        _leftoverApp = null;
        LeftoversGrid.ItemsSource = null;
        UninstallerStatusText.Say("Artıklar taranıyor...", "Scanning for leftovers...");
        if (await Task.Run(() => _uninstallerService.IsStillInstalled(app.DisplayName, app.InstallLocation)))
        {
            var message = AppUninstallerAndLeftoverService.StillInstalledMessage(app.DisplayName);
            UninstallerStatusText.Text = message;
            ShowToast(message);
            return;
        }
        var leftovers = await Task.Run(() => _uninstallerService.ScanProgramLeftovers(app));
        _leftoverApp = app;
        LeftoversGrid.ItemsSource = leftovers
            .Select(l => new LeftoverRowVm(l.Name, l.Scope, l.SizeBytes > 0 ? ShellHelpers.FormatBytes(l.SizeBytes) : "—", l.Path, l))
            .ToList();
        if (leftovers.Count == 0)
            UninstallerStatusText.Say(
                $"'{app.DisplayName}' için artık bulunamadı. Programın adını taşımayan klasörler ve Belgeler'deki dosyalar aranmaz.",
                $"No leftovers were found for '{app.DisplayName}'. Folders that do not carry its name, and files in Documents, are not searched.");
        else
            UninstallerStatusText.Say(
                $"'{app.DisplayName}' için {leftovers.Count} artık bulundu. Silmek istediklerinizi seçin.",
                $"Found {leftovers.Count} leftover(s) of '{app.DisplayName}'. Select the ones to remove.");
    }

    private async void OnCleanAppLeftoversClick(object sender, RoutedEventArgs args) => await RunUninstallerJobAsync(async () =>
    {
        var selected = LeftoversGrid.SelectedItems.OfType<LeftoverRowVm>().ToList();
        if (selected.Count == 0 || _leftoverApp is not { } app)
        {
            ShowToast(UiText.Pick("Temizlenecek artık öğe seçin.", "Select leftover item(s) to clean."));
            return;
        }
        var described = selected
            .Select(r => r.Item.Kind == LeftoverKind.Folder ? r.Path : $"{r.Scope}: {(r.Item.Data.Length > 0 ? r.Item.Data : r.Path)}")
            .ToList();
        if (!ConfirmChange(
                AppUninstallerAndLeftoverService.BuildCleanConfirmation(described),
                UiText.Pick("Artık Temizleme Onayı", "Confirm Leftover Cleanup")))
            return;

        UninstallerStatusText.Say("Artıklar kaldırılıyor...", "Removing leftovers...");
        var res = await Task.Run(() => _uninstallerService.CleanLeftovers(selected.Select(r => r.Item).ToList(), app.DisplayName, app.InstallLocation));
        var summary = UiText.Pick(
            $"{res.MovedCount} artık kaldırıldı; {ShellHelpers.FormatBytes(res.FreedBytes)} Geri Dönüşüm Kutusu'nda (kutu boşaltılınca yer açılır).",
            $"Removed {res.MovedCount} leftover(s); {ShellHelpers.FormatBytes(res.FreedBytes)} are in the Recycle Bin (space is freed when it is emptied).");
        if (res.BackupFolder.Length > 0)
            summary += "\n" + UiText.Pick($"Silinen girdilerin yedeği: {res.BackupFolder}", $"Copies of the deleted entries: {res.BackupFolder}");
        if (res.FailedCount > 0)
            summary += "\n" + UiText.Pick($"{res.FailedCount} öğe kaldırılamadı:", $"{res.FailedCount} item(s) were not removed:") +
                       "\n" + string.Join("\n", res.Errors);
        if (LeftoversGrid.ItemsSource is IEnumerable<LeftoverRowVm> rows)
            LeftoversGrid.ItemsSource = rows.Where(r => !res.MovedPaths.Contains(AppUninstallerAndLeftoverService.Identity(r.Item), StringComparer.OrdinalIgnoreCase)).ToList();
        UninstallerStatusText.Text = summary;
        ShowToast(res.FailedCount > 0
            ? UiText.Pick($"{res.MovedCount} artık kaldırıldı, {res.FailedCount} kaldırılamadı.", $"Removed {res.MovedCount}, {res.FailedCount} could not be removed.")
            : UiText.Pick($"{res.MovedCount} artık kaldırıldı.", $"Removed {res.MovedCount} leftover(s)."));
    });

    private void OnUnlockBrowseClick(object sender, RoutedEventArgs args)
    {
        var dlg = new OpenFileDialog { CheckFileExists = true };
        if (dlg.ShowDialog(this) == true)
            TxtUnlockFilePath.Text = dlg.FileName;
    }

    private async void OnFindLocksClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("find-locks", FindLocksAsync, BtnFindLocks);

    private async Task FindLocksAsync()
    {
        var path = TxtUnlockFilePath.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path))
        {
            ShowToast(UiText.Pick("Önce kilitli dosyayı seç.", "Choose the locked file first."));
            return;
        }
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            LockingProcessesGrid.ItemsSource = null;
            ShowToast(UiText.Pick("Bu yolda bir dosya yok.", "There is no file at this path."));
            return;
        }

        var found = await Task.Run(() => _unlockerWingetService.FindLocks(path));
        LockingProcessesGrid.ItemsSource = found.Processes;
        var message = found.Problem ?? (found.Processes.Count == 0
            ? UiText.Pick("Bunu kilitleyen bir program bulunamadı.", "No program was found locking it.")
            : UiText.Pick($"{found.Processes.Count} program kilitliyor.", $"{found.Processes.Count} program(s) are locking it."));
        ShowToast(found.Note is null ? message : message + " " + found.Note);
    }

    private void OnTerminateLockClick(object sender, RoutedEventArgs args)
    {
        if (LockingProcessesGrid.SelectedItem is not LockingProcessEntry proc)
        {
            ShowToast(UiText.Pick("Sonlandırılacak işlemi seçin.", "Select a locking process."));
            return;
        }
        if (!proc.IsProtectedSystemProcess && !ConfirmChange(
                UiText.Pick(
                    $"'{proc.ProcessName}' (PID {proc.Pid}) zorla kapatılacak. Kaydedilmemiş çalışmalar kaybolur. Devam edilsin mi?",
                    $"'{proc.ProcessName}' (PID {proc.Pid}) will be forced to close. Unsaved work is lost. Continue?"),
                UiText.Pick("İşlemi Kapat", "End Process")))
            return;
        var res = _unlockerWingetService.TerminateLockingProcess(proc.Pid);
        ShowToast(res.Message);
        if (res.Success) OnFindLocksClick(sender, args);
    }

    private sealed record WinUpdateRowVm(string Title, string KbArticle, string SizeText);

    private void OnUpdatesSubChecked(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || sender is not RadioButton rb || rb.Tag is not string sub) return;
        UpdatesDriversCard.Visibility = sub == "drivers" ? Visibility.Visible : Visibility.Collapsed;
        UpdatesWindowsCard.Visibility = sub == "windows" ? Visibility.Visible : Visibility.Collapsed;
        UpdatesWingetCard.Visibility = sub == "winget" ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnScanDriverUpdatesClick(object sender, RoutedEventArgs args)
    {
        BtnScanDriversUpd.IsEnabled = false;
        DriverUpdatesStatusText.Say("Yüklü sürücüler taranıyor...", "Scanning installed drivers...");
        try
        {
            var list = await _driverWinUpdService.ScanInstalledDriversAsync();
            DriverUpdatesGrid.ItemsSource = list;
            var outdated = list.Count(d => d.IsOutdated);
            DriverUpdatesStatusText.Say(
                $"{list.Count} sürücü incelendi · {outdated} tanesi 6 aydan eski. Daha yeni bir sürüm olup olmadığı denetlenmez.",
                $"Scanned {list.Count} driver(s) · {outdated} are older than 6 months. Whether a newer version exists is not checked.");
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            DriverUpdatesGrid.ItemsSource = null;
            DriverUpdatesStatusText.Say($"Sürücüler okunamadı: {ex.Message}", $"The drivers could not be read: {ex.Message}");
        }
        finally
        {
            BtnScanDriversUpd.IsEnabled = true;
        }
    }

    private void OnOpenDriverVendorUrlClick(object sender, RoutedEventArgs args)
    {
        if (DriverUpdatesGrid.SelectedItem is not InstalledDriverUpdateEntry entry)
        {
            ShowToast(UiText.Pick("Önce listeden bir sürücü seçin.", "Select a driver from the list first."));
            return;
        }
        if (!DriverAndWindowsUpdateService.OpenOfficialUrl(entry.OfficialDownloadUrl))
            ShowToast(UiText.Pick("Resmi üretici bağlantısı açılamadı.", "Could not open official vendor page."));
    }

    private async void OnCheckWindowsUpdatesClick(object sender, RoutedEventArgs args)
    {
        BtnCheckWinUpdates.IsEnabled = false;
        WinUpdatesStatusText.Say("Windows Güncellemeleri denetleniyor...", "Checking Windows Updates...");
        try
        {
            var res = await _driverWinUpdService.CheckWindowsUpdatesAsync();
            WinUpdatesGrid.ItemsSource = res.Updates
                .Select(u => new WinUpdateRowVm(u.DisplayTitle, u.KbArticle, u.SizeText))
                .ToList();
            WinUpdatesStatusText.Text = res.Summary;
            ShowToast(res.Summary);
        }
        finally
        {
            BtnCheckWinUpdates.IsEnabled = true;
        }
    }

    private void OnStartWindowsUpdateClick(object sender, RoutedEventArgs args)
    {
        DriverAndWindowsUpdateService.StartWindowsUpdate(out var msg);
        WinUpdatesStatusText.Text = msg;
        ShowToast(msg);
    }

    private void OnSelectAllWingetClick(object sender, RoutedEventArgs args)
    {
        if (PanelUpdatesHub.Visibility == Visibility.Visible)
            HubWingetUpgradesGrid.SelectAll();
        else
            WingetUpgradesGrid.SelectAll();
    }

    private void OnSelectAllLeftoversClick(object sender, RoutedEventArgs args) => LeftoversGrid.SelectAll();
    private void OnSelectAllExtensionsClick(object sender, RoutedEventArgs args) => ExtensionsGrid.SelectAll();
    private void OnSelectAllPersistenceClick(object sender, RoutedEventArgs args) => PersistenceGrid.SelectAll();
    private void OnSelectAllDiffClick(object sender, RoutedEventArgs args) => DiffEvidenceGrid.SelectAll();
    private void OnSelectAllEvidenceClick(object sender, RoutedEventArgs args) => EvidenceGrid.SelectAll();

    private async void OnCheckWingetClick(object sender, RoutedEventArgs args) => await CheckWingetAsync();

    private async Task CheckWingetAsync(string? summaryBefore = null)
    {
        BtnCheckWinget.IsEnabled = false;
        BtnHubCheckWinget.IsEnabled = false;
        HubWingetStatusText.Say("Winget güncellemeleri denetleniyor...", "Checking Winget updates...");
        try
        {
            var (list, problem, unread) = await _unlockerWingetService.CheckOutdatedAppsAsync();
            WingetUpgradesGrid.ItemsSource = list;
            HubWingetUpgradesGrid.ItemsSource = list;
            var status = problem is not null
                ? UiText.Pick($"Güncellemeler denetlenemedi: {problem}", $"Updates could not be checked: {problem}")
                : list.Count == 0
                    ? UiText.Pick("Tüm uygulamalar güncel.", "All apps are up to date.")
                    : UiText.Pick($"{list.Count} güncellenebilir uygulama bulundu.", $"Found {list.Count} outdated app(s).");
            if (problem is null && unread > 0)
                status += " " + UiText.Pick("winget'in listesinin bir bölümü okunamadı; hepsi burada olmayabilir.", "Part of winget's list could not be read; there may be more.");
            HubWingetStatusText.Text = summaryBefore is null ? status : summaryBefore + "\n" + status;
            if (problem is not null) ShowToast(status);
        }
        finally
        {
            BtnCheckWinget.IsEnabled = true;
            BtnHubCheckWinget.IsEnabled = true;
        }
    }

    private async void OnUpgradeWingetClick(object sender, RoutedEventArgs args)
    {
        var grid = PanelUpdatesHub.Visibility == Visibility.Visible ? HubWingetUpgradesGrid : WingetUpgradesGrid;
        var selected = grid.SelectedItems.OfType<WingetUpgradeEntry>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Güncellenecek uygulamaları seçin.", "Select app(s) to upgrade."));
            return;
        }
        BtnUpgradeWinget.IsEnabled = false;
        BtnHubUpgradeWinget.IsEnabled = false;
        try
        {
            var ok = 0;
            var remarks = new List<string>();
            for (var i = 0; i < selected.Count; i++)
            {
                var entry = selected[i];
                HubWingetStatusText.Say(
                    $"{i + 1}/{selected.Count} güncelleniyor: {entry.Name}",
                    $"Updating {i + 1}/{selected.Count}: {entry.Name}");
                var res = await _unlockerWingetService.UpgradeAppAsync(entry.Id);
                if (res.Success) ok++;
                if (!res.Success || res.ExitCode != 0 || selected.Count == 1) remarks.Add($"{entry.Name}: {res.Message}");
            }
            var total = selected.Count == 1
                ? remarks[0]
                : UiText.Pick($"{ok}/{selected.Count} uygulama güncellendi.", $"Upgraded {ok}/{selected.Count} app(s).");
            var summary = selected.Count == 1 ? total : string.Join('\n', remarks.Prepend(total));
            HubWingetStatusText.Text = summary;
            ShowToast(total);
            if (ok > 0) await CheckWingetAsync(summary);
        }
        finally
        {
            BtnUpgradeWinget.IsEnabled = true;
            BtnHubUpgradeWinget.IsEnabled = true;
        }
    }

    private async void OnRunGamePingClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync(UiText.Pick("Oyun ping testi", "Game ping test"), async () =>
        {
            GamePingStatus.Say("En yakın sunucular aranıyor…", "Looking for the closest servers…");
            try
            {
                var res = await _firewallNetService.RunGamePingBenchmarkAsync();
                GamePingGrid.ItemsSource = res.Select(ToRow).ToList();
                GamePingStatus.Text = DescribeGamePing(res);
            }
            catch
            {
                GamePingStatus.Text = string.Empty;
                throw;
            }
        }, BtnRunGamePing);

    private static GamePingRowVm ToRow(GamePingResult p) => new(
        p.TargetName,
        p.Host,
        p.AvgMs.HasValue ? UiText.Write($"{p.AvgMs.Value:0.0} ms") : "—",
        p.JitterMs.HasValue ? UiText.Write($"{p.JitterMs.Value:0.0} ms") : "—",
        // Many servers never answer a ping. That says nothing about the connection, so it is not shown as loss.
        p.AvgMs.HasValue ? $"{p.PacketLossPercent:0}%" : UiText.Pick("Yanıt vermiyor", "No answer"));

    internal static string DescribeGamePing(IReadOnlyList<GamePingResult> results)
    {
        if (results.All(r => r.AvgMs is null))
            return UiText.Pick("Hiçbir sunucu yanıt vermedi. İnternet bağlantınız kesik olabilir ya da ağınız ping'i engelliyordur.", "No server answered. Your connection may be down, or your network blocks ping.");
        var best = results.Where(r => r.AvgMs is not null && r.TargetName.StartsWith("CS2", StringComparison.Ordinal)).MinBy(r => r.AvgMs);
        return best is null
            ? UiText.Pick("Oyun sunucularının listesi alınamadı; yalnızca genel internet adresleri ölçüldü.", "The list of game servers could not be loaded; only general internet addresses were measured.")
            : UiText.Pick($"Size en yakın bölge: {best.TargetName["CS2 · ".Length..]}, {best.AvgMs:0} ms.", $"Your closest region: {best.TargetName["CS2 · ".Length..]}, {best.AvgMs:0} ms.");
    }

    private async void OnScanLanClick(object sender, RoutedEventArgs args)
    {
        BtnScanLan.IsEnabled = false;
        try
        {
            var devices = await _firewallNetService.ScanLanDevicesAsync(resolveHostnames: true);
            LanDevicesGrid.ItemsSource = devices;
            if (devices.Count == 0) ShowToast(UiText.Pick("Yerel ağda başka cihaz bulunamadı.", "No other device was found on the local network."));
        }
        finally
        {
            BtnScanLan.IsEnabled = true;
        }
    }

    private async void OnAnalyzeBootClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("boot", async () =>
        {
            BootSummaryText.Say("Açılış günlükleri okunuyor...", "Reading boot logs...");
            var report = await Task.Run(() => _bootDiskService.AnalyzeBootPerformance());
            BootSummaryText.Text = report.Summary;
            SlowBootAppsGrid.ItemsSource = report.SlowStartupApps
                .Select(a => new SlowBootAppRowVm(a.FriendlyName ?? a.Name, $"{a.DegradationTimeMs} ms", $"{a.TotalTimeMs} ms"))
                .ToList();
        }, BtnAnalyzeBoot);

    private IReadOnlyList<BenchmarkDrive> _benchDrives = [];

    /// <summary>Drives come and go (USB); the choice stays while the drive is there.</summary>
    private async Task ShowBenchmarkDrivesAsync()
    {
        var turn = BeginRead("bench-drives");
        var drives = await Task.Run(BootAndDiskBenchmarkService.ListBenchmarkDrives);
        if (IsLatest("bench-drives", turn)) ShowBenchmarkDrives(drives);
    }

    internal void ShowBenchmarkDrives(IReadOnlyList<BenchmarkDrive> drives)
    {
        var labels = drives.Select(d => d.Label).ToList();
        if (BenchmarkDrive.OnePerDisk(drives).Count > 1) labels.Insert(0, UiText.Pick("Bütün diskler", "All disks"));
        if (Shows(DiskBenchCombo, labels)) return;
        var chosen = DiskBenchCombo.SelectedIndex < 0 ? null : DiskBenchCombo.SelectedItem as string;
        _benchDrives = drives;
        DiskBenchCombo.ItemsSource = labels;
        DiskBenchCombo.SelectedIndex = labels.Count == 0 ? -1 : Math.Max(0, labels.IndexOf(chosen ?? ""));
    }

    internal IReadOnlyList<BenchmarkDrive> ChosenBenchmarkDrives() =>
        _benchDrives.FirstOrDefault(d => d.Label == DiskBenchCombo.SelectedItem as string) is { } one
            ? [one]
            : BenchmarkDrive.OnePerDisk(_benchDrives);

    private async void OnRunDiskBenchClick(object sender, RoutedEventArgs args)
    {
        if (!BtnRunDiskBench.IsEnabled) return;
        BtnRunDiskBench.IsEnabled = false;
        DiskBenchCombo.IsEnabled = false;
        try
        {
            if (_benchDrives.Count == 0) await ShowBenchmarkDrivesAsync();
            var done = new List<string>();
            // One after the other: two disks at once would slow each other down.
            foreach (var drive in ChosenBenchmarkDrives())
            {
                var running = true;
                var progress = new Progress<string>(msg => { if (running) DiskBenchResultText.Text = UiText.Join("\n", [.. done, msg]); });
                var res = await _bootDiskService.RunDiskSpeedBenchmarkAsync(drive.Root, 256, progress);
                running = false;
                done.Add(DescribeBenchmark(drive, res));
                DiskBenchResultText.Text = UiText.Join("\n", done);
            }
            if (done.Count == 0) DiskBenchResultText.Say("Ölçülecek disk bulunamadı.", "No disk to test was found.");
        }
        finally
        {
            BtnRunDiskBench.IsEnabled = true;
            DiskBenchCombo.IsEnabled = true;
        }
    }

    internal static string DescribeBenchmark(BenchmarkDrive drive, DiskBenchmarkResult res) =>
        string.IsNullOrWhiteSpace(res.Error)
            ? UiText.Write($"{drive.Label} · {UiText.Pick("Yazma", "Write")}: {res.WriteMBps:0.0} MB/s · {UiText.Pick("Okuma", "Read")}: {res.ReadMBps:0.0} MB/s ({res.SizeMb} MB, {res.ElapsedSeconds:0.00} {UiText.Pick("sn", "s")})")
            : UiText.Write($"{drive.Label} · {res.Error}");

    private async void OnExportPreFormatClick(object sender, RoutedEventArgs args)
    {
        var dlg = new OpenFolderDialog { Title = UiText.Pick("Format Öncesi Yedek Klasörünü Seçin", "Select Pre-Format Backup Folder") };
        if (dlg.ShowDialog(this) != true) return;
        BtnExportPreFormat.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(line => BackupResultText.Text = line);
            var res = await _bootDiskService.ExportPreFormatBackupAsync(dlg.FolderName, progress);
            BackupResultText.Text = res.Summary;
            ShowToast(res.Summary);
        }
        finally
        {
            BtnExportPreFormat.IsEnabled = true;
        }
    }

    // =========================================================================
    // MINI FLOATING DESKTOP HUD & CTRL+K COMMAND PALETTE
    // =========================================================================

    private void OnToggleMiniHudClick(object sender, RoutedEventArgs args) => ToggleMiniHud();

    private void ToggleMiniHud()
    {
        _miniHud ??= new MiniHudWindow();
        if (_miniHud.IsVisible)
            _miniHud.Hide();
        else
            _miniHud.Show();
    }

    private void OnToggleCommandDockClick(object sender, RoutedEventArgs args) => ToggleCommandDock();

    private void InitializeCommandDock(AppSettingsData data)
    {
        if (data.EnableCommandDock)
            EnsureCommandDockCreated().SetDockEnabled(true);
        SyncCommandDockToggleUi();
    }

    private CommandDockWindow EnsureCommandDockCreated()
    {
        if (_commandDock is not null)
            return _commandDock;

        _commandDock = new CommandDockWindow(new CommandDockCallbacks(
            ToggleAttachedSection: (tabTag, dockRect, edge) =>
                Dispatcher.InvokeAsync(() => ToggleAttachedSectionFromDock(tabTag, dockRect, edge)),
            CleanRam: () => Dispatcher.InvokeAsync(() => _ = RunCleanRamNowAsync(fromTray: true)),
            ToggleFanMode: () =>
            {
                var nextCurve = _gpuFanControl.ActiveMode != FanControlMode.CustomCurve;
                var res = nextCurve
                    ? _gpuFanControl.ApplyCustomCurve(_gpuFanControl.CurrentCurve)
                    : _gpuFanControl.ApplyAuto();
                if (IsVisible && PanelFanControl.Visibility == Visibility.Visible) RefreshFanControlUi();
                ShowToast(res.Message);
                return FanBadge(); // what is active now, also when the change failed
            },
            ToggleMiniHud: () => Dispatcher.InvokeAsync(ToggleMiniHud),
            DisableDock: () => Dispatcher.InvokeAsync(HideCommandDockFromUser)));

        _commandDock.SetFanBadge(FanBadge());
        _commandDock.SetUpdateAvailable(_latestRelease?.TagName);
        return _commandDock;
    }

    private string FanBadge() => _gpuFanControl.ActiveMode switch
    {
        FanControlMode.CustomCurve => UiText.Pick("Eğri", "Curve"),
        FanControlMode.Manual => UiText.Pick("Sabit", "Manual"),
        _ => UiText.Pick("Oto", "Auto")
    };

    private void OnFanOverrideLost(string message) =>
        Dispatcher.BeginInvoke(() =>
        {
            _commandDock?.SetFanBadge(FanBadge());
            if (PanelFanControl.Visibility == Visibility.Visible) RefreshFanControlUi();
            ShowToast(message);
        });

    private void ToggleAttachedSectionFromDock(string tabTag, Rect dockVisibleDip, DockEdge dockEdge)
    {
        if (_isAttachedToDock && IsVisible && string.Equals(_attachedDockTab, tabTag, StringComparison.Ordinal))
        {
            CloseAttachedDrawer();
            return;
        }

        EnterAttachedDockMode(tabTag, dockVisibleDip, dockEdge);
    }

    private void EnterAttachedDockMode(string tabTag, Rect dockVisibleDip, DockEdge dockEdge)
    {
        _isAttachedToDock = true;
        _attachedDockTab = tabTag;

        SystemTools.AppFootprintOptimizer.ExitTrayLowFootprintMode();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        TopBarRowDef.Height = new GridLength(0);
        TopCommandBarBorder.Visibility = Visibility.Collapsed;
        SidebarColDef.Width = new GridLength(0);
        SidebarNavBorder.Visibility = Visibility.Collapsed;
        AttachedDockHeaderBar.Visibility = Visibility.Visible;

        AttachedDockSectionTitle.Text = tabTag switch
        {
            "overview" => UiText.Pick("Ana Sayfa", "Home"),
            "sechub" => UiText.Pick("Güvenlik", "Security"),
            "cleanhub" => UiText.Pick("Temizlik", "Cleaning"),
            "updateshub" => UiText.Pick("Güncellemeler", "Updates"),
            "syshub" => UiText.Pick("Sistem", "System"),
            "themestudio" => UiText.Pick("Tema", "Theme"),
            _ => "FOSHEPTIC"
        };
        BtnAttachedRescan.Content = UiText.Pick("Hızlı Tara", "Quick Scan");
        BtnAttachedStandalone.Content = UiText.Pick("Tam Pencere Modu ↗", "Full Window ↗");

        SwitchTab(tabTag);

        var work = SystemParameters.WorkArea;
        var drawerW = Math.Min(1080.0, Math.Max(820.0, work.Width - 32.0));
        var drawerH = Math.Min(640.0, Math.Max(480.0, work.Height - 72.0));
        Width = drawerW;
        Height = drawerH;

        switch (dockEdge)
        {
            case DockEdge.Bottom:
                Left = Math.Clamp(dockVisibleDip.Left + (dockVisibleDip.Width - drawerW) / 2.0, work.Left + 8, work.Right - drawerW - 8);
                Top = Math.Max(work.Top + 8, dockVisibleDip.Top - drawerH - 4);
                break;
            case DockEdge.Left:
                Left = Math.Min(work.Right - drawerW - 8, dockVisibleDip.Right + 4);
                Top = Math.Clamp(dockVisibleDip.Top + (dockVisibleDip.Height - drawerH) / 2.0, work.Top + 8, work.Bottom - drawerH - 8);
                break;
            case DockEdge.Right:
                Left = Math.Max(work.Left + 8, dockVisibleDip.Left - drawerW - 4);
                Top = Math.Clamp(dockVisibleDip.Top + (dockVisibleDip.Height - drawerH) / 2.0, work.Top + 8, work.Bottom - drawerH - 8);
                break;
            default:
                Left = Math.Clamp(dockVisibleDip.Left + (dockVisibleDip.Width - drawerW) / 2.0, work.Left + 8, work.Right - drawerW - 8);
                Top = Math.Min(work.Bottom - drawerH - 8, dockVisibleDip.Bottom + 4);
                break;
        }

        Topmost = true;
        ShowInTaskbar = false;
        Opacity = 1;
        Show();
        Activate();
        ResumeSamplingForVisiblePanel();
        WindowAnimations.AnimatePanelEntranceAsync(MainContentColumnGrid);
        _commandDock?.SetActiveAttachedTab(tabTag);
    }

    private const double TopBarHeight = 66, MenuWidth = 222;

    private void ExitAttachedDockMode()
    {
        if (!_isAttachedToDock) return;
        _isAttachedToDock = false;
        _attachedDockTab = null;

        TopBarRowDef.Height = new GridLength(TopBarHeight);
        TopCommandBarBorder.Visibility = Visibility.Visible;
        SidebarColDef.Width = new GridLength(MenuWidth);
        SidebarNavBorder.Visibility = Visibility.Visible;
        AttachedDockHeaderBar.Visibility = Visibility.Collapsed;

        Topmost = false;
        ShowInTaskbar = true;

        var studio = WindowAnimations.GetStudioBounds();
        Left = studio.Left;
        Top = studio.Top;
        Width = studio.Width;
        Height = studio.Height;

        _commandDock?.SetActiveAttachedTab(null);
    }

    private void CloseAttachedDrawer()
    {
        _isAttachedToDock = false;
        _attachedDockTab = null;
        TopBarRowDef.Height = new GridLength(TopBarHeight);
        TopCommandBarBorder.Visibility = Visibility.Visible;
        SidebarColDef.Width = new GridLength(MenuWidth);
        SidebarNavBorder.Visibility = Visibility.Visible;
        AttachedDockHeaderBar.Visibility = Visibility.Collapsed;
        Topmost = false;
        ShowInTaskbar = true;
        _commandDock?.SetActiveAttachedTab(null);
        HideToTray(showBalloon: false);
    }

    private void OnCloseAttachedDrawerClick(object sender, RoutedEventArgs args) => CloseAttachedDrawer();

    private void OnSwitchToStandaloneWindowClick(object sender, RoutedEventArgs args)
    {
        ExitAttachedDockMode();
        RestoreFromTray();
    }

    private void SyncCommandDockToggleUi()
    {
        var enabled = _commandDock?.IsDockEnabled ?? _settings.Load().EnableCommandDock;
        BtnToggleCommandDock.Content = enabled
            ? UiText.Pick("Üst Çubuk: Açık", "Top Bar: On")
            : UiText.Pick("Üst Çubuk: Kapalı", "Top Bar: Off");
        BtnToggleCommandDock.Style = (Style)FindResource(enabled ? "PrimaryButton" : "GhostButton");


        _trayIcon?.SetCommandDockChecked(enabled);
        ApplyToolSafetyLabels(); // ApplyLanguage calls this method, so the labels follow the language.
    }

    private void ToggleCommandDock()
    {
        var dock = EnsureCommandDockCreated();
        var nextEnabled = !dock.IsDockEnabled;
        dock.SetDockEnabled(nextEnabled);

        var updated = _settings.Load() with { EnableCommandDock = nextEnabled };
        _settings.Save(updated);
        SyncCommandDockToggleUi();

        ShowToast(nextEnabled
            ? UiText.Pick("Üst masaüstü çubuğu açıldı (fareyi ekranın en üstüne götürün).", "Top desktop bar enabled (move mouse to the top edge).")
            : UiText.Pick("Üst masaüstü çubuğu kapatıldı.", "Top desktop bar disabled."));
    }

    private void HideCommandDockFromUser()
    {
        if (_isAttachedToDock)
            CloseAttachedDrawer();
        _commandDock?.SetDockEnabled(false);
        var updated = _settings.Load() with { EnableCommandDock = false };
        _settings.Save(updated);
        SyncCommandDockToggleUi();
        ShowToast(UiText.Pick(
            "Üst masaüstü çubuğu kapatıldı. Ayarlar'dan veya sistem tepsisinden tekrar açabilirsiniz.",
            "Top desktop bar disabled. Re-open anytime from Settings or the system tray."));
    }

    private async void OnPcManagerBoostClick(object sender, RoutedEventArgs args)
    {
        Home.BtnPcMgrBoost.IsEnabled = false;
        try
        {
            ShowToast(await CleanRamFromDockAsync());
        }
        finally
        {
            Home.BtnPcMgrBoost.IsEnabled = true;
        }
    }

    private async Task<string> CleanRamFromDockAsync()
    {
        if (_autoOptimizer is null)
            return UiText.Pick("RAM temizlendi", "RAM trimmed");
        var res = await _autoOptimizer.CleanRamNowAsync();
        return UiText.Pick(
            $"RAM temizlendi: {ShellHelpers.FormatBytes(res.FreedBytes)} ({res.RamPercentBefore:0}% → {res.RamPercentAfter:0}%)",
            $"RAM cleaned: {ShellHelpers.FormatBytes(res.FreedBytes)} ({res.RamPercentBefore:0}% → {res.RamPercentAfter:0}%)");
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            if (CommandPaletteOverlay.Visibility == Visibility.Visible)
                CloseCommandPalette();
            else
                OpenCommandPalette();
        }
        else if (e.Key == Key.H && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            ToggleMiniHud();
        }
        else if (e.Key == Key.Escape && CommandPaletteOverlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            CloseCommandPalette();
        }
        else if (e.Key == Key.Escape && _isAttachedToDock && UpdateOverlay.Visibility != Visibility.Visible)
        {
            e.Handled = true;
            CloseAttachedDrawer();
        }
    }

    private void OnOpenCommandPaletteClick(object sender, RoutedEventArgs args) => OpenCommandPalette();
    private void OnCloseCommandPaletteClick(object sender, RoutedEventArgs args) => CloseCommandPalette();

    private void OpenCommandPalette()
    {
        _allCommands =
        [
            new(UiText.Pick("PC'mi Temizle", "Clean My PC"), () => OnHomeCleanClick(this, new RoutedEventArgs())),
            new(UiText.Pick("Hızlı Tarama Başlat", "Quick Scan"), () => OnRequestRescanClick(this, new RoutedEventArgs())),
            new(UiText.Pick("Akıllı Bakım Denetimi", "Smart Care Audit"), () => { SwitchTab("health"); OnSmartCareAuditClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("1-Tık Akıllı Bakım Uygula", "1-Click Smart Care Fix"), () => { SwitchTab("health"); OnSmartCareFixClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("RAM Temizle", "Clean RAM"), () => OnCleanRamNowClick(this, new RoutedEventArgs())),
            new(UiText.Pick("Kamera & Mikrofon İzleyici", "Camera & Mic Monitor"), () => { SwitchTab("pro-privacy"); OnRefreshCamMicClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Tarayıcı Eklenti Denetimi", "Browser Extensions"), () => { SwitchTab("pro-privacy"); OnScanExtensionsClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Revo Tipi Kaldırıcı", "Revo Uninstaller"), () => { SwitchTab("clean-apps"); OnLoadInstalledAppsClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Winget Güncellemeleri", "Winget Updates"), () => { SwitchTab("updateshub"); SubUpdWinget.IsChecked = true; OnCheckWingetClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Oyun Sunucusu Ping Testi", "Game Server Ping"), () => { SwitchTab("pro-net"); OnRunGamePingClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("LAN Cihaz Tarayıcı", "LAN Scanner"), () => { SwitchTab("pro-net"); OnScanLanClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Disk Hız Testi", "Disk Benchmark"), () => { SwitchTab("pro-boot"); OnRunDiskBenchClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Açılış Süresi Analizi", "Boot Analyzer"), () => { SwitchTab("pro-boot"); OnAnalyzeBootClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Format Öncesi Yedek", "Pre-Format Backup"), () => { SwitchTab("pro-boot"); OnExportPreFormatClick(this, new RoutedEventArgs()); }),
            new(UiText.Pick("Site Engelle (HOSTS)", "Block a Site (HOSTS)"), () => { SwitchTab("performance"); TxtHostsSite.BringIntoView(); TxtHostsSite.Focus(); }),
            new(UiText.Pick("Mini HUD Aç / Kapat", "Toggle Mini HUD"), ToggleMiniHud),
            new(UiText.Pick("Güncellemeleri Denetle", "Check Updates"), () => OnOpenUpdateModalClick(this, new RoutedEventArgs())),
            .. PageCommands()
        ];
        TxtCommandSearch.Text = string.Empty;
        CommandPaletteList.ItemsSource = _allCommands;
        if (_allCommands.Count > 0) CommandPaletteList.SelectedIndex = 0;
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        WindowAnimations.AnimatePanelEntranceAsync(CommandPaletteOverlay);
        TxtCommandSearch.Focus();
    }

    /// <summary>Every page, taken from the tabs themselves so that none can be forgotten.</summary>
    internal IEnumerable<CommandPaletteItem> PageCommands()
    {
        yield return new(UiText.Pick("Ana Sayfa", "Home"), () => SwitchTab("overview"));
        yield return new(UiText.Pick("Güncellemeler", "Updates"), () => SwitchTab("updateshub"), "driver sürücü windows update winget");
        foreach (var tab in Tabs())
        {
            if (tab.Tag is string tag) yield return new(tab.Content?.ToString() ?? tag, () => SwitchTab(tag), PageWords.GetValueOrDefault(tag, ""));
        }
    }

    /// <summary>What people may call the things on a page, in both languages.</summary>
    private static readonly Dictionary<string, string> PageWords = new()
    {
        ["findings"] = "risk şüpheli virüs suspicious virus izin listesi",
        ["evidence"] = "kanıt evidence bütün kayıtlar all records",
        ["thirdparty"] = "program yazılım software yayıncı publisher",
        ["usb"] = "bellek stick flash aygıt device",
        ["report"] = "rapor html json dışa aktar export özet summary",
        ["settings"] = "ayar dil language tepsi tray hud açılış",
        ["themestudio"] = "renk görünüm color appearance",
        ["intel"] = "hile cheat tehdit threat bilgi",
        ["securitycenter"] = "virüs antivirüs antivirus dışlama exclusion vault",
        ["pro-guard"] = "firewall internet engelle block hosts yedek backup",
        ["pro-privacy"] = "kamera mikrofon camera microphone eklenti extension telemetri telemetry hosts usb",
        ["anticheat"] = "anti-cheat hile valorant vanguard faceit secure boot tpm",
        ["inspector"] = "dosya doğrula verify sha hash virustotal imza signature",
        ["deepinspect"] = "ağ bağlantı network kernel driver sürücü işlem process memory bellek",
        ["clean-guided"] = "temizlik önbellek cache geçici temp çöp junk",
        ["clean-repair"] = "sfc dism onarım repair geri yükleme noktası restore point kalıntı remnants",
        ["clean-disk"] = "büyük dosya large files çift duplicate depolama storage",
        ["clean-apps"] = "program kaldır uninstall revo zamanlanmış görev scheduled task sağ tık context menu",
        ["clean-cache"] = "önbellek cache tarayıcı browser kalıntı leftover gpu shader hariç tut exclude",
        ["clean-unlock"] = "kilitli locked silinemiyor in use",
        ["performance"] = "ram bellek güç planı power plan oyun modu game mode hags dns",
        ["startup"] = "açılış boot otomatik başlat autostart",
        ["deeptweaks"] = "tweak optimizasyon optimize ince ayar",
        ["undo"] = "geri yükle restore varsayılan default",
        ["health"] = "sıcaklık temperature cpu gpu disk smart ssd",
        ["fancontrol"] = "gpu ekran kartı soğutma cooling",
        ["pro-net"] = "ping dns sunucu server cihaz device wifi",
        ["pro-boot"] = "hız testi speed test benchmark format",
        ["netgamediag"] = "mavi ekran blue screen çökme dns sürücü driver pil battery",
        ["diff"] = "karşılaştır baseline fark",
        ["history"] = "geçmiş rapor report izin listesi allowlist",
    };

    internal static List<CommandPaletteItem> FindCommands(IReadOnlyList<CommandPaletteItem> commands, string query) =>
    [
        // A name that matches comes before a page that only has something to do with it.
        .. commands.Where(c => SmartTriage.ContainsWords(query, c.Title)),
        .. commands.Where(c => !SmartTriage.ContainsWords(query, c.Title) && SmartTriage.ContainsWords(query, c.Title, c.Words))
    ];

    private void CloseCommandPalette() => CommandPaletteOverlay.Visibility = Visibility.Collapsed;

    private void OnCommandSearchTextChanged(object sender, TextChangedEventArgs args)
    {
        var q = TxtCommandSearch.Text.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allCommands
            : FindCommands(_allCommands, q);
        CommandPaletteList.ItemsSource = filtered;
        if (filtered.Count > 0) CommandPaletteList.SelectedIndex = 0;
    }

    private void OnCommandSearchPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && CommandPaletteList.Items.Count > 0)
        {
            CommandPaletteList.SelectedIndex = Math.Min(CommandPaletteList.Items.Count - 1, CommandPaletteList.SelectedIndex + 1);
            CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && CommandPaletteList.Items.Count > 0)
        {
            CommandPaletteList.SelectedIndex = Math.Max(0, CommandPaletteList.SelectedIndex - 1);
            CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && CommandPaletteList.SelectedItem is CommandPaletteItem item)
        {
            e.Handled = true;
            CloseCommandPalette();
            item.Execute();
        }
    }

    private void OnCommandPaletteDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CommandPaletteList.SelectedItem is CommandPaletteItem item)
        {
            CloseCommandPalette();
            item.Execute();
        }
    }
}
