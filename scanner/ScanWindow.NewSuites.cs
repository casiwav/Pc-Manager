using System.IO;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner;

public partial class ScanWindow
{
    private readonly DefenderAndQuarantineService _defender = new();
    private readonly PersistenceAndHijackCleaner _persistence = new();
    private readonly DiskAndDuplicateAnalyzer _diskAnalyzer = new();
    private readonly DeepSystemCleanerAndRepair _deepRepair = new();
    private readonly BloatwareAndTasksManager _bloatManager = new();
    private readonly GameModeAndPowerService _gameMode = new();
    private readonly NetworkAndDnsTool _netDns = new();
    private readonly BsodAndHardwareDiagnostics _bsodHw = new();

    private bool _securityLoaded;

    private bool _storageLoaded;
    private bool _netGameLoaded;

    private CancellationTokenSource? _storageCts;
    private CancellationTokenSource? _repairCts;
    private readonly SingleRunGuard _jobs = new();
    private IReadOnlyList<DuplicateGroup> _lastDuplicateGroups = [];

    private static string FormatSize(long bytes) => ShellHelpers.FormatBytes(bytes);

    /// <summary>
    /// Runs a job unless the same one is already running. The guard is inside the job method, so the command
    /// palette and buttons share it. The given controls are disabled while the job runs.
    /// </summary>
    private async Task RunExclusiveAsync(string job, Func<Task> work, params Control[] locked)
    {
        using var lease = _jobs.TryEnter(job);
        if (lease is null)
        {
            ShowToast(UiText.Pick("Bu işlem zaten çalışıyor.", "This is already running."));
            return;
        }

        var previous = locked.Select(c => c.IsEnabled).ToArray();
        foreach (var control in locked)
            control.IsEnabled = false;
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Entry.WriteCrashLog($"{job}.Exception", ex);
            ShowToast(UiText.Pick($"İşlem tamamlanamadı: {ex.Message}", $"The task failed: {ex.Message}"));
        }
        finally
        {
            for (var i = 0; i < locked.Length; i++)
                locked[i].IsEnabled = previous[i];
        }
    }

    // UiLocalizer does not know these newer texts, so they are set here; runs on every language change.
    private void ApplyToolSafetyLabels()
    {
        BtnStorageSelectExtras.Content = UiText.Pick("Fazla kopyaları seç", "Select extra copies");
        BtnStorageClearSelection.Content = UiText.Pick("Seçimi temizle", "Clear selection");
        BtnRepairCancel.Content = UiText.Pick("İptal", "Cancel");
    }

    // =========================================================================
    // TAB 15: SECURITY & VIRUS CENTER
    // =========================================================================


    private Task RunDefenderJobAsync(Func<Task> work) =>
        RunExclusiveAsync("defender", work, BtnDefenderUpdate, BtnDefenderQuick, BtnDefenderFull, BtnDefenderCustom);

    private async void OnDefenderUpdateClick(object sender, RoutedEventArgs args) => await RunDefenderJobAsync(async () =>
    {
        DefenderStatusText.Say("Windows Defender imzaları güncelleniyor...", "Updating Windows Defender signatures...");
        var res = await Task.Run(() => _defender.RunSignatureUpdateAsync());
        DefenderStatusText.Text = $"{res.Message} (Exit: {res.ExitCode})";
        ShowToast(res.Success
            ? UiText.Pick("Defender imzaları güncellendi.", "Defender signatures updated.")
            : UiText.Pick("Defender imza güncellemesi başarısız.", "Defender signature update failed."));
    });

    private async void OnDefenderQuickScanClick(object sender, RoutedEventArgs args)
        => await RunDefenderScanUiAsync(DefenderScanKind.Quick, null);

    private async void OnDefenderFullScanClick(object sender, RoutedEventArgs args)
        => await RunDefenderScanUiAsync(DefenderScanKind.Full, null);

    private async void OnDefenderCustomScanClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var dlg = new OpenFolderDialog { Title = UiText.Pick("Defender ile Taranacak Klasörü Seçin", "Select Folder for Defender Scan") };
        if (dlg.ShowDialog(this) != true) return;
        await RunDefenderScanUiAsync(DefenderScanKind.Custom, dlg.FolderName);
    }

    private Task RunDefenderScanUiAsync(DefenderScanKind kind, string? folder) => RunDefenderJobAsync(async () =>
    {
        DefenderStatusText.Say($"Windows Defender {kind} taraması çalışıyor...", $"Running Windows Defender {kind} scan...");
        var res = await Task.Run(() => _defender.RunScanAsync(kind, folder));
        DefenderStatusText.Text = $"{res.Message} (Exit: {res.ExitCode})";
        ShowToast(res.Message);
    });

    private void OnDefenderRefreshExclusionsClick(object sender, RoutedEventArgs args) => RefreshDefenderExclusionsList();

    private void RefreshDefenderExclusionsList()
    {
        BeginRead("exclusions");
        ShowDefenderExclusions(_defender.ReadDefenderExclusions());
    }

    private void ShowDefenderExclusions(IReadOnlyList<DefenderExclusionEntry> exclusions)
    {
        DefenderExclusionsGrid.ItemsSource = exclusions;
        var unread = string.Join(", ", _defender.UnreadExclusionCategories);
        DefenderStatusText.Say(
            $"{exclusions.Count} Defender dışlama kaydı listelendi ({exclusions.Count(e => e.IsSuspicious)} şüpheli)." +
            (unread.Length == 0 ? "" : $" Okunamayan listeler: {unread}."),
            $"Loaded {exclusions.Count} Defender exclusions ({exclusions.Count(e => e.IsSuspicious)} suspicious)." +
            (unread.Length == 0 ? "" : $" Lists that could not be read: {unread}."));
    }

    private void OnDefenderRemoveExclusionClick(object sender, RoutedEventArgs args)
    {
        var selected = DefenderExclusionsGrid.SelectedItems.OfType<DefenderExclusionEntry>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Önce kaldırılacak bir dışlama seçin.", "Select at least one exclusion to remove."));
            return;
        }
        if (!ConfirmChange(
                ToolConfirmations.RemoveExclusions(selected.Select(e => $"{e.Category}: {e.Value}").ToList()),
                UiText.Pick("Dışlama Kaldırma Onayı", "Confirm Exclusion Removal")))
            return;
        var res = _defender.RemoveDefenderExclusions(selected);
        RefreshDefenderExclusionsList();
        DefenderStatusText.Text = res.Message;
        ShowToast(res.Message);
    }

    private async void OnPersistenceAuditClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        await LoadPersistenceRowsAsync();
    }

    /// <summary>Lists what is there now; an action sets its own message afterwards.</summary>
    private async Task LoadPersistenceRowsAsync()
    {
        PersistenceStatusText.Say("Kalıcılık ve ele geçirme noktaları taranıyor...", "Auditing persistence & hijack entries...");
        try
        {
            var report = await Task.Run(() => _persistence.ScanAll());
            var rows = new List<PersistenceFindingRowVm>();
            foreach (var x in report.IfeoHijacks)
                rows.Add(new PersistenceFindingRowVm("IFEO", x.ExecutableName, $"{x.RegistryHive}\\{x.SubKeyPath} -> {x.ValueName}={x.ValueData}", x.HijackType, Ifeo: x));
            foreach (var x in report.WmiSubscriptions.Where(w => w.IsSuspicious))
                rows.Add(new PersistenceFindingRowVm("WMI", x.Name, $"{x.ClassName}: {x.Detail}", x.Reason, Wmi: x));
            foreach (var x in report.WinlogonHijacks)
                rows.Add(new PersistenceFindingRowVm("Winlogon", x.ValueName, x.CurrentValue, x.Reason));
            foreach (var x in report.AppInitDlls)
                rows.Add(new PersistenceFindingRowVm("AppInit", x.SubKeyPath, x.DllList, x.Reason));
            foreach (var x in report.BrowserShortcutHijacks)
                rows.Add(new PersistenceFindingRowVm("Shortcut", x.BrowserName, $"{x.ShortcutPath} ({x.Arguments})", string.Join(", ", x.DetectedFlags), Shortcut: x));
            foreach (var x in report.BrowserPolicyHijacks)
                rows.Add(new PersistenceFindingRowVm("BrowserPolicy", x.BrowserName, $"{x.Hive}\\{x.SubKeyPath}\\{x.ValueName}={x.ValueData}", x.Reason, Policy: x));

            PersistenceGrid.ItemsSource = rows;
            PersistenceStatusText.Say(
                $"Denetim tamamlandı: {report.TotalFindings} bulgu ({rows.Count} toplam satır).",
                $"Audit complete: {report.TotalFindings} findings ({rows.Count} total rows).");
            if (report.Unchecked is { Count: > 0 } missed)
            {
                var places = string.Join("; ", missed);
                PersistenceStatusText.Say(
                    $"Denetim eksik: {report.TotalFindings} bulgu. Kontrol edilemeyen yerler: {places}",
                    $"The audit is incomplete: {report.TotalFindings} findings. Could not check: {places}");
            }
        }
        catch (Exception ex)
        {
            var msg = UiText.Pick($"Kalıcılık denetimi hatası: {ex.Message}", $"Persistence audit error: {ex.Message}");
            PersistenceStatusText.Text = msg;
            ShowToast(msg);
        }
    }

    private async void OnPersistenceRestoreDefaultsClick(object sender, RoutedEventArgs args)
    {
        var winlogon = _persistence.DetectWinlogonHijacks();
        var appInit = _persistence.DetectAppInitDlls();
        if (winlogon.Count == 0 && appInit.Count == 0)
        {
            var none = UiText.Pick("Değiştirilecek bir şey yok.", "There is nothing to change.");
            PersistenceStatusText.Text = none;
            ShowToast(none);
            return;
        }
        if (!ConfirmChange(
                PersistenceAndHijackCleaner.BuildRestoreConfirmation(winlogon, appInit),
                UiText.Pick("Winlogon ve AppInit Onayı", "Confirm Winlogon & AppInit Restore")))
            return;
        await ShowPersistenceResultAsync(_persistence.RestoreWinlogonAndAppInitDefaults(winlogon, appInit));
    }

    // A policy is often set on purpose (a work PC), so only the chosen rows are removed, after their own question.
    private async void OnPersistenceRemovePoliciesClick(object sender, RoutedEventArgs args)
    {
        var selected = PersistenceGrid.SelectedItems.OfType<PersistenceFindingRowVm>()
            .Where(r => r.Policy is not null).Select(r => r.Policy!).ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Kaldırmak için BrowserPolicy satırı seçin.", "Select BrowserPolicy row(s) to remove."));
            return;
        }
        if (!ConfirmChange(
                PersistenceAndHijackCleaner.BuildBrowserPolicyConfirmation(selected),
                UiText.Pick("Tarayıcı İlkesi Onayı", "Confirm Browser Policy Removal")))
            return;
        await ShowPersistenceResultAsync(_persistence.RemoveBrowserPolicies(selected));
    }

    private async void OnPersistenceRepairShortcutsClick(object sender, RoutedEventArgs args)
    {
        var selected = PersistenceGrid.SelectedItems.OfType<PersistenceFindingRowVm>()
            .Where(r => r.Shortcut is not null).Select(r => r.Shortcut!).ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Onarmak için Shortcut satırı seçin.", "Select Shortcut row(s) to repair."));
            return;
        }
        var changes = string.Join("\n", selected.Select(s =>
            $"• {s.ShortcutPath}\n    {s.Arguments} → {PersistenceAndHijackCleaner.CleanShortcutArguments(s.Arguments)}"));
        if (!ConfirmChange(
                UiText.Pick("Bu kısayollardaki zararlı ayarlar ve adresler çıkarılacak:", "The hijacking switches and addresses will be taken out of these shortcuts:") + "\n\n" + changes,
                UiText.Pick("Kısayol Onarım Onayı", "Confirm Shortcut Repair")))
            return;
        await ShowPersistenceResultAsync(_persistence.RepairShortcuts(selected));
    }

    private async Task ShowPersistenceResultAsync(PersistenceRestoreResult result)
    {
        ShowToast(result.Message);
        await LoadPersistenceRowsAsync();
        PersistenceStatusText.Text = result.Message;
    }

    private bool ConfirmChange(string message, string caption) =>
        MessageBox.Show(this, message, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void OnPersistenceCleanIfeoClick(object sender, RoutedEventArgs args)
    {
        var selected = PersistenceGrid.SelectedItems.OfType<PersistenceFindingRowVm>()
            .Where(r => r.Ifeo is not null).Select(r => r.Ifeo!).ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Temizlemek için IFEO satırı seçin.", "Select IFEO row(s) to clean."));
            return;
        }
        if (!ConfirmChange(
                ToolConfirmations.CleanIfeo(selected.Select(x => $"{x.RegistryHive}\\{x.SubKeyPath} ({x.ValueName})").ToList()),
                UiText.Pick("IFEO Temizleme Onayı", "Confirm IFEO Cleanup")))
            return;
        await ShowPersistenceResultAsync(_persistence.CleanIfeoHijacks(selected));
    }

    private async void OnPersistenceCleanWmiClick(object sender, RoutedEventArgs args)
    {
        var selected = PersistenceGrid.SelectedItems.OfType<PersistenceFindingRowVm>()
            .Where(r => r.Wmi is not null).Select(r => r.Wmi!).ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Temizlemek için WMI satırı seçin.", "Select WMI row(s) to clean."));
            return;
        }
        if (!ConfirmChange(
                ToolConfirmations.CleanWmi(selected.Select(x => $"{x.ClassName}: {x.Name}").ToList()),
                UiText.Pick("WMI Temizleme Onayı", "Confirm WMI Cleanup")))
            return;
        await ShowPersistenceResultAsync(_persistence.CleanWmiSubscriptions(selected));
    }

    private async void OnIocScanFileClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var dlg = new OpenFileDialog { Title = UiText.Pick("IOC Taraması İçin Dosya Seçin", "Select File for Offline IOC Scan"), CheckFileExists = true };
        if (dlg.ShowDialog(this) != true) return;
        await RunIocScanAsync([dlg.FileName]);
    }

    private async void OnIocScanFolderClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var dlg = new OpenFolderDialog { Title = UiText.Pick("IOC Taraması İçin Klasör Seçin", "Select Folder for Offline IOC Scan") };
        if (dlg.ShowDialog(this) != true) return;
        IocStatusText.Say("Klasördeki dosyalar taranıyor...", "Scanning files in folder...");
        var (files, capReached) = await Task.Run(() => OfflineIocScanner.CollectFolderTargets(dlg.FolderName));
        await RunIocScanAsync(files, capReached);
    }

    private async Task RunIocScanAsync(IReadOnlyList<string> paths, bool capReached = false)
    {
        IocStatusText.Say($"{paths.Count} dosya çevrimdışı IOC kurallarıyla taranıyor...", $"Scanning {paths.Count} file(s) with offline IOC rules...");
        var rows = await Task.Run(() =>
        {
            var list = new List<IocScanRowVm>();
            foreach (var p in paths)
            {
                try
                {
                    var res = OfflineIocScanner.ScanFile(p);
                    if (res.HasDetections)
                    {
                        foreach (var m in res.Matches)
                        {
                            list.Add(new IocScanRowVm(
                                res.TargetPath,
                                Path.GetFileName(res.TargetPath),
                                m.RuleName,
                                CellText.Of(m.Severity),
                                string.Join(", ", m.MatchedIndicators),
                                res.TrustStatus ?? "—"));
                        }
                    }
                }
                catch { /* skip inaccessible files */ }
            }
            return list;
        });
        IocResultsGrid.ItemsSource = rows;
        IocStatusText.Say(
            $"IOC taraması tamamlandı: {paths.Count} dosya incelendi, {rows.Count} eşleşme bulundu.",
            $"IOC scan finished: {paths.Count} file(s) scanned, {rows.Count} match(es) found.");
        if (capReached)
        {
            IocStatusText.Text += UiText.Pick(
                $" Sınıra ulaşıldı: yalnızca ilk {paths.Count} dosya tarandı. Kalanlar için alt klasörleri ayrı ayrı tarayın.",
                $" Limit reached: only the first {paths.Count} files were scanned. Scan subfolders separately to cover the rest.");
            ShowToast(IocStatusText.Text);
        }
    }

    private void OnIocQuarantineSelectedClick(object sender, RoutedEventArgs args)
    {
        var selected = IocResultsGrid.SelectedItems.OfType<IocScanRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Karantinaya alınacak bir IOC satırı seçin.", "Select an IOC row to quarantine."));
            return;
        }
        // One file has a row per rule that matched; it is one file to quarantine.
        var files = selected.GroupBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        var results = files.Select(file => (file.Key, Result: _defender.QuarantineFile(file.Key, "IOC: " + string.Join(", ", file.Select(r => r.RuleName).Distinct())))).ToList();
        var gone = results.Where(r => r.Result.Success).Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (IocResultsGrid.ItemsSource is IEnumerable<IocScanRowVm> rows)
            IocResultsGrid.ItemsSource = rows.Where(r => !gone.Contains(r.FilePath)).ToList();

        IocStatusText.Text = results.Count == 1
            ? results[0].Result.Message
            : UiText.Pick($"{gone.Count}/{results.Count} dosya karantinaya alındı.", $"Quarantined {gone.Count}/{results.Count} file(s).") +
              string.Concat(results.Where(r => !r.Result.Success).Select(r => $"\n{r.Key}: {r.Result.Message}"));
        ShowToast(IocStatusText.Text);
        RefreshQuarantineVaultList();
    }

    private void OnVaultRefreshClick(object sender, RoutedEventArgs args) => RefreshQuarantineVaultList();

    private void RefreshQuarantineVaultList()
    {
        try
        {
            var items = _defender.ListQuarantined()
                .Select(q => new QuarantineRowVm(q.Id, q.FileName, q.OriginalPath, q.Reason, q.QuarantinedAtUtc.LocalDateTime.ToString("g"), q.Sha256))
                .ToList();
            if (!Shows(QuarantineVaultGrid, items)) QuarantineVaultGrid.ItemsSource = items;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            QuarantineVaultGrid.ItemsSource = null;
            IocStatusText.Text = ex.Message;
            ShowToast(ex.Message);
        }
    }

    private void OnVaultRestoreClick(object sender, RoutedEventArgs args)
    {
        var selected = QuarantineVaultGrid.SelectedItems.OfType<QuarantineRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Geri yüklenecek bir karantina kaydı seçin.", "Select a quarantine item to restore."));
            return;
        }
        var okCount = 0;
        string? lastMsg = null;
        foreach (var row in selected)
        {
            var res = _defender.RestoreFile(row.Id);
            lastMsg = res.Message;
            if (res.Success) okCount++;
        }
        IocStatusText.Text = selected.Count == 1
            ? (lastMsg ?? string.Empty)
            : UiText.Pick($"{okCount}/{selected.Count} dosya geri yüklendi.", $"Restored {okCount}/{selected.Count} file(s).");
        ShowToast(IocStatusText.Text);
        RefreshQuarantineVaultList();
    }

    private void OnVaultDeleteClick(object sender, RoutedEventArgs args)
    {
        var selected = QuarantineVaultGrid.SelectedItems.OfType<QuarantineRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Silinecek bir karantina kaydı seçin.", "Select a quarantine item to delete."));
            return;
        }
        if (!ConfirmChange(
                ToolConfirmations.DeleteQuarantined(selected.Select(r => $"{r.FileName} ({r.OriginalPath})").ToList()),
                UiText.Pick("Kalıcı Silme Onayı", "Confirm Permanent Delete")))
            return;

        var okCount = 0;
        string? lastMsg = null;
        foreach (var row in selected)
        {
            var res = _defender.DeleteQuarantined(row.Id);
            lastMsg = res.Message;
            if (res.Success) okCount++;
        }
        IocStatusText.Text = selected.Count == 1
            ? (lastMsg ?? string.Empty)
            : UiText.Pick($"{okCount}/{selected.Count} karantina kaydı silindi.", $"Deleted {okCount}/{selected.Count} quarantine item(s).");
        ShowToast(IocStatusText.Text);
        RefreshQuarantineVaultList();
    }

    // =========================================================================
    // TAB 16: ANTI-CHEAT & REMNANTS
    // =========================================================================


    private async void OnAcRunAuditClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        AcPostureSummaryText.Say("Anti-Cheat uyumluluk denetimi çalışıyor...", "Running Anti-Cheat readiness audit...");
        var report = await Task.Run(() => AntiCheatReadinessAuditor.RunFullAudit());
        var s = report.Snapshot;
        AcPostureSummaryText.Text = AntiCheatText.Describe(s);

        AcChecklistsGrid.ItemsSource = AntiCheatRows(report);
    }

    internal static List<AntiCheatTargetRowVm> AntiCheatRows(AntiCheatReadinessReport report) =>
        report.Checklists.Select(c =>
        {
            var vis = c.IsReady
                ? ShellHelpers.GetCollectorStatusVisual("ok") with { Label = UiText.Pick("HAZIR", "READY") }
                : ShellHelpers.GetCollectorStatusVisual("warn") with { Label = UiText.Pick("EKSİK", "NOT READY") };
            return new AntiCheatTargetRowVm(AntiCheatText.Game(c.TargetName), vis.Label, AntiCheatText.Missing(c), vis.Bg, vis.Border, vis.Fg, AntiCheatText.Optional(c));
        }).ToList();

    private void OnAcSafeRestoreBcdClick(object sender, RoutedEventArgs args)
    {
        if (!ConfirmChange(
                UiText.Pick("Windows'un açılış ayarlarında test imzası, hata ayıklama ve imzasız sürücü izni kapatılacak. Eski değerler yedeklenir; değişiklik yeniden başlatınca geçerli olur. Kendi yazdığın bir sürücüyü test ediyorsan onaylama.",
                    "Test signing, debugging and unsigned drivers will be turned off in the Windows boot settings. The old values are backed up and the change takes effect after a restart. Do not go on if you are testing a driver of your own."),
                UiText.Pick("Açılış ayarları", "Boot settings")))
            return;
        var res = AntiCheatReadinessAuditor.RestoreSafeBootConfig();
        AcPostureSummaryText.Text = res.Message;
        ShowToast(res.Message);
    }

    private void OnAcRestoreBcdBackupClick(object sender, RoutedEventArgs args)
    {
        var res = AntiCheatReadinessAuditor.RestoreBcdEditFromBackup();
        AcPostureSummaryText.Text = res.Message;
        ShowToast(res.Message);
    }

    private async void OnAcScanServicesClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        await LoadKernelServiceRowsAsync();
    }

    private async Task LoadKernelServiceRowsAsync()
    {
        AcServicesStatusText.Say("Çekirdek sürücü servisleri ve Olay 7045 taranıyor...", "Scanning kernel driver services & Event 7045...");
        var entries = await Task.Run(() => CheatRemnantCleaner.ScanKernelDriverServices(includeEvent7045: true));
        var rows = entries.Select(e =>
        {
            var flags = new List<string>();
            if (e.IsKnownByovd) flags.Add("BYOVD");
            if (e.IsOrphaned) flags.Add("ORPHANED");
            if (e.IsTempOrAppDataStaged) flags.Add("TEMP/APPDATA");
            if (e.Event7045Matched) flags.Add("7045");
            return new KernelServiceRowVm(e.ServiceName, e.NormalizedPath, e.SignatureStatus, string.Join(", ", flags), e.FindingReason, e);
        }).ToList();
        AcServicesGrid.ItemsSource = rows;
        AcServicesStatusText.Say($"{rows.Count} çekirdek servisi bulgusu listelendi.", $"Found {rows.Count} kernel service findings.");
    }

    private async void OnAcRemoveServiceClick(object sender, RoutedEventArgs args)
    {
        var selected = AcServicesGrid.SelectedItems.OfType<KernelServiceRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Kaldırılacak bir servis seçin.", "Select a service to remove."));
            return;
        }
        if (!ConfirmChange(
                CheatRemnantCleaner.BuildServiceRemovalConfirmation(selected.Select(r => (r.ServiceName, r.NormalizedPath))),
                UiText.Pick("Servis Kaldırma Onayı", "Confirm Service Removal")))
            return;

        var okCount = 0;
        var messages = new List<string>();
        string? backupDir = null;
        foreach (var row in selected)
        {
            var res = CheatRemnantCleaner.RemoveOrphanedService(row.ServiceName, row.FindingReason);
            messages.Add(res.Message);
            if (res.Success) okCount++;
            if (res.BackupPath is not null) backupDir = Path.GetDirectoryName(res.BackupPath);
        }
        var backupNote = backupDir is null
            ? string.Empty
            : UiText.Pick($" Yedekler: {backupDir}", $" Backups: {backupDir}");
        var summary = selected.Count == 1
            ? messages[0]
            : UiText.Pick($"{okCount}/{selected.Count} servis kaldırıldı.", $"Removed {okCount}/{selected.Count} service(s).") + backupNote + "\n" + string.Join("\n", messages);
        ShowToast(summary);
        await LoadKernelServiceRowsAsync();
        AcServicesStatusText.Text = summary;
    }

    private async void OnAcScanGameFoldersClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        AcRemnantsStatusText.Say("Oyun klasörleri proxy DLL ve yükleyici kalıntıları için taranıyor...", "Scanning game folders for proxy DLLs & loader remnants...");
        var findings = await Task.Run(() => CheatRemnantCleaner.ScanGameFoldersForRemnants());
        BindGameRemnants(findings);
    }

    private async void OnAcScanCustomGameFolderClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var dlg = new OpenFolderDialog { Title = UiText.Pick("Taranacak Oyun Klasörünü Seçin", "Select Game Folder to Scan") };
        if (dlg.ShowDialog(this) != true) return;
        AcRemnantsStatusText.Say("Özel oyun klasörü taranıyor...", "Scanning custom game folder...");
        var findings = await Task.Run(() => CheatRemnantCleaner.ScanGameFoldersForRemnants([("Custom", dlg.FolderName)]));
        BindGameRemnants(findings);
    }

    private void BindGameRemnants(IReadOnlyList<GameRemnantFinding> findings)
    {
        AcRemnantsGrid.ItemsSource = findings.Select(f =>
            new GameRemnantRowVm(f.FileName, f.Platform, f.Kind, f.SignatureStatus, f.FilePath, f.Reason, f)).ToList();
        AcRemnantsStatusText.Say($"{findings.Count} oyun klasörü kalıntısı bulundu.", $"Found {findings.Count} game folder remnant(s).");
    }

    private void OnAcQuarantineRemnantClick(object sender, RoutedEventArgs args)
        => RemoveSelectedRemnant(RemnantRemovalMode.Quarantine);

    private void OnAcRecycleRemnantClick(object sender, RoutedEventArgs args)
        => RemoveSelectedRemnant(RemnantRemovalMode.RecycleBin);

    private void RemoveSelectedRemnant(RemnantRemovalMode mode)
    {
        var selected = AcRemnantsGrid.SelectedItems.OfType<GameRemnantRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Önce bir oyun kalıntısı seçin.", "Select a game remnant first."));
            return;
        }
        var results = selected.Select(row => (row.FilePath, Result: CheatRemnantCleaner.RemoveGameRemnant(row.FilePath, mode, row.Reason))).ToList();
        var okCount = results.Count(r => r.Result.Success);
        if (AcRemnantsGrid.ItemsSource is IEnumerable<GameRemnantRowVm> rows)
            AcRemnantsGrid.ItemsSource = rows.Where(r => File.Exists(r.FilePath)).ToList();
        AcRemnantsStatusText.Text = results.Count == 1
            ? results[0].Result.Message
            : UiText.Pick($"{okCount}/{results.Count} kalıntı işlendi.", $"Processed {okCount}/{results.Count} remnant(s).") +
              string.Concat(results.Where(r => !r.Result.Success).Select(r => $"\n{r.FilePath}: {r.Result.Message}"));
        ShowToast(AcRemnantsStatusText.Text);
        RefreshRollbackLogList();
    }

    private void OnAcRefreshRollbackClick(object sender, RoutedEventArgs args) => RefreshRollbackLogList();

    private void RefreshRollbackLogList()
    {
        var entries = CheatRemnantCleaner.LoadRollbackLog()
            .Select(r => new RemnantRollbackRowVm(r.RollbackId, CellText.Of(r.Mode), r.OriginalPath, r.RemovedAt.LocalDateTime.ToString("g"), r.Restored ? UiText.Pick("Evet", "Yes") : UiText.Pick("Hayır", "No")))
            .ToList();
        if (!Shows(AcRollbackGrid, entries)) AcRollbackGrid.ItemsSource = entries;
    }

    private void OnAcRestoreRollbackClick(object sender, RoutedEventArgs args)
    {
        if (AcRollbackGrid.SelectedItem is not RemnantRollbackRowVm row)
        {
            ShowToast(UiText.Pick("Geri alınacak bir kayıt seçin.", "Select a rollback entry to restore."));
            return;
        }
        var res = CheatRemnantCleaner.RestoreQuarantinedRemnant(row.RollbackId);
        AcRemnantsStatusText.Text = res.Message;
        ShowToast(res.Message);
        RefreshRollbackLogList();
    }

    // =========================================================================
    // TAB 17: STORAGE & REPAIR
    // =========================================================================

    private void OnStorageRepairOpened()
    {
        if (_storageLoaded) return;
        _storageLoaded = true;
        ShowFileKinds(LargeFileCategory.All);
        StorageRootPathBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ApplyToolSafetyLabels();
    }

    private void ShowFileKinds(LargeFileCategory selected)
    {
        StorageCategoryCombo.SelectedItem = null; // an equal item would keep showing its old text
        StorageCategoryCombo.ItemsSource = FileKindChoice.All;
        StorageCategoryCombo.SelectedItem = new FileKindChoice(selected);
    }

    private void OnStorageBrowseClick(object sender, RoutedEventArgs args)
    {
        var dlg = new OpenFolderDialog { Title = UiText.Pick("Analiz Edilecek Klasörü Seçin", "Select Folder to Analyze") };
        if (dlg.ShowDialog(this) == true)
            StorageRootPathBox.Text = dlg.FolderName;
    }

    private async void OnStorageAnalyzeClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var root = StorageRootPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            ShowToast(UiText.Pick("Geçerli bir klasör yolu girin.", "Enter a valid folder path."));
            return;
        }
        var cts = StartStorageRun();
        var cat = (StorageCategoryCombo.SelectedItem as FileKindChoice)?.Kind ?? LargeFileCategory.All;
        var progress = new Progress<DiskAnalysisProgress>(p =>
        {
            if (IsCurrentStorageRun(cts))
                StorageAnalysisStatusText.Say($"Taranıyor: {p.ScannedFiles} dosya ({FormatSize(p.ScannedBytes)})...", $"Scanning: {p.ScannedFiles} files ({FormatSize(p.ScannedBytes)})...");
        });

        DiskAnalysisResult? res = null;
        try
        {
            res = await _diskAnalyzer.AnalyzeAsync(root, categoryFilter: cat, progress: progress, cancellationToken: cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Reported below as cancelled.
        }
        if (!ReferenceEquals(cts, _storageCts)) return; // A newer run owns the screen.
        if (res is null || res.Cancelled)
        {
            StorageAnalysisStatusText.Say("Analiz iptal edildi.", "Analysis cancelled.");
            return;
        }

        ShowDiskAnalysis(res);
        var summary = UiText.Pick(
            $"Tamamlandı: {res.TotalScannedFiles} dosya ({FormatSize(res.TotalScannedBytes)}) tarandı. En büyük {res.LargestFolders.Count} klasör ve 100 MB üstü {res.LargeFiles.Count} dosya gösteriliyor (en çok 25 klasör, 100 dosya).",
            $"Done: {res.TotalScannedFiles} files ({FormatSize(res.TotalScannedBytes)}) scanned. Showing the {res.LargestFolders.Count} largest folders and {res.LargeFiles.Count} files over 100 MB (at most 25 folders, 100 files).");
        if (res.SkippedAccessErrors > 0)
            summary += " " + UiText.Pick($"{res.SkippedAccessErrors} klasör ya da dosya okunamadı, toplamlara girmedi.", $"{res.SkippedAccessErrors} folders or files could not be read and are not counted.");
        StorageAnalysisStatusText.Text = summary;
    }

    private DiskAnalysisResult? _lastDiskAnalysis;

    private void ShowDiskAnalysis(DiskAnalysisResult res)
    {
        _lastDiskAnalysis = res;
        StorageFoldersGrid.ItemsSource = res.LargestFolders.Select(f => new DiskFolderRowVm(f.Name, FormatSize(f.SizeBytes), f.FileCount, f.Path)).ToList();
        StorageLargeFilesGrid.ItemsSource = res.LargeFiles.Select(f => new DiskLargeFileRowVm(f.Name, ShellHelpers.LocalizeFileCategory(f.Category), FormatSize(f.SizeBytes), f.LastModifiedUtc.ToLocalTime().ToString("g"), f.Path)).ToList();
    }

    private void OnStorageOpenLocationClick(object sender, RoutedEventArgs args)
    {
        if (StorageLargeFilesGrid.SelectedItem is not DiskLargeFileRowVm row)
            ShowToast(UiText.Pick("Önce listeden bir dosya seçin.", "Select a file in the list first."));
        else if (!ShellHelpers.OpenInExplorer(row.Path))
            ShowToast(UiText.Pick("Konum açılamadı; dosya taşınmış olabilir.", "The location could not be opened; the file may have moved."));
    }

    private async void OnStorageTrashLargeClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("large-trash", async () =>
        {
            if (_lastDiskAnalysis is not { } analysis) return;
            var chosen = StorageLargeFilesGrid.SelectedItems.OfType<DiskLargeFileRowVm>().Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = analysis.LargeFiles.Where(f => chosen.Contains(f.Path)).ToList();
            if (files.Count == 0)
            {
                ShowToast(UiText.Pick("Önce listeden dosya seçin.", "Select files in the list first."));
                return;
            }
            var names = string.Join("\n", files.Take(10).Select(f => $"{f.Path} ({FormatSize(f.SizeBytes)})"));
            if (files.Count > 10)
                names += "\n" + UiText.Pick($"... ve {files.Count - 10} dosya daha", $"... and {files.Count - 10} more");
            if (!ConfirmChange(
                    UiText.Pick($"Şu dosyalar Geri Dönüşüm Kutusu'na taşınsın mı?\n\n{names}", $"Move these files to the Recycle Bin?\n\n{names}"),
                    UiText.Pick("Büyük Dosyaları Taşı", "Move Large Files")))
                return;

            var res = await Task.Run(() => _diskAnalyzer.MoveLargeFilesToRecycleBin(files));
            // A newer analysis may have replaced the list while the files were moving.
            if (ReferenceEquals(analysis, _lastDiskAnalysis))
                ShowDiskAnalysis(DiskAndDuplicateAnalyzer.Without(analysis, res.MovedPaths));

            var summary = UiText.Pick(
                $"{res.MovedPaths.Count} dosya Geri Dönüşüm Kutusu'na taşındı ({FormatSize(res.MovedBytes)}). Yer, kutu boşaltılınca açılır.",
                $"Moved {res.MovedPaths.Count} files to the Recycle Bin ({FormatSize(res.MovedBytes)}). The space is freed when you empty it.");
            if (res.Errors.Count > 0)
                summary += " " + UiText.Pick($"{res.Errors.Count} dosya taşınamadı: ", $"{res.Errors.Count} files were not moved: ") + res.Errors[0];
            StorageAnalysisStatusText.Text = summary;
            ShowToast(summary);
        }, BtnStorageTrashLarge, BtnStorageOpenLocation);

    private CancellationTokenSource StartStorageRun()
    {
        _storageCts?.Cancel();
        _storageCts = new CancellationTokenSource();
        return _storageCts;
    }

    private bool IsCurrentStorageRun(CancellationTokenSource cts) =>
        ReferenceEquals(cts, _storageCts) && !cts.IsCancellationRequested;

    private async void OnStorageFindDuplicatesClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var root = StorageRootPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            ShowToast(UiText.Pick("Geçerli bir klasör yolu girin.", "Enter a valid folder path."));
            return;
        }
        var cts = StartStorageRun();
        var progress = new Progress<DuplicateScanProgress>(p =>
        {
            if (!IsCurrentStorageRun(cts)) return;
            StorageAnalysisStatusText.Text = p.Stage switch
            {
                "Scanning" => UiText.Pick("Aşama 1/3 — Dosyalar boyuta göre taranıyor...", "Stage 1/3 — Indexing files by size..."),
                "PartialHash" => UiText.Pick($"Aşama 2/3 — Hızlı 32 KB ön karşılaştırma: {p.ProcessedFiles}/{p.CandidateFiles}", $"Stage 2/3 — Fast 32 KB pre-check: {p.ProcessedFiles}/{p.CandidateFiles}"),
                "FullHash" => UiText.Pick($"Aşama 3/3 — Tam SHA-256 doğrulama: {p.ProcessedFiles}/{p.CandidateFiles}", $"Stage 3/3 — Full SHA-256 verification: {p.ProcessedFiles}/{p.CandidateFiles}"),
                _ => $"{p.Stage}: {p.ProcessedFiles}/{p.CandidateFiles}"
            };
        });

        DuplicateScanResult? res = null;
        try
        {
            res = await _diskAnalyzer.FindDuplicatesAsync(root, minFileSizeBytes: 1024 * 1024, progress: progress, cancellationToken: cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Reported below as cancelled.
        }
        if (!ReferenceEquals(cts, _storageCts)) return; // A newer run owns the screen.
        if (res is null || res.Cancelled)
        {
            StorageAnalysisStatusText.Say("Çift dosya araması iptal edildi.", "Duplicate search cancelled.");
            return;
        }

        _lastDuplicateGroups = res.Groups;
        var rows = new List<DuplicateFileRowVm>();
        foreach (var g in res.Groups)
        {
            foreach (var f in g.Files)
            {
                rows.Add(new DuplicateFileRowVm
                {
                    IsKeep = f.IsRecommendedKeep,
                    SizeBytes = f.SizeBytes,
                    FileName = Path.GetFileName(f.Path),
                    Directory = f.Directory,
                    SizeText = FormatSize(f.SizeBytes),
                    Sha256Short = g.Sha256[..Math.Min(12, g.Sha256.Length)],
                    KeepBadge = f.IsRecommendedKeep ? UiText.Pick("KORU", "KEEP") : UiText.Pick("ÇİFT", "DUPE"),
                    FullPath = f.Path
                });
            }
        }
        StorageDuplicatesGrid.ItemsSource = rows;
        var found = UiText.Pick(
            $"{res.Groups.Count} çift grup bulundu, kazanılabilir alan: {FormatSize(res.TotalReclaimableBytes)}. 1 MB'tan küçük dosyalar ile Windows, program, oyun ve uygulama verisi klasörleri aranmaz.",
            $"Found {res.Groups.Count} duplicate groups, reclaimable: {FormatSize(res.TotalReclaimableBytes)}. Files under 1 MB and Windows, program, game and app data folders are not searched.");
        if (res.SkippedFiles > 0)
            found += " " + UiText.Pick($"{res.SkippedFiles} dosya ya da klasör okunamadı.", $"{res.SkippedFiles} files or folders could not be read.");
        StorageAnalysisStatusText.Text = found;
    }

    private void OnStorageCancelClick(object sender, RoutedEventArgs args) => _storageCts?.Cancel();

    private void OnStorageSelectExtrasClick(object sender, RoutedEventArgs args) => SetDuplicateSelection(extrasSelected: true);

    private void OnStorageClearSelectionClick(object sender, RoutedEventArgs args) => SetDuplicateSelection(extrasSelected: false);

    private void SetDuplicateSelection(bool extrasSelected)
    {
        if (StorageDuplicatesGrid.ItemsSource is not IEnumerable<DuplicateFileRowVm> rows) return;
        foreach (var row in rows)
            row.IsSelected = extrasSelected && !row.IsKeep;
    }

    private async void OnStorageTrashDuplicatesClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("dup-trash", async () =>
        {
            if (StorageDuplicatesGrid.ItemsSource is not IEnumerable<DuplicateFileRowVm> rows) return;
            var selected = rows.Where(r => r.IsSelected).ToList();
            if (selected.Count == 0)
            {
                ShowToast(UiText.Pick("Geri dönüşüme taşınacak çift dosya seçin.", "Select duplicate files to move to Recycle Bin."));
                return;
            }
            if (!ConfirmChange(
                    ToolConfirmations.MoveDuplicates(selected.Count, selected.Sum(r => r.SizeBytes)),
                    UiText.Pick("Çift Dosya Onayı", "Confirm Duplicate Removal")))
                return;

            var groups = _lastDuplicateGroups;
            var paths = selected.Select(r => r.FullPath).ToList();
            StorageAnalysisStatusText.Say("Geri Dönüşüm Kutusu'na taşınıyor...", "Moving to the Recycle Bin...");
            var res = await Task.Run(() => _diskAnalyzer.MoveSelectedDuplicatesToRecycleBin(groups, paths));

            // A newer search may have replaced the list while the files were moving.
            if (ReferenceEquals(groups, _lastDuplicateGroups))
            {
                _lastDuplicateGroups = DiskAndDuplicateAnalyzer.RemoveFromGroups(groups, res.MovedPaths);
                var left = _lastDuplicateGroups.SelectMany(g => g.Files).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                StorageDuplicatesGrid.ItemsSource = rows.Where(r => left.Contains(r.FullPath)).ToList();
            }

            var summary = UiText.Pick(
                $"{res.MovedCount} dosya geri dönüşüme taşındı ({FormatSize(res.FreedBytes)}). Hata: {res.FailedCount}.",
                $"Moved {res.MovedCount} duplicate(s) to Recycle Bin ({FormatSize(res.FreedBytes)}). Failed: {res.FailedCount}.");
            if (res.Errors.Count > 0)
                summary += " " + res.Errors[0];
            StorageAnalysisStatusText.Text = summary;
            ShowToast(summary);
        }, BtnStorageTrashDupes, BtnStorageSelectExtras, BtnStorageClearSelection);

    private async void OnRepairSfcClick(object sender, RoutedEventArgs args) => await RunRepairKindAsync(RepairCommandKind.SfcScanNow);
    private async void OnRepairDismRestoreClick(object sender, RoutedEventArgs args) => await RunRepairKindAsync(RepairCommandKind.DismRestoreHealth);
    private async void OnRepairDismAnalyzeClick(object sender, RoutedEventArgs args) => await RunRepairKindAsync(RepairCommandKind.DismAnalyzeComponentStore);
    private async void OnRepairIconCacheClick(object sender, RoutedEventArgs args)
    {
        if (!ConfirmChange(
                UiText.Pick(
                    "Simge, küçük resim ve yazı tipi önbelleği silinecek; Windows bunları yeniden oluşturur.\n\nBunun için Windows Gezgini kapatılıp yeniden açılacak: görev çubuğu birkaç saniye kaybolur ve açık klasör pencereleri kapanır. Süren dosya kopyalama varsa önce bitmesini bekleyin.\n\nDevam edilsin mi?",
                    "The icon, thumbnail and font caches will be deleted; Windows builds them again.\n\nWindows Explorer is closed and reopened for this: the taskbar disappears for a few seconds and open folder windows close. Wait for any file copy to finish first.\n\nContinue?"),
                UiText.Pick("Simge ve Yazı Tipi Önbelleği", "Icon and Font Cache")))
            return;
        await RunRepairKindAsync(RepairCommandKind.RebuildIconAndFontCache);
    }

    private Task RunRepairKindAsync(RepairCommandKind kind) => RunExclusiveAsync("repair", async () =>
    {
        using var cts = new CancellationTokenSource();
        _repairCts = cts;
        BtnRepairCancel.IsEnabled = true;
        try
        {
            RepairOutputBox.Clear();
            var name = DeepSystemCleanerAndRepair.CommandName(kind);
            RepairStatusText.Say($"{name} çalıştırılıyor...", $"Running {name}...");
            var progress = new Progress<RepairStreamLine>(line =>
            {
                RepairOutputBox.AppendText(line.Text + Environment.NewLine);
                RepairOutputBox.ScrollToEnd();
            });
            RepairExecutionResult? res = null;
            try
            {
                res = await _deepRepair.RunRepairAsync(kind, progress, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Reported below as cancelled.
            }
            var summary = res is null || cts.IsCancellationRequested
                ? UiText.Pick($"{name} iptal edildi.", $"{name} cancelled.")
                : res.Summary;
            RepairStatusText.Text = summary;
            ShowToast(summary);
        }
        finally
        {
            _repairCts = null;
            BtnRepairCancel.IsEnabled = false;
        }
    }, BtnRepairSfc, BtnRepairDism, BtnRepairDismAnalyze, BtnRepairIconCache, BtnRunFullHealthRepair);

    private void OnRepairCancelClick(object sender, RoutedEventArgs args) => _repairCts?.Cancel();

    private async void OnRefreshRestorePointsClick(object sender, RoutedEventArgs args)
    {
        await RefreshRestorePointsListAsync();
        if (!RestorePointsGrid.HasItems) RepairStatusText.Say("Kayıtlı geri yükleme noktası yok.", "There are no restore points.");
    }

    private async Task RefreshRestorePointsListAsync()
    {
        var turn = BeginRead("restore-points");
        var points = await Task.Run(() => DeepSystemCleanerAndRepair.ListRestorePoints());
        if (IsLatest("restore-points", turn) && !Shows(RestorePointsGrid, points)) RestorePointsGrid.ItemsSource = points;
    }

    private async void OnCreateRestorePointClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("restore-point", async () =>
        {
            var desc = string.IsNullOrWhiteSpace(RestorePointDescBox.Text) ? "Fosheptic Manual Restore Point" : RestorePointDescBox.Text.Trim();
            RepairStatusText.Say("Geri yükleme noktası oluşturuluyor...", "Creating a restore point...");
            var res = await Task.Run(() => DeepSystemCleanerAndRepair.CreateRestorePoint(desc));
            RepairStatusText.Text = res.Message;
            ShowToast(res.Message);
            await RefreshRestorePointsListAsync();
        }, BtnCreateRestorePoint);

    private IReadOnlyList<AppxPackageRowVm> _allAppxRows = [];

    private async void OnLoadAppxClick(object sender, RoutedEventArgs args) => await RunAppxJobAsync(LoadAppxCoreAsync);

    private async Task RunAppxJobAsync(Func<Task> work)
    {
        await RunExclusiveAsync("appx", work, BtnLoadAppx, BtnRemoveAppx);
        UpdateAppxRemoveButton();
    }

    private async Task LoadAppxCoreAsync()
    {
        BloatwareStatusText.Say("Yüklü UWP/Appx paketleri listeleniyor...", "Loading installed UWP/Appx packages...");
        var pkgs = await _bloatManager.GetInstalledAppxPackagesAsync();
        _allAppxRows = pkgs.Select(p => new AppxPackageRowVm(
            p.Name, p.Publisher, p.Version,
            p.IsProtectedSystem ? UiText.Pick("Korumalı", "Protected") : UiText.Pick("Kaldırılabilir", "Removable"),
            p.IsProtectedSystem, p.PackageFullName)).ToList();
        ApplyAppxFilter();
        BloatwareStatusText.Say($"{pkgs.Count} Appx paketi yüklendi.", $"Loaded {pkgs.Count} Appx package(s).");
    }

    private void OnShowProtectedAppxChanged(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded) return;
        ApplyAppxFilter();
    }

    private void ApplyAppxFilter()
    {
        var showProtected = ChkShowProtectedAppx.IsChecked == true;
        AppxGrid.ItemsSource = showProtected
            ? _allAppxRows
            : _allAppxRows.Where(p => !p.IsProtectedSystem).ToList();
    }

    private void OnAppxSelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateAppxRemoveButton();

    private void UpdateAppxRemoveButton()
    {
        var selected = AppxGrid.SelectedItems.OfType<AppxPackageRowVm>().ToList();
        BtnRemoveAppx.IsEnabled = selected.Count > 0 && selected.All(p => !p.IsProtectedSystem);
    }

    private void OnContextMenuSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        var selected = ContextMenuGrid.SelectedItems.OfType<ContextMenuRowVm>().ToList();
        BtnToggleContextMenu.IsEnabled = selected.Count > 0 && selected.All(c => !BloatwareAndTasksManager.IsProtectedContextMenuExtension(c.Raw, out _));
    }

    private async void OnRemoveAppxClick(object sender, RoutedEventArgs args) => await RunAppxJobAsync(async () =>
    {
        var selected = AppxGrid.SelectedItems.OfType<AppxPackageRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Kaldırılacak bir Appx paketi seçin.", "Select an Appx package to remove."));
            return;
        }
        if (!ConfirmChange(
                ToolConfirmations.RemoveAppx(selected.Select(r => r.Name).ToList()),
                UiText.Pick("Paket Kaldırma Onayı", "Confirm Package Removal")))
            return;

        var okCount = 0;
        var failures = new List<string>();
        string? lastMsg = null;
        foreach (var row in selected)
        {
            var res = await _bloatManager.RemoveAppxPackageAsync(row.PackageFullName, row.Name);
            lastMsg = res.Message;
            if (res.Success) okCount++;
            else failures.Add(res.Message);
        }
        var summary = selected.Count == 1
            ? (lastMsg ?? string.Empty)
            : WithFailures(UiText.Pick($"{okCount}/{selected.Count} Appx paketi kaldırıldı.", $"Removed {okCount}/{selected.Count} Appx package(s)."), failures);
        BloatwareStatusText.Text = summary;
        ShowToast(summary);
        if (okCount > 0)
        {
            await LoadAppxCoreAsync();
            BloatwareStatusText.Text = summary;
        }
    });

    private async void OnLoadScheduledTasksClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        BloatwareStatusText.Say("Zamanlanmış görevler yükleniyor...", "Loading scheduled tasks...");
        if (await FillScheduledTasksAsync() is { } count)
            BloatwareStatusText.Say($"{count} zamanlanmış görev yüklendi.", $"Loaded {count} scheduled task(s).");
    }

    /// <summary>Null, with the reason on screen, when the list could not be read.</summary>
    private async Task<int?> FillScheduledTasksAsync()
    {
        try
        {
            var tasks = await _bloatManager.ListScheduledTasksAsync();
            ScheduledTasksGrid.ItemsSource = tasks.Select(ToTaskRow).ToList();
            return tasks.Count;
        }
        catch (InvalidOperationException ex)
        {
            ScheduledTasksGrid.ItemsSource = null;
            BloatwareStatusText.Text = ex.Message;
            return null;
        }
    }

    private static ScheduledTaskRowVm ToTaskRow(ScheduledTaskEntry t) => new(
        t.TaskName, t.TaskPath, t.IsEnabled ? UiText.Pick("Etkin", "Enabled") : UiText.Pick("Devre Dışı", "Disabled"),
        t.Author ?? "—", t.ActionCommand ?? "—", t);

    private static string WithFailures(string summary, IReadOnlyList<string> failures) =>
        failures.Count == 0 ? summary : summary + "\n" + string.Join("\n", failures);

    private async void OnToggleScheduledTaskClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var selected = ScheduledTasksGrid.SelectedItems.OfType<ScheduledTaskRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Değiştirilecek bir görev seçin.", "Select a scheduled task to toggle."));
            return;
        }
        var okCount = 0;
        var failures = new List<string>();
        string? lastMsg = null;
        foreach (var row in selected)
        {
            var res = await _bloatManager.SetScheduledTaskEnabledAsync(row.Raw, !row.Raw.IsEnabled);
            lastMsg = res.Message;
            if (res.Success) okCount++;
            else failures.Add($"{row.TaskName}: {res.Message}");
        }
        var summary = selected.Count == 1
            ? (lastMsg ?? string.Empty)
            : WithFailures(UiText.Pick($"{okCount}/{selected.Count} görev güncellendi.", $"Toggled {okCount}/{selected.Count} scheduled task(s)."), failures);
        BloatwareStatusText.Text = summary;
        ShowToast(summary);
        // The list is read again so that it shows the real state; the result stays on screen.
        if (okCount > 0) await FillScheduledTasksAsync();
    }

    private async void OnLoadContextMenuClick(object sender, RoutedEventArgs args) => await LoadContextMenuAsync();

    private Task LoadContextMenuAsync() => RunExclusiveAsync("context-menu", async () =>
    {
        BloatwareStatusText.Say("Sağ tık eklentileri okunuyor...", "Reading context menu extensions...");
        var exts = await Task.Run(() => _bloatManager.ListContextMenuExtensions());
        ContextMenuGrid.ItemsSource = exts.Select(e => new ContextMenuRowVm(
            e.Name, e.RegistryRoot, e.Clsid,
            e.IsEnabled ? UiText.Pick("Etkin", "Enabled") : UiText.Pick("Devre Dışı", "Disabled"),
            e.DllPath ?? e.SubKeyPath, e)).ToList();
        BloatwareStatusText.Say($"{exts.Count} sağ tık eklentisi listelendi.", $"Loaded {exts.Count} context menu extension(s).");
    }, BtnLoadContextMenu);

    private async void OnToggleContextMenuClick(object sender, RoutedEventArgs args)
    {
        var selected = ContextMenuGrid.SelectedItems.OfType<ContextMenuRowVm>().ToList();
        if (selected.Count == 0)
        {
            ShowToast(UiText.Pick("Değiştirilecek bir sağ tık eklentisi seçin.", "Select a context menu extension to toggle."));
            return;
        }
        var okCount = 0;
        var failures = new List<string>();
        string? lastMsg = null;
        foreach (var row in selected)
        {
            var res = _bloatManager.SetContextMenuExtensionEnabled(row.Raw, !row.Raw.IsEnabled);
            lastMsg = res.Message;
            if (res.Success) okCount++;
            else failures.Add(res.Message);
        }
        var summary = selected.Count == 1
            ? (lastMsg ?? string.Empty)
            : WithFailures(UiText.Pick($"{okCount}/{selected.Count} sağ tık eklentisi güncellendi.", $"Toggled {okCount}/{selected.Count} context menu extension(s)."), failures);
        ShowToast(summary);
        if (okCount == 0)
        {
            BloatwareStatusText.Text = summary;
            return;
        }

        await LoadContextMenuAsync();
        var restart = ConfirmChange(
            UiText.Pick(
                "Değişiklik, Windows Gezgini yeniden başlayınca görünür. Şimdi yeniden başlatılsın mı? Açık klasör pencereleri kapanır.",
                "The change shows after Windows Explorer restarts. Restart it now? Open folder windows will close."),
            UiText.Pick("Gezgini Yeniden Başlat", "Restart Explorer"));
        if (!restart)
            summary += " " + UiText.Pick("Gezgin yeniden başlayana ya da oturum kapatılana kadar menü aynı kalır.", "The menu stays the same until Explorer restarts or you sign out.");
        else if (await Task.Run(BloatwareAndTasksManager.RestartExplorer))
            summary += " " + UiText.Pick("Gezgin yeniden başlatıldı.", "Explorer was restarted.");
        else
            summary += " " + UiText.Pick("Gezgin geri gelmedi: Ctrl+Shift+Esc ile Görev Yöneticisi'ni açıp 'explorer' görevini çalıştırın.", "Explorer did not come back: open Task Manager with Ctrl+Shift+Esc and run the task 'explorer'.");
        BloatwareStatusText.Text = summary;
    }

    // =========================================================================
    // TAB 18: NETWORK, GAME MODE & CRASH ANALYZER
    // =========================================================================

    private void OnNetGameDiagOpened()
    {
        if (_netGameLoaded) return;
        _netGameLoaded = true;
        var cfg = _gameMode.LoadConfig();
        ShowPowerPlans(cfg.TargetPowerPlan);
        ChkGameThrottleBg.IsChecked = cfg.ThrottleBackgroundApps;
        GameWatchExesBox.Text = string.Join(", ", cfg.WatchExecutables);
    }

    /// <summary>Adapters come and go (VPN, USB, Wi-Fi); the one the user chose stays chosen while it is there.</summary>
    private void ShowNetworkAdapters()
    {
        var names = _netDns.GetActiveAdapters().Select(a => a.InterfaceName).ToList();
        if (Shows(NetAdapterCombo, names)) return;
        var chosen = NetAdapterCombo.SelectedItem as string;
        NetAdapterCombo.ItemsSource = names;
        NetAdapterCombo.SelectedIndex = names.Count == 0 ? -1 : Math.Max(0, names.IndexOf(chosen ?? ""));
    }

    private void ShowPowerPlans(PowerPlanPreset selected)
    {
        GamePowerPlanCombo.SelectedItem = null; // an equal item would keep showing its old text
        GamePowerPlanCombo.ItemsSource = PowerPlanChoice.All;
        GamePowerPlanCombo.SelectedItem = new PowerPlanChoice(selected);
    }

    private void OnGameWatcherToggled(object sender, RoutedEventArgs args)
    {
        if (ChkGameWatcherEnabled.IsChecked == true)
        {
            // What is typed in the list is what gets watched, saved or not.
            if (_netGameLoaded) SaveGameConfigFromPage();
            _gameMode.StartWatcher();
            var watched = _gameMode.LoadConfig().WatchExecutables.Count;
            PowerBatteryStatusText.Text = watched > 0
                ? UiText.Pick($"Oto Oyun/Odak Modu izleyicisi {watched} programı izliyor.", $"Auto Game/Focus Mode watcher is watching {watched} programs.")
                : UiText.Pick("İzleyici açık ama izlenecek program yok: listeye oyunun exe adını yazıp kaydedin.", "The watcher is on but has nothing to watch: type the game's exe name in the list and save.");
        }
        else
        {
            var restore = _gameMode.StopWatcherAndRestore();
            PowerBatteryStatusText.Text = restore switch
            {
                null => UiText.Pick("Oto Oyun/Odak Modu izleyicisi durduruldu.", "Auto Game/Focus Mode watcher stopped."),
                { Success: true } => UiText.Pick("İzleyici durduruldu, önceki güç planı geri yüklendi.", "Watcher stopped and the previous power plan restored."),
                _ => restore.Message
            };
        }
    }

    private void OnSaveGameConfigClick(object sender, RoutedEventArgs args)
    {
        SaveGameConfigFromPage();
        ShowToast(UiText.Pick("Oyun Modu yapılandırması kaydedildi.", "Game Mode config saved."));
    }

    // Raised on the watcher's thread while it holds its lock, so only post to the UI.
    private void OnGameModeChanged(GameModeEvaluationResult result) =>
        Dispatcher.BeginInvoke(() =>
        {
            PowerBatteryStatusText.Text = result.StatusMessage;
            ShowToast(result.StatusMessage);
        });

    private void SaveGameConfigFromPage()
    {
        var exes = GameWatchExesBox.Text
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        var plan = (GamePowerPlanCombo.SelectedItem as PowerPlanChoice)?.Plan ?? PowerPlanPreset.HighPerformance;
        var existing = _gameMode.LoadConfig();
        _gameMode.SaveConfig(new GameModeConfig(exes, plan, ChkGameThrottleBg.IsChecked == true, existing.ProcessRules));
    }

    private void OnRestoreGameStateClick(object sender, RoutedEventArgs args)
    {
        var res = _gameMode.RestorePreviousPowerState();
        PowerBatteryStatusText.Text = res.Message;
        ShowToast(res.Message);
    }

    private void OnRefreshPowerBatteryClick(object sender, RoutedEventArgs args) => _ = RefreshPowerAndBatteryInfoAsync();

    private string? _powerInfoText;

    /// <param name="onlyIfShown">Leaves the line alone while it says something else, like what the game watcher did.</param>
    private async Task RefreshPowerAndBatteryInfoAsync(bool onlyIfShown = false)
    {
        var turn = BeginRead("power-info");
        var (bat, hib) = await Task.Run(() => (_gameMode.GetBatteryHealth(), _gameMode.GetHibernationInfo()));
        if (!IsLatest("power-info", turn) || onlyIfShown && _powerInfoText is not null && PowerBatteryStatusText.Text != _powerInfoText) return;
        var batText = bat.HasBattery
            ? $"{bat.DeviceName} ({bat.HealthPercent?.ToString("0.0", UiText.Numbers) ?? "—"}%, {bat.EstimatedChargeRemainingPercent?.ToString() ?? "—"}%)"
            : UiText.Pick("Pil yok (Masaüstü)", "No battery (Desktop)");
        var size = hib.FileSizeBytes > 0 ? $" ({FormatSize(hib.FileSizeBytes)})" : string.Empty;
        PowerBatteryStatusText.Say(
            $"Pil: {batText} | Hazırda Beklet: {(hib.IsEnabled ? "Açık" : "Kapalı")}{size}",
            $"Battery: {batText} | Hibernation: {(hib.IsEnabled ? "Enabled" : "Disabled")}{size}");
        _powerInfoText = PowerBatteryStatusText.Text;
    }

    private async void OnToggleHibernationClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var res = await Task.Run(() => _gameMode.SetHibernationEnabled(!_gameMode.GetHibernationInfo().IsEnabled));
        ShowToast(res.Message);
        await RefreshPowerAndBatteryInfoAsync();
    }

    private async void OnRunDnsBenchmarkClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("dns-bench", async () =>
        {
            NetDnsStatusText.Say("DNS gecikme testi çalıştırılıyor...", "Running DNS latency benchmark...");
            var results = await _netDns.RunDnsBenchmarkAsync();
            DnsBenchmarkGrid.ItemsSource = results.Select(r => new DnsBenchmarkRowVm(
                r.Provider.Name,
                r.Provider.PrimaryIpv4,
                r.Provider.SecondaryIpv4,
                r.AverageLatencyMs.HasValue ? UiText.Write($"{r.AverageLatencyMs.Value:0.0} ms") : "—",
                r.JitterMs.HasValue ? UiText.Write($"{r.JitterMs.Value:0.0} ms") : "—",
                $"{r.PacketLossPercent:0}%",
                r.IsReachable ? UiText.Pick("Evet", "Yes") : UiText.Pick("Hayır", "No"),
                r.Provider)).ToList();
            NetDnsStatusText.Say($"{results.Count} DNS sağlayıcı test edildi.", $"Benchmarked {results.Count} DNS provider(s).");
        }, BtnRunDnsBench);

    private void OnApplySelectedDnsClick(object sender, RoutedEventArgs args)
    {
        if (NetAdapterCombo.SelectedItem is not string iface || DnsBenchmarkGrid.SelectedItem is not DnsBenchmarkRowVm row)
        {
            ShowToast(UiText.Pick("Bir ağ bağdaştırıcısı ve DNS sağlayıcısı seçin.", "Select a network adapter and a DNS provider."));
            return;
        }
        _netDns.CaptureAndSaveDnsBackup();
        var res = _netDns.ApplyDnsPreset(iface, row.Provider);
        NetDnsStatusText.Text = res.Message;
        ShowToast(res.Message);
    }

    private void OnRestoreDhcpDnsClick(object sender, RoutedEventArgs args)
    {
        if (NetAdapterCombo.SelectedItem is not string iface)
        {
            ShowToast(UiText.Pick("Bir ağ bağdaştırıcısı seçin.", "Select a network adapter."));
            return;
        }
        var saved = _netDns.ReadDnsBackup()?.Adapters.Any(a => a.InterfaceName.Equals(iface, StringComparison.OrdinalIgnoreCase)) == true;
        if (!saved && !ConfirmChange(
                UiText.Pick(
                    $"\"{iface}\" için kayıtlı eski DNS yok. DNS otomatik (DHCP) yapılsın mı? Elle girdiğiniz sunucular varsa silinir.",
                    $"There is no saved DNS for \"{iface}\". Set DNS to automatic (DHCP)? Servers you typed in yourself would be removed."),
                UiText.Pick("Otomatik DNS Onayı", "Confirm Automatic DNS")))
            return;
        var res = saved ? _netDns.RestoreDnsFromBackup(iface) : _netDns.RestoreDhcpDns(iface);
        NetDnsStatusText.Text = res.Message;
        ShowToast(res.Message);
    }

    private async void OnRunNetworkRepairClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("net-repair", async () =>
        {
            if (!ConfirmChange(ToolConfirmations.NetworkRepair(), UiText.Pick("Ağ Onarımı Onayı", "Confirm Network Repair")))
                return;
            NetDnsStatusText.Say("Ağ onarım adımları çalıştırılıyor...", "Running network repair steps...");
            var res = await Task.Run(() => _netDns.RunNetworkRepair());
            NetDnsStatusText.Text = res.Summary;
            ShowToast(res.Summary);
        }, BtnRunNetRepair);

    private async void OnAnalyzeBsodClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        BsodHwStatusText.Say("BSOD ve çökme günlükleri analiz ediliyor...", "Analyzing BSOD minidumps & crash events...");
        var report = await Task.Run(() => _bsodHw.AnalyzeBsodAndCrashes());
        MinidumpsGrid.ItemsSource = report.Minidumps.Select(d => new MinidumpRowVm(
            d.FileName,
            d.DumpTimestampUtc?.LocalDateTime.ToString("g") ?? "—",
            FormatSize(d.SizeBytes),
            d.Format,
            UiText.IsTurkish ? (d.SummaryTr ?? "—") : (d.SummaryEn ?? "—"),
            d.FilePath)).ToList();
        CrashEventsGrid.ItemsSource = report.CrashEvents.Select(c => new CrashEventRowVm(
            c.Source, c.EventId, c.TimeCreatedUtc.LocalDateTime.ToString("g"),
            c.BugCheckCode.HasValue ? $"0x{c.BugCheckCode.Value:X8}" : "—",
            UiText.IsTurkish ? c.SummaryTr : c.SummaryEn)).ToList();
        BsodHwStatusText.Text = UiText.IsTurkish ? report.OverallSummaryTr : report.OverallSummaryEn;
    }

    private async void OnLoadHardwareDriversClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        BsodHwStatusText.Say("Donanım kimliği ve 3. parti sürücüler yükleniyor...", "Loading hardware identity & 3rd-party drivers...");
        var (hw, drivers) = await Task.Run(() => (_bsodHw.GetHardwareIdentity(), _bsodHw.GetThirdPartyDrivers()));
        ThirdPartyDriversGrid.ItemsSource = drivers.Select(d => new ThirdPartyDriverRowVm(
            d.PublishedName, d.OriginalName, d.ProviderName, d.ClassName, d.DriverVersion, d.SignerName)).ToList();
        BsodHwStatusText.Text = DescribeHardware(hw, drivers.Count);
    }

    internal static string DescribeHardware(HardwareIdentitySummary hw, int drivers)
    {
        var gpu = hw.GpuVramBytes is > 0 and var vram ? $"{hw.GpuName} ({FormatSize(vram)})" : hw.GpuName;
        return string.Join("\n",
            UiText.Pick($"İşlemci: {hw.CpuName} ({hw.CpuCores} çekirdek, {hw.CpuLogicalProcessors} iş parçacığı)", $"Processor: {hw.CpuName} ({hw.CpuCores} cores, {hw.CpuLogicalProcessors} threads)"),
            UiText.Pick($"Ekran kartı: {gpu}", $"Graphics card: {gpu}"),
            $"RAM: {FormatSize(hw.TotalRamBytes)}, {hw.RamSpeedSummary}",
            $"BIOS: {hw.BiosVendor} {hw.BiosVersion}, {hw.BiosReleaseDate}",
            UiText.Pick($"Windows ile gelmeyen sürücü: {drivers}", $"Drivers that did not come with Windows: {drivers}"));
    }

    private async void OnExportDriversClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var dlg = new OpenFolderDialog { Title = UiText.Pick("Sürücülerin Dışa Aktarılacağı Klasörü Seçin", "Select Folder to Export 3rd-Party Drivers") };
        if (dlg.ShowDialog(this) != true) return;
        BsodHwStatusText.Say("3. parti sürücüler dışa aktarılıyor...", "Exporting 3rd-party drivers...");
        var res = await Task.Run(() => _bsodHw.ExportThirdPartyDrivers(dlg.FolderName));
        BsodHwStatusText.Text = res.Message;
        ShowToast(res.Message);
    }

    private void OnFileToolBrowseClick(object sender, RoutedEventArgs args)
    {
        var dlg = new OpenFileDialog { Title = UiText.Pick("Dosya Seçin", "Select File"), CheckFileExists = true };
        if (dlg.ShowDialog(this) == true)
            FileToolPathBox.Text = dlg.FileName;
    }

    private async void OnFileToolVerifyClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("verify-file", async () =>
        {
            var path = FileToolPathBox.Text.Trim().Trim('"');
            if (!File.Exists(path))
            {
                ShowToast(UiText.Pick("Önce var olan bir dosya seç.", "Choose an existing file first."));
                return;
            }
            FileToolResultText.Say("Dosya okunuyor...", "Reading the file...");
            try
            {
                var res = await Task.Run(() => BsodAndHardwareDiagnostics.VerifyFileHashAndSignature(path));
                FileToolResultText.Text =
                    UiText.Write($"SHA-256: {res.Sha256Hex}\n{UiText.Pick("Boyut", "Size")}: {FormatSize(res.FileSizeBytes)}\n{UiText.Pick("Dijital imza", "Digital signature")}: {BsodAndHardwareDiagnostics.DescribeSignature(res)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                FileToolResultText.Say($"Dosya okunamadı: {ex.Message}", $"The file could not be read: {ex.Message}");
            }
        }, BtnFileToolVerify);

    private async void OnFileToolShredClick(object sender, RoutedEventArgs args) =>
        await RunExclusiveAsync("shred", async () =>
        {
            var path = FileToolPathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                ShowToast(UiText.Pick("Geçerli bir dosya seçin.", "Select an existing file."));
                return;
            }
            if (!ConfirmChange(ToolConfirmations.Shred(path), UiText.Pick("Dosya Parçalama Onayı", "Confirm File Shred")))
                return;

            FileToolResultText.Say("Dosya parçalanıyor...", "Shredding the file...");
            var res = await Task.Run(() => BsodAndHardwareDiagnostics.ShredFile(path, confirmSsdOverride: true));
            FileToolResultText.Text = UiText.IsTurkish ? res.MessageTr : res.MessageEn;
            ShowToast(FileToolResultText.Text);
        }, BtnFileToolShred);

    // =========================================================================
    // IN-APP UPDATER (GITHUB RELEASES + SHA-256 VERIFIED INSTALLER)
    // =========================================================================

    private readonly AppUpdateService _updater = new();
    private UpdateReleaseInfo? _latestRelease;
    private string? _verifiedInstallerPath;
    private string? _verifiedInstallerSha256;

    private void InitializeUpdaterOnStartup()
    {
        var data = _settings.Load();
        ChkCheckUpdatesOnStartup.IsChecked = data.CheckUpdatesOnStartup;
        if (!data.CheckUpdatesOnStartup) return;

        _ = CheckForUpdatesQuietAsync();
    }

    private async Task CheckForUpdatesQuietAsync()
    {
        try
        {
            var res = await _updater.CheckForUpdatesAsync();
            if (res.Success && res.UpdateAvailable && res.LatestRelease is not null)
            {
                _latestRelease = res.LatestRelease;
                ApplyUpdateAvailableIndicators(_latestRelease.TagName);
            }
        }
        catch
        {
            // Quiet startup check should never disrupt startup
        }
    }

    private void ApplyUpdateAvailableIndicators(string? tagName)
    {
        if (!string.IsNullOrWhiteSpace(tagName))
        {
            BtnCheckUpdates.Content = UiText.Pick("Güncelleme Mevcut!", "Update Available!");
            Home.Learn(f => f with { NewVersion = tagName });
            LblNavUpdatesHub.Say("Güncellemeler · Yeni", "Updates · New");
            _commandDock?.SetUpdateAvailable(tagName);
        }
        else
        {
            Home.Learn(f => f with { NewVersion = null });
            LblNavUpdatesHub.Say("Güncellemeler", "Updates");
            _commandDock?.SetUpdateAvailable(null);
        }
    }

    private void OnOpenErrorLogClick(object sender, RoutedEventArgs args)
    {
        if (!ShellHelpers.OpenInExplorer(Entry.CrashLogPath))
            ShowToast(UiText.Pick("Hata kaydı açılamadı.", "The error log could not be opened."));
    }

    private void OnOpenUpdateModalClick(object sender, RoutedEventArgs args)
    {
        BtnOpenErrorLog.Visibility = File.Exists(Entry.CrashLogPath) ? Visibility.Visible : Visibility.Collapsed;
        ChkCheckUpdatesOnStartup.IsChecked = _settings.Load().CheckUpdatesOnStartup;
        var current = AppUpdateService.GetCurrentVersion();
        UpdateVersionSummaryText.Say(
            $"Mevcut sürüm: v{current.ToString(3)}",
            $"Current version: v{current.ToString(3)}");
        UpdateOverlay.Visibility = Visibility.Visible;
        WindowAnimations.AnimatePanelEntranceAsync(UpdateOverlay);
        if (_latestRelease is not null)
        {
            UpdateVersionSummaryText.Say(
                $"Mevcut: v{current.ToString(3)}  ->  Yeni: {_latestRelease.TagName}",
                $"Current: v{current.ToString(3)}  ->  Latest: {_latestRelease.TagName}");
            UpdateReleaseNotesBox.Say(ReleaseNotes.ForReader(_latestRelease.Body, turkish: true), ReleaseNotes.ForReader(_latestRelease.Body, turkish: false));
            BtnUpdateDownload.IsEnabled = true;
        }
        else
        {
            _ = RunUpdateCheckInModalAsync();
        }
    }

    private void OnCloseUpdateModalClick(object sender, RoutedEventArgs args)
    {
        UpdateOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnCheckUpdatesStartupChanged(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded) return;
        var enabled = ChkCheckUpdatesOnStartup.IsChecked == true;
        _settings.Update(s => s with { CheckUpdatesOnStartup = enabled });
    }

    private async void OnCheckUpdatesNowClick(object sender, RoutedEventArgs args)
    {
        await RunUpdateCheckInModalAsync();
    }

    private async Task RunUpdateCheckInModalAsync()
    {
        BtnUpdateCheckNow.IsEnabled = false;
        BtnUpdateDownload.IsEnabled = false;
        BtnUpdateInstall.IsEnabled = false;
        _verifiedInstallerPath = null;
        _verifiedInstallerSha256 = null;
        UpdateStatusText.Say("GitHub Releases üzerinden güncellemeler denetleniyor...", "Checking GitHub Releases for updates...");

        try
        {
            var res = await _updater.CheckForUpdatesAsync();
            if (!res.Success)
            {
                UpdateStatusText.Text = res.ErrorMessage ?? UiText.Pick("Güncelleme denetimi başarısız.", "Update check failed.");
                return;
            }

            if (!res.UpdateAvailable || res.LatestRelease is null)
            {
                _latestRelease = null;
                ApplyUpdateAvailableIndicators(null);
                UpdateVersionSummaryText.Say(
                    $"Mevcut sürüm: v{res.CurrentVersion} (En güncel)",
                    $"Current version: v{res.CurrentVersion} (Up to date)");
                UpdateReleaseNotesBox.Text = string.Empty;
                UpdateStatusText.Say("En güncel sürümü kullanıyorsunuz.", "You are running the latest version.");
                return;
            }

            _latestRelease = res.LatestRelease;
            ApplyUpdateAvailableIndicators(_latestRelease.TagName);
            UpdateVersionSummaryText.Say(
                $"Mevcut: v{res.CurrentVersion}  ->  Yeni: {_latestRelease.TagName}",
                $"Current: v{res.CurrentVersion}  ->  Latest: {_latestRelease.TagName}");
            UpdateReleaseNotesBox.Say(ReleaseNotes.ForReader(_latestRelease.Body, turkish: true), ReleaseNotes.ForReader(_latestRelease.Body, turkish: false));
            UpdateStatusText.Say(
                $"Yeni sürüm bulundu: {_latestRelease.TagName}. İndirmek için 'İndir ve Doğrula' düğmesine basın.",
                $"Update available: {_latestRelease.TagName}. Click 'Download & Verify' to fetch and verify SHA-256.");
            BtnUpdateDownload.IsEnabled = true;
        }
        finally
        {
            BtnUpdateCheckNow.IsEnabled = true;
        }
    }

    private async void OnDownloadVerifyUpdateClick(object sender, RoutedEventArgs args)
    {
        if (_latestRelease is null) return;
        BtnUpdateDownload.IsEnabled = false;
        BtnUpdateInstall.IsEnabled = false;
        UpdateDownloadProgress.Value = 0;
        UpdateDownloadProgress.Visibility = Visibility.Visible;
        UpdateStatusText.Say("Kurulum dosyası indiriliyor ve SHA-256 doğrulanıyor...", "Downloading installer and verifying SHA-256...");

        var progress = new Progress<double>(pct => UpdateDownloadProgress.Value = pct * 100.0);
        UpdateDownloadResult res;
        try
        {
            res = await _updater.DownloadAndVerifyAsync(_latestRelease, progress);
        }
        catch (Exception ex)
        {
            Entry.WriteCrashLog("UpdateDownload.Exception", ex);
            res = new UpdateDownloadResult(false, null, null, null, null);
        }

        if (!res.Success || string.IsNullOrWhiteSpace(res.FilePath) || string.IsNullOrWhiteSpace(res.ActualSha256))
        {
            UpdateDownloadProgress.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = res.ErrorMessage ?? UiText.Pick("İndirme veya SHA-256 doğrulaması başarısız.", "Download or SHA-256 verification failed.");
            BtnUpdateDownload.IsEnabled = true;
            return;
        }

        UpdateDownloadProgress.Value = 100;
        _verifiedInstallerPath = res.FilePath;
        _verifiedInstallerSha256 = res.ActualSha256;
        UpdateStatusText.Say(
            $"SHA-256 doğrulandı ({res.ActualSha256[..16]}...). Kuruluma hazır.",
            $"SHA-256 verified ({res.ActualSha256[..16]}...). Ready to install.");
        BtnUpdateInstall.IsEnabled = true;
    }

    private void OnInstallAndRestartClick(object sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(_verifiedInstallerPath) || string.IsNullOrWhiteSpace(_verifiedInstallerSha256))
            return;

        if (!AppUpdateService.LaunchVerifiedInstaller(_verifiedInstallerPath, _verifiedInstallerSha256, out var error))
        {
            UpdateStatusText.Text = error ?? UiText.Pick("Kurulum başlatılamadı.", "Failed to launch installer.");
            return;
        }

        Application.Current.Shutdown();
    }
}
