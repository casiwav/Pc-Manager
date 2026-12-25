using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner;

public partial class ScanWindow
{
    private TrayIconService? _trayIcon;
    private AutoOptimizerService? _autoOptimizer;
    private bool _forceExit;
    private bool _shuttingDown;
    private CheckBox? _chkMiniHudHotkey;
    private Task _gameRecovery = Task.CompletedTask;
    private bool _suppressAutoOptEvents;
    private DispatcherTimer? _trayThermalTimer;
    private DateTimeOffset _lastTrayFailureUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAutoRamBalloonUtc = DateTimeOffset.MinValue;

    internal static readonly TimeSpan TrayThermalInterval = TimeSpan.FromSeconds(60);

    private void InitializeTrayAndAutoOptimizer()
    {
        var data = _settings.Load();
        _autoOptimizer = new AutoOptimizerService(data, _perf);
        _autoOptimizer.AutoCleanCompleted += result =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                var msg = UiText.Pick(
                    $"Oto RAM temizliği: {ShellHelpers.FormatBytes(result.FreedBytes)} açıldı ({result.RamPercentBefore:0}% → {result.RamPercentAfter:0}%)",
                    $"Auto RAM clean: freed {ShellHelpers.FormatBytes(result.FreedBytes)} ({result.RamPercentBefore:0}% → {result.RamPercentAfter:0}%)");
                AutoRamResultText.Text = msg;
                OverviewRamStatusText.Text = msg;
                if (IsVisible)
                {
                    ShowToast(msg);
                }
                else if (AutoOptimizerService.ShouldShowBalloon(result.FreedBytes, DateTimeOffset.UtcNow, _lastAutoRamBalloonUtc))
                {
                    _lastAutoRamBalloonUtc = DateTimeOffset.UtcNow;
                    _trayIcon?.ShowBalloon("Fosheptic", msg);
                }
            });
        };
        _autoOptimizer.StartBackgroundLoop();
        StartTrayThermalWatch();

        _trayIcon = new TrayIconService(
            onOpen: () => Dispatcher.InvokeAsync(RestoreFromTray),
            onCleanRam: () => Dispatcher.InvokeAsync(() => _ = RunCleanRamNowAsync(fromTray: true)),
            onQuickScan: () => Dispatcher.InvokeAsync(() =>
            {
                RestoreFromTray();
                OnRequestRescanClick(this, new RoutedEventArgs());
            }),
            onExit: () => Dispatcher.InvokeAsync(ExitCompletely),
            onToggleMiniHud: () => Dispatcher.InvokeAsync(ToggleMiniHud),
            onFanAuto: () => Dispatcher.InvokeAsync(() =>
            {
                var res = _gpuFanControl.ApplyAuto();
                ShowToast(res.Message);
                if (PanelFanControl.Visibility == Visibility.Visible) RefreshFanControlUi();
            }),
            onFanCurve: () => Dispatcher.InvokeAsync(() =>
            {
                var res = _gpuFanControl.ApplyCustomCurve(_gpuFanControl.CurrentCurve);
                ShowToast(res.Message);
                if (PanelFanControl.Visibility == Visibility.Visible) RefreshFanControlUi();
            }),
            onToggleCommandDock: () => Dispatcher.InvokeAsync(ToggleCommandDock));

        InitializeAutoOptimizationUi(data);
        InitializeCommandDock(data);
        InitializeSavedToggles(data);
    }

    // Toggles that live in other files of this window: restore them, then save every change.
    private void InitializeSavedToggles(AppSettingsData data)
    {
        ChkThermalAlert.IsChecked = data.ThermalAlertEnabled;
        RoutedEventHandler saveThermal = (_, _) =>
            _settings.Update(s => s with { ThermalAlertEnabled = ChkThermalAlert.IsChecked == true });
        ChkThermalAlert.Checked += saveThermal;
        ChkThermalAlert.Unchecked += saveThermal;

        _miniHud ??= new MiniHudWindow();
        var hud = _miniHud;
        hud.IsVisibleChanged += (_, _) =>
        {
            // Closing the app hides the HUD too; that is not the user's choice.
            if (_shuttingDown || hud.IsClosingWindow) return;
            _settings.Update(s => s with { ShowMiniHud = hud.IsVisible });
        };
        if (data.ShowMiniHud)
            hud.Show();

        AddMiniHudHotkeyCheckBox(data);
        _ = RestoreGameWatcherAsync(data.GameWatcherEnabled);
    }

    private async Task RestoreGameWatcherAsync(bool enabled)
    {
        try
        {
            // First undo what an unfinished earlier run changed, or the watcher would back up the wrong power plan.
            await _gameRecovery;
        }
        catch (Exception ex)
        {
            Entry.WriteCrashLog("GameModeRecovery.Exception", ex);
        }
        if (_shuttingDown) return;

        if (enabled)
            ChkGameWatcherEnabled.IsChecked = true;
        RoutedEventHandler save = (_, _) =>
            _settings.Update(s => s with { GameWatcherEnabled = ChkGameWatcherEnabled.IsChecked == true });
        ChkGameWatcherEnabled.Checked += save;
        ChkGameWatcherEnabled.Unchecked += save;
    }

    private void AddMiniHudHotkeyCheckBox(AppSettingsData data)
    {
        if (ChkStartWithWindowsTray.Parent is not Panel panel) return;

        _chkMiniHudHotkey = new CheckBox
        {
            IsChecked = data.MiniHudHotkeyEnabled,
            Foreground = ChkStartWithWindowsTray.Foreground,
            FontWeight = ChkStartWithWindowsTray.FontWeight,
            FontSize = ChkStartWithWindowsTray.FontSize,
            Margin = new Thickness(0, 8, 0, 0)
        };
        RoutedEventHandler changed = (_, _) =>
        {
            var enabled = _chkMiniHudHotkey.IsChecked == true;
            _settings.Update(s => s with { MiniHudHotkeyEnabled = enabled });
            UpdateMiniHudHotkey(enabled);
            UpdateMiniHudHotkeyText();
        };
        _chkMiniHudHotkey.Checked += changed;
        _chkMiniHudHotkey.Unchecked += changed;
        panel.Children.Add(_chkMiniHudHotkey);
        UpdateMiniHudHotkeyText();
    }

    private void UpdateMiniHudHotkeyText()
    {
        var enabled = _chkMiniHudHotkey?.IsChecked ?? _settings.Load().MiniHudHotkeyEnabled;
        if (_chkMiniHudHotkey is not null)
            _chkMiniHudHotkey.Content = UiText.Pick("Ctrl+Shift+H her yerde Mini HUD'u açar", "Ctrl+Shift+H opens the Mini HUD anywhere");
        BtnToggleMiniHud.ToolTip = enabled == true
            ? UiText.Pick("Mini HUD Aç / Kapat (Ctrl+Shift+H)", "Toggle Mini HUD (Ctrl+Shift+H)")
            : UiText.Pick("Mini HUD Aç / Kapat", "Toggle Mini HUD");
    }

    // Live sampling stops while the window is in the tray, so the thermal alert gets its own slow tick.
    private void StartTrayThermalWatch()
    {
        _trayThermalTimer = new DispatcherTimer { Interval = TrayThermalInterval };
        _trayThermalTimer.Tick += async (_, _) =>
        {
            if (_liveSamplingActive || ChkThermalAlert.IsChecked != true) return;
            try
            {
                var (cpuTempC, gpuTempC) = await SystemHealthMonitor.CaptureTemperaturesAsync();
                CheckThermalAlert(cpuTempC, gpuTempC);
            }
            catch (Exception ex)
            {
                Entry.WriteCrashLog("TrayThermalWatch.Exception", ex);
            }
        };
        _trayThermalTimer.Start();
    }

    /// <summary>Shows a tray notification for an error raised while the window is hidden.</summary>
    internal bool TryReportTrayFailure(string message)
    {
        if (_trayIcon is null) return false;
        var now = DateTimeOffset.UtcNow;
        if (now - _lastTrayFailureUtc >= TimeSpan.FromMinutes(1))
        {
            _lastTrayFailureUtc = now;
            _trayIcon.ShowBalloon("Fosheptic", message);
        }
        return true;
    }

    private void DisposeTrayAndAutoOptimizer()
    {
        _trayThermalTimer?.Stop();
        _trayThermalTimer = null;
        _autoOptimizer?.StopBackgroundLoop();
        _autoOptimizer?.Dispose();
        _autoOptimizer = null;
        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    private void InitializeAutoOptimizationUi(AppSettingsData data)
    {
        _suppressAutoOptEvents = true;

        CmbAutoRamThreshold.ItemsSource = new[] { "70%", "75%", "80%", "85%" };

        ChkAutoRamClean.IsChecked = data.AutoRamCleanEnabled;
        ChkAutoTrimIdle.IsChecked = data.AutoTrimIdleProcesses;
        ChkAutoTempStartup.IsChecked = data.AutoTempCleanOnStartup;
        ChkMinimizeToTray.IsChecked = data.MinimizeToTray;
        data = SyncAutoStartTask(data);

        CmbAutoRamThreshold.SelectedItem = data.AutoRamThresholdPercent switch
        {
            <= 70 => "70%",
            <= 75 => "75%",
            <= 80 => "80%",
            _ => "85%"
        };

        _suppressAutoOptEvents = false;
        UpdateOverviewQuickCards(data);
    }

    // settings.json decides; the scheduled task is created, repaired or removed to match it.
    private AppSettingsData SyncAutoStartTask(AppSettingsData data)
    {
        var state = WindowsAutoStartService.ReadTaskState();
        if (state is null)
        {
            ChkStartWithWindowsTray.IsChecked = data.StartWithWindowsInTray;
            return data;
        }

        var plan = WindowsAutoStartService.Plan(
            data.StartWithWindowsInTray, data.AutoStartChoiceRecorded, state, Environment.ProcessPath, System.IO.File.Exists);
        var taskEnabled = state is { Exists: true, Enabled: true };
        if (plan.Action == AutoStartAction.Register)
            taskEnabled = WindowsAutoStartService.SetEnabledDetailed(true, plan.TargetPath).IsEnabled;
        else if (plan.Action == AutoStartAction.Remove)
            taskEnabled = WindowsAutoStartService.SetEnabledDetailed(false).IsEnabled;

        if (data.StartWithWindowsInTray != plan.Setting || !data.AutoStartChoiceRecorded)
        {
            data = data with { StartWithWindowsInTray = plan.Setting, AutoStartChoiceRecorded = true };
            _settings.Save(data);
        }

        ChkStartWithWindowsTray.IsChecked = plan.Setting && taskEnabled;
        return data;
    }

    private void OnAutoOptSettingChanged(object sender, RoutedEventArgs args)
    {
        if (_suppressAutoOptEvents || !IsLoaded) return;

        var threshold = (CmbAutoRamThreshold.SelectedItem as string) switch
        {
            "70%" => 70,
            "80%" => 80,
            "85%" => 85,
            _ => 75
        };

        // Only the startup checkbox touches the task and the saved choice.
        var startupToggled = ReferenceEquals(sender, ChkStartWithWindowsTray);
        var startWithWindows = ChkStartWithWindowsTray.IsChecked == true;
        var autoStartRes = startupToggled
            ? WindowsAutoStartService.SetEnabledDetailed(startWithWindows)
            : new AutoStartOperationResult(true, startWithWindows, string.Empty);
        if (!autoStartRes.Success)
        {
            _suppressAutoOptEvents = true;
            ChkStartWithWindowsTray.IsChecked = autoStartRes.IsEnabled;
            _suppressAutoOptEvents = false;
            startWithWindows = autoStartRes.IsEnabled;
            ShowToast(UiText.Pick(
                $"Windows başlangıç görevi güncellenemedi: {autoStartRes.Message}",
                $"Could not update Windows startup task: {autoStartRes.Message}"));
        }

        var updated = _settings.Update(s => s with
        {
            AutoRamCleanEnabled = ChkAutoRamClean.IsChecked == true,
            AutoRamThresholdPercent = threshold,
            AutoTrimIdleProcesses = ChkAutoTrimIdle.IsChecked == true,
            AutoTempCleanOnStartup = ChkAutoTempStartup.IsChecked == true,
            MinimizeToTray = ChkMinimizeToTray.IsChecked == true,
            StartWithWindowsInTray = startupToggled ? startWithWindows : s.StartWithWindowsInTray,
            AutoStartChoiceRecorded = startupToggled || s.AutoStartChoiceRecorded
        });

        _autoOptimizer?.UpdateSettings(updated);
        UpdateOverviewQuickCards(updated);
        if (autoStartRes.Success)
        {
            if (ReferenceEquals(sender, ChkStartWithWindowsTray))
            {
                ShowToast(UiText.Pick(
                    startWithWindows
                        ? "Windows başlangıç görevi (Task Scheduler) etkinleştirildi."
                        : "Windows başlangıç görevi (Task Scheduler) kaldırıldı.",
                    startWithWindows
                        ? "Windows startup task (Task Scheduler) enabled."
                        : "Windows startup task (Task Scheduler) removed."));
            }
            else
            {
                ShowToast(UiText.Pick("Otomasyon ayarları kaydedildi.", "Automation settings saved."));
            }
        }
    }

    private void UpdateOverviewQuickCards(AppSettingsData? data = null)
    {
        var cfg = data ?? _settings.Load();
        var (usedPct, _, _) = AutoOptimizerService.ReadMemoryStatus();
        OverviewHealthQuickText.Text = usedPct > 0
            ? UiText.Pick($"Canlı RAM: {usedPct.ToString("0", CultureInfo.InvariantCulture)}% · CPU / GPU", $"Live RAM: {usedPct.ToString("0", CultureInfo.InvariantCulture)}% · CPU / GPU")
            : UiText.Pick("Canlı CPU / GPU / RAM", "Live CPU / GPU / RAM");

        var trayState = cfg.MinimizeToTray ? UiText.Pick("Açık", "On") : UiText.Pick("Kapalı", "Off");
        var ramState = cfg.AutoRamCleanEnabled
            ? $"≥{cfg.AutoRamThresholdPercent}%"
            : UiText.Pick("Kapalı", "Off");
        var isBootEnabled = WindowsAutoStartService.IsEnabled();
        var bootState = isBootEnabled
            ? UiText.Pick("Açık", "On")
            : UiText.Pick("Kapalı", "Off");
        OverviewAutoBoostStatusText.Say(
            $"Tepsi: {trayState} · Oto RAM: {ramState} · Açılış: {bootState}",
            $"Tray: {trayState} · Auto RAM: {ramState} · Boot: {bootState}");
        BtnQuickOverviewBootTray.Content = isBootEnabled
            ? UiText.Pick("Açılış Tepsi: Açık", "Boot Tray: On")
            : UiText.Pick("Açılış Tepsi: Kapalı", "Boot Tray: Off");
    }

    private void OnToggleQuickBootTrayClick(object sender, RoutedEventArgs args)
    {
        ChkStartWithWindowsTray.IsChecked = !(ChkStartWithWindowsTray.IsChecked == true);
    }

    private async void OnCleanRamNowClick(object sender, RoutedEventArgs args)
    {
        await RunCleanRamNowAsync(fromTray: false);
    }

    private async Task RunCleanRamNowAsync(bool fromTray)
    {
        if (_autoOptimizer is null) return;
        BtnAutoCleanRamNow.IsEnabled = false;
        BtnQuickOverviewRam.IsEnabled = false;
        try
        {
            var res = await _autoOptimizer.CleanRamNowAsync();
            var text = UiText.Pick(
                $"RAM temizlendi: {ShellHelpers.FormatBytes(res.FreedBytes)} açıldı ({res.RamPercentBefore.ToString("0.0", UiText.Numbers)}% → {res.RamPercentAfter.ToString("0.0", UiText.Numbers)}%)",
                $"RAM cleaned: freed {ShellHelpers.FormatBytes(res.FreedBytes)} ({res.RamPercentBefore.ToString("0.0", UiText.Numbers)}% → {res.RamPercentAfter.ToString("0.0", UiText.Numbers)}%)");
            AutoRamResultText.Text = text;
            OverviewRamStatusText.Text = text;
            UpdateOverviewQuickCards();
            if (fromTray && !IsVisible)
                _trayIcon?.ShowBalloon("Fosheptic", text);
            else
                ShowToast(text);
        }
        finally
        {
            BtnAutoCleanRamNow.IsEnabled = true;
            BtnQuickOverviewRam.IsEnabled = true;
        }
    }

    // =========================================================================
    // SYSTEM TRAY ACTIONS
    // =========================================================================

    private void OnHideToTrayClick(object sender, RoutedEventArgs args)
    {
        HideToTray(showBalloon: true);
    }

    private void HideToTray(bool showBalloon)
    {
        _commandDock?.SetActiveAttachedTab(null);
        StopHealthAutoRefresh();
        Hide();
        SystemTools.AppFootprintOptimizer.EnterTrayLowFootprintMode();
        if (showBalloon)
        {
            _trayIcon?.ShowBalloon(
                "Fosheptic",
                UiText.Pick(
                    "Fosheptic sistem tepsisinde çalışmaya devam ediyor. Açmak için simgeye çift tıklayın.",
                    "Fosheptic is running in the system tray. Double-click the icon to restore."));
        }
    }

    private void RestoreFromTray()
    {
        ExitAttachedDockMode();
        SystemTools.AppFootprintOptimizer.ExitTrayLowFootprintMode();
        Opacity = 1;
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        ResumeSamplingForVisiblePanel();
    }

    private void ExitCompletely()
    {
        _forceExit = true;
        Close();
        // A running scan is cancelled first and then closes the window itself.
        if (!_running)
            Application.Current?.Shutdown();
    }

    // Sign-out, shutdown or an installer closing the app: really exit, do not hide to the tray.
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs args)
    {
        _forceExit = true;
        _shuttingDown = true;
        _gpuFanControl.RestoreAuto();
        _gameMode.Dispose();
    }

    // =========================================================================
    // OVERVIEW QUICK-ACTION NAVIGATION
    // =========================================================================

    private void OnJumpToHealthClick(object sender, RoutedEventArgs args)
    {
        CatSystem.IsChecked = true;
        NavHealth.IsChecked = true;
        SwitchTab("health");
    }

    private void OnJumpToPerformanceClick(object sender, RoutedEventArgs args)
    {
        CatSystem.IsChecked = true;
        NavPerformance.IsChecked = true;
        SwitchTab("performance");
    }

    // =========================================================================
    // SAFE FINDING CLEANER (MOVE TO RECYCLE BIN + CLEAN TRACE / LOG)
    // =========================================================================

    private static void UpdateRecycleButtonState(Button button, string? path, Analysis.FileClassification? classification = null)
    {
        if (classification is { } cls)
        {
            var guidance = Analysis.SmartTriage.GetPlainSafetyGuidance(cls, UiText.IsTurkish);
            if (!guidance.SafeToDelete)
            {
                button.IsEnabled = false;
                button.ToolTip = $"{guidance.SafetyBadge} — {guidance.PlainExplanation}";
                return;
            }
        }

        var canClean = FindingCleaner.CanSafelyClean(path, out var reason);
        button.IsEnabled = canClean;
        button.ToolTip = canClean
            ? UiText.Pick("Dosyayı güvenle Windows Geri Dönüşüm Kutusu'na taşır.", "Safely moves this file to the Windows Recycle Bin.")
            : reason;
    }

    private static void UpdateCleanTraceButtonState(Button button, string? path, string? name, string? source, Analysis.FileClassification cls)
    {
        var canClean = FindingCleaner.CanCleanTrace(path, name, source, cls, out var reason);
        button.IsEnabled = canClean;
        button.ToolTip = canClean
            ? UiText.Pick("İlgili Prefetch / Recent kısayol izlerini Geri Dönüşüm Kutusu'na taşır ve kaydı temizler.", "Safely recycles matching Prefetch / Recent traces and marks this log cleared.")
            : reason;
    }

    private bool ConfirmAndCleanTrace(string? path, string? name, string? source, Analysis.FileClassification cls)
    {
        if (!FindingCleaner.CanCleanTrace(path, name, source, cls, out var reason))
        {
            ShowToast(reason);
            return false;
        }

        var label = !string.IsNullOrWhiteSpace(path) ? path : (name ?? source ?? "trace");
        var confirm = MessageBox.Show(
            this,
            UiText.Pick(
                $"Bu öğeye ait Prefetch / Recent iz kayıtları güvenle temizlenecek:\n\n{label}\n\nOnaylıyor musunuz?",
                $"Clean matching Prefetch / Recent traces and clear this log entry?\n\n{label}"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return false;

        var res = FindingCleaner.CleanTraceOrLog(path, name, source, cls);
        ShowToast(res.Message);
        return res.Success;
    }

    private bool AskResetUsnJournalIfNeeded(IEnumerable<(string? Source, string? SourceLabel)> items)
    {
        var hasUsn = items.Any(i =>
            string.Equals(i.Source, "usn", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(i.SourceLabel) && i.SourceLabel.Contains("USN", StringComparison.OrdinalIgnoreCase)));
        if (!hasUsn) return false;

        var res = MessageBox.Show(
            this,
            UiText.Pick(
                "Seçili öğeler arasında 'NTFS USN File Journal' kayıtları var. Yönetici olarak çalışıyorsanız Windows NTFS USN Günlüğü'nü (fsutil usn deletejournal /d C:) sıfırlamak ister misiniz?",
                "Selected items include 'NTFS USN File Journal' entries. If running as Administrator, would you also like to reset the Windows NTFS USN Journal (fsutil usn deletejournal /d C:)?"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        return res == MessageBoxResult.Yes;
    }

    private void ReloadActiveRecordAfterStoreClean()
    {
        if (_activeRecord is null) return;
        var reloaded = _store.Load(_activeRecord.Id);
        if (reloaded is not null)
            BindScanRecord(reloaded);
        else
        {
            RefreshFindingsGrid();
            RefreshEvidenceGrid();
        }
    }

    private void OnCleanTraceSelectedFindingClick(object sender, RoutedEventArgs args)
    {
        var selected = FindingsGrid.SelectedItems.OfType<FindingRowVm>().Where(f => !f.IsIndicator).ToList();
        if (selected.Count == 0 && _selectedFinding is { IsIndicator: false })
            selected.Add(_selectedFinding);
        if (selected.Count == 0) return;

        var confirm = MessageBox.Show(
            this,
            UiText.Pick(
                $"{selected.Count} seçili bulguya ait Prefetch / Recent / BAM / MuiCache izleri temizlenecek ve tüm kayıtlı taramalardan kaldırılacak. Onaylıyor musunuz?",
                $"Clean Prefetch / Recent / BAM / MuiCache traces for {selected.Count} selected item(s) and remove them from all stored scans?"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var resetUsn = AskResetUsnJournalIfNeeded(selected.Select(f => ((string?)f.SourceId, (string?)f.SourceLabel)));
        var targets = selected.Select(f => new FindingTraceTarget(f.Path, f.RawTitle, f.SourceId)).ToList();
        var batchRes = FindingCleaner.CleanFindingTracesBatch(targets, resetUsn);
        ApplyBatchTraceCleanResult(batchRes);
    }

    private void OnCleanTraceSelectedEvidenceClick(object sender, RoutedEventArgs args)
    {
        var selected = EvidenceGrid.SelectedItems.OfType<EvidenceRowVm>().ToList();
        if (selected.Count == 0) return;

        var confirm = MessageBox.Show(
            this,
            UiText.Pick(
                $"{selected.Count} seçili kanıt öğesinin iz ve kayıtları temizlenecek. Onaylıyor musunuz?",
                $"Clean traces and stored log entries for {selected.Count} selected evidence item(s)?"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var resetUsn = AskResetUsnJournalIfNeeded(selected.Select(e => ((string?)e.SourceId, (string?)e.SourceLabel)));
        var targets = selected.Select(e => new FindingTraceTarget(e.FullPath, e.Title, e.SourceId)).ToList();
        var batchRes = FindingCleaner.CleanFindingTracesBatch(targets, resetUsn);
        ApplyBatchTraceCleanResult(batchRes);
    }

    private void ApplyBatchTraceCleanResult(BatchTraceCleanResult batchRes)
    {
        if (batchRes.ActuallyCleanedOnOs && batchRes.ClearedKeys.Count > 0)
        {
            _store.RemoveItemsFromAllStoredScans(batchRes.ClearedKeys);
            ReloadActiveRecordAfterStoreClean();
        }

        if (batchRes.ActuallyCleanedOnOs)
        {
            var msg = !string.IsNullOrWhiteSpace(batchRes.Summary)
                ? batchRes.Summary
                : UiText.Pick(
                    $"{batchRes.CleanedArtifactsCount} OS izi temizlendi (Prefetch: {batchRes.DeletedPrefetchCount}, Recent: {batchRes.DeletedRecentCount}, Kayıt Defteri: {batchRes.DeletedRegistryTraceCount}).",
                    $"Cleaned {batchRes.CleanedArtifactsCount} OS artifact(s) (Prefetch: {batchRes.DeletedPrefetchCount}, Recent: {batchRes.DeletedRecentCount}, Registry: {batchRes.DeletedRegistryTraceCount}).");
            ShowToast(msg);
            return;
        }

        var lockedMsg = !string.IsNullOrWhiteSpace(batchRes.RemainingLockedReason)
            ? UiText.Pick(
                $"PC üzerinde iz temizlenemedi ({batchRes.RemainingLockedReason}) — bulgu listede tutuldu.",
                $"No OS trace removed ({batchRes.RemainingLockedReason}) — finding kept in list.")
            : (!string.IsNullOrWhiteSpace(batchRes.Summary)
                ? batchRes.Summary
                : UiText.Pick(
                    "PC üzerinde silinecek aktif iz bulunamadı — bulgu listede tutuldu.",
                    "No removable OS traces found — finding kept in list."));
        ShowToast(lockedMsg);
    }

    private bool ConfirmAndRecyclePath(string? path)
    {
        if (!FindingCleaner.CanSafelyClean(path, out var reason))
        {
            ShowToast(reason);
            return false;
        }

        var confirm = MessageBox.Show(
            this,
            UiText.Pick(
                $"Bu dosya Windows Geri Dönüşüm Kutusu'na taşınacak (kalıcı silinmez):\n\n{path}\n\nOnaylıyor musunuz?",
                $"Move this file to the Windows Recycle Bin (reversible)?\n\n{path}"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return false;

        var res = FindingCleaner.MoveFindingToRecycleBin(path);
        ShowToast(res.Message);
        return res.Success;
    }

    private void OnRecycleSelectedFindingClick(object sender, RoutedEventArgs args)
    {
        var selected = FindingsGrid.SelectedItems.OfType<FindingRowVm>().Where(f => !f.IsIndicator).ToList();
        if (selected.Count == 0 && _selectedFinding is { IsIndicator: false })
            selected.Add(_selectedFinding);
        if (selected.Count == 0) return;

        var paths = selected.Select(f => f.Path).Where(p => FindingCleaner.CanSafelyClean(p, out _)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0)
        {
            ShowToast(UiText.Pick("Seçili öğeler arasında geri dönüşüme taşınabilir dosya yok.", "No safely recyclable files in selection."));
            return;
        }

        var confirm = MessageBox.Show(
            this,
            UiText.Pick(
                $"{paths.Count} dosya Windows Geri Dönüşüm Kutusu'na taşınacak (geri alınabilir). Onaylıyor musunuz?",
                $"Move {paths.Count} file(s) to the Windows Recycle Bin (reversible)?"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var moved = 0;
        foreach (var p in paths)
        {
            if (FindingCleaner.MoveFindingToRecycleBin(p).Success) moved++;
        }
        RefreshFindingsGrid();
        ShowToast(UiText.Pick($"{moved}/{paths.Count} dosya geri dönüşüme taşındı.", $"Moved {moved}/{paths.Count} file(s) to Recycle Bin."));
    }

    private void OnRecycleSelectedEvidenceClick(object sender, RoutedEventArgs args)
    {
        var selected = EvidenceGrid.SelectedItems.OfType<EvidenceRowVm>().ToList();
        if (selected.Count == 0) return;

        var paths = selected.Select(e => e.FullPath).Where(p => FindingCleaner.CanSafelyClean(p, out _)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0)
        {
            ShowToast(UiText.Pick("Seçili öğeler arasında geri dönüşüme taşınabilir dosya yok.", "No safely recyclable files in selection."));
            return;
        }

        var confirm = MessageBox.Show(
            this,
            UiText.Pick(
                $"{paths.Count} dosya Windows Geri Dönüşüm Kutusu'na taşınacak. Onaylıyor musunuz?",
                $"Move {paths.Count} file(s) to the Windows Recycle Bin?"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var moved = 0;
        foreach (var p in paths)
        {
            if (FindingCleaner.MoveFindingToRecycleBin(p).Success) moved++;
        }
        RefreshEvidenceGrid();
        ShowToast(UiText.Pick($"{moved}/{paths.Count} dosya geri dönüşüme taşındı.", $"Moved {moved}/{paths.Count} file(s) to Recycle Bin."));
    }

    private void OnInspectorRecycleClick(object sender, RoutedEventArgs args)
    {
        if (_lastInspection is null) return;
        if (ConfirmAndRecyclePath(_lastInspection.FullPath))
            UpdateRecycleButtonState(BtnInspRecycle, _lastInspection.FullPath);
    }

    // =========================================================================
    // DEEP PC TWEAK SUITE (DeepTweakEngine — 19 SAFE, 100% REVERSIBLE TWEAKS)
    // =========================================================================

    private readonly DeepTweakEngine _deepTweaks = new();
    private IReadOnlyList<DeepTweakState> _allDeepTweakStates = [];
    private string _deepTweakCategoryFilter = "ALL";
    private bool _deepTweaksLoaded;

    private async Task RefreshDeepTweaksAsync()
    {
        _deepTweaksLoaded = true;
        _allDeepTweakStates = await Task.Run(() => _deepTweaks.ReadAllStates());
        ApplyDeepTweakFilter();
        var hasBackup = _deepTweaks.HasBackup();
        BtnTweakRestoreAll.IsEnabled = hasBackup;
        DeepTweaksStatusText.Text = hasBackup
            ? UiText.Pick(
                "Yedek mevcut (deep-tweaks-backup.json) — 1 tıkla tüm değişiklikleri geri alabilirsiniz. Defender, Windows Update, Ses, Bluetooth ve Pagefile asla değiştirilmez.",
                "Backup saved (deep-tweaks-backup.json) — 1-Click Restore reverts all changes. Never touches Defender, Windows Update, Audio, Bluetooth, Printing, or Pagefile.")
            : UiText.Pick(
                "Her ayar yazılmadan önce mevcut değerini deep-tweaks-backup.json içine yedekler. Defender, Windows Update, Ses, Bluetooth ve Pagefile asla değiştirilmez.",
                "Every tweak snapshots its exact prior value to deep-tweaks-backup.json. Never touches Defender, Windows Update, Audio, Bluetooth, Printing, or Pagefile.");
    }

    private void ApplyDeepTweakFilter()
    {
        IEnumerable<DeepTweakState> pool = _allDeepTweakStates;
        if (!string.Equals(_deepTweakCategoryFilter, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            pool = pool.Where(s => string.Equals(s.Definition.Category.ToString(), _deepTweakCategoryFilter, StringComparison.OrdinalIgnoreCase));
        }
        DeepTweaksItemsControl.ItemsSource = pool.Select(DeepTweakRowVm.From).ToList();
    }

    private void OnRefreshDeepTweaksClick(object sender, RoutedEventArgs args) => _ = RefreshDeepTweaksAsync();

    private void OnDeepTweakCategoryClick(object sender, RoutedEventArgs args)
    {
        if (sender is not System.Windows.Controls.Primitives.ToggleButton clicked || clicked.Tag is not string tag) return;
        foreach (var child in DeepTweakCategoryPanel.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>())
            child.IsChecked = ReferenceEquals(child, clicked);
        _deepTweakCategoryFilter = tag;
        ApplyDeepTweakFilter();
    }

    private async void OnToggleSingleDeepTweakClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        if (sender is not Button { Tag: string id }) return;
        var existing = _allDeepTweakStates.FirstOrDefault(s => string.Equals(s.Definition.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing is null) return;

        var res = existing.IsApplied
            ? await Task.Run(() => _deepTweaks.RevertTweak(id))
            : await Task.Run(() => _deepTweaks.ApplyTweak(id));

        await RefreshDeepTweaksAsync();
        ShowToast(res.Summary);
    }

    private async void OnApplySafeTweakPresetClick(object sender, RoutedEventArgs args)
    {
        BtnTweakSafePreset.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _deepTweaks.ApplyPreset("safe"));
            await RefreshDeepTweaksAsync();
            ShowToast(res.Summary);
        }
        finally
        {
            BtnTweakSafePreset.IsEnabled = true;
        }
    }

    private async void OnApplyGamingTweakPresetClick(object sender, RoutedEventArgs args)
    {
        BtnTweakGamingPreset.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _deepTweaks.ApplyPreset("gaming"));
            await RefreshDeepTweaksAsync();
            ShowToast(res.Summary);
        }
        finally
        {
            BtnTweakGamingPreset.IsEnabled = true;
        }
    }

    private async void OnRestoreAllDeepTweaksClick(object sender, RoutedEventArgs args)
    {
        BtnTweakRestoreAll.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _deepTweaks.RestoreAllBackups());
            await RefreshDeepTweaksAsync();
            ShowToast(res.Summary);
        }
        finally
        {
            BtnTweakRestoreAll.IsEnabled = _deepTweaks.HasBackup();
        }
    }
}
