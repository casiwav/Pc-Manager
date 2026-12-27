using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner;

public partial class ScanWindow
{
    private readonly OrphanedAppScanner _orphanScanner = new();
    private readonly AppCacheCleaner _appCacheCleaner = new();
    private readonly PrivacyAndHostsManager _privacyManager = new();
    private readonly BaselineManager _baselineManager = new();
    internal LocalAllowlistStore AllowlistStore { get; set; } = new();

    private IReadOnlyList<LiveNetConnVm> _allLiveNet = [];
    private IReadOnlyList<KernelDriverVm> _allDrivers = [];
    private IReadOnlyList<ProcessTreeRowVm> _allProcTree = [];
    private List<SelectableAppCacheVm> _appCacheItems = [];
    private List<OrphanRowVm> _orphanItems = [];
    private System.Collections.ObjectModel.ObservableCollection<EditableHostsRowVm> _hostsItems = [];

    /// <summary>Windows' own sample lines: not shown, but kept when the file is saved.</summary>
    private List<HostsEntry> _hostsSamples = [];
    private bool _deepNetLoaded;
    private bool _deepDriversLoaded;
    private bool _deepProcLoaded;
    private bool _privacyLoaded;

    // =========================================================================
    // FEATURE #12: PII-REDACTED SUPPORT BUNDLE EXPORT
    // =========================================================================

    private void OnExportRedactedJsonClick(object sender, RoutedEventArgs args)
    {
        if (_activeRecord is null) return;
        var dlg = new SaveFileDialog
        {
            Title = UiText.Pick("Maskelenmiş Destek Paketi Dışa Aktar (JSON)", "Export PII-Redacted Support Bundle (JSON)"),
            Filter = "JSON (*.json)|*.json",
            DefaultExt = ".json",
            FileName = $"fosheptic-redacted-{_activeRecord.Id}.json"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ReportExporter.ExportRedactedJson(_activeRecord, dlg.FileName);
            ShowToast(UiText.Pick("Maskelenmiş JSON paketi dışa aktarıldı.", "Redacted JSON bundle exported."));
        }
        catch (Exception ex)
        {
            ShowToast($"{UiText.Pick("Dışa aktarma hatası", "Export error")}: {ex.Message}");
        }
    }

    // =========================================================================
    // FEATURE #10: GOLDEN BASELINE DIFF
    // =========================================================================

    private void RefreshBaselineStatus()
    {
        var snap = _baselineManager.LoadSnapshot();
        if (snap is null)
        {
            BaselineStatusText.Say(
                "Altın Baz (Golden Baseline): Henüz ayarlanmadı. Temiz bir tarama seçip 'Altın Baz Olarak Kaydet' düğmesine basın.",
                "Golden Baseline: Not set yet. Select a clean scan and click 'Set as Golden Baseline'.");
            BaselineStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            BtnDeleteBaseline.Visibility = Visibility.Collapsed;
            return;
        }

        BaselineStatusText.Say(
            $"Altın Baz kayıtlı ({ShellHelpers.FormatTimestamp(snap.SavedAt)} · {snap.MachineName}) — 'Compare with Baseline' ile mevcut taramayı kıyaslayın.",
            $"Golden Baseline saved ({ShellHelpers.FormatTimestamp(snap.SavedAt)} · {snap.MachineName}) — click 'Compare with Baseline' to diff against the active scan.");
        BaselineStatusText.Foreground = (Brush)FindResource("StatusCleanFg");
        BtnDeleteBaseline.Visibility = Visibility.Visible;
    }

    private void OnSetGoldenBaselineClick(object sender, RoutedEventArgs args)
    {
        var target = _activeRecord;
        if (HistoryGrid.SelectedItem is ScanHistoryItemVm hist)
            target = _store.Load(hist.Id) ?? target;

        if (target is null)
        {
            ShowToast(UiText.Pick("Baz olarak kaydedilecek bir tarama yok.", "No scan available to save as baseline."));
            return;
        }

        _baselineManager.SaveBaseline(target.Report);
        RefreshBaselineStatus();
        ShowToast(UiText.Pick("Seçili tarama Altın Baz olarak kaydedildi.", "Saved as Golden Baseline."));
    }

    private void OnCompareGoldenBaselineClick(object sender, RoutedEventArgs args)
    {
        if (_activeRecord is null)
        {
            ShowToast(UiText.Pick("Karşılaştırılacak etkin tarama yok.", "No active scan to compare."));
            return;
        }

        var diff = _baselineManager.CompareWithSavedBaseline(_activeRecord.Report);
        if (diff is null)
        {
            ShowToast(_baselineManager.Exists()
                ? UiText.Pick("Kayıtlı baz dosyası bozuk. Yeni bir baz kaydedin.", "The saved baseline is damaged. Save a new one.")
                : UiText.Pick("Önce bir Altın Baz kaydedin.", "Set a Golden Baseline first."));
            return;
        }

        BaselineStatusText.Say(
            $"Baz Farkı: +{diff.AddedItems.Count} eklenen · -{diff.RemovedItems.Count} kaldırılan · {diff.ChangedItems.Count} değişen · Yeni Şüpheli: {diff.NewSuspiciousCount} · Yeni Başlangıç/Sürücü: {diff.NewStartupOrDriverCount}",
            $"Baseline Diff: +{diff.AddedItems.Count} added · -{diff.RemovedItems.Count} removed · {diff.ChangedItems.Count} changed · New Suspicious: {diff.NewSuspiciousCount} · New Startup/Driver: {diff.NewStartupOrDriverCount}");
        BaselineStatusText.Foreground = diff.NewSuspiciousCount > 0
            ? (Brush)FindResource("StatusWarnFg")
            : (Brush)FindResource("StatusCleanFg");

        // The items themselves go to the comparison page, where they can be allowed or removed.
        SwitchTab("diff");
        DiffRiskDeltaText.Text = "—";
        DiffVerdictChangeText.Text = "—";
        DiffEvidenceDeltaText.Text = $"+{diff.AddedItems.Count} / -{diff.RemovedItems.Count}";
        DiffIndicatorDeltaText.Text = $"+{diff.NewSuspiciousCount}";
        DiffIndicatorDeltaText.Foreground = (Brush)FindResource(diff.NewSuspiciousCount > 0 ? "StatusWarnFg" : "StatusCleanFg");
        DiffEvidenceGrid.ItemsSource = diff.Rows.Select(DiffEvidenceVm.From).ToList();
        DiffCollectorsGrid.ItemsSource = null;
        var text = diff.Rows.Count == 0
            ? UiText.Pick("Kayıtlı baza göre hiçbir şey değişmemiş.", "Nothing has changed since the saved baseline.")
            : UiText.Pick(
                $"Kayıtlı baza göre: {diff.AddedItems.Count} yeni, {diff.ChangedItems.Count} değişen, {diff.RemovedItems.Count} kaldırılan öğe. Yeni başlangıç öğesi veya sürücü: {diff.NewStartupOrDriverCount}.",
                $"Since the saved baseline: {diff.AddedItems.Count} new, {diff.ChangedItems.Count} changed, {diff.RemovedItems.Count} removed. New startup items or drivers: {diff.NewStartupOrDriverCount}.");
        if (diff.SkippedCollectors.Count > 0)
        {
            var names = string.Join(", ", diff.SkippedCollectors.Select(id => ShellHelpers.LocalizeSource(EvidenceAnalysis.TitleFor(id))));
            text += " " + UiText.Pick($"İki taramadan birinde tamamlanmadığı için karşılaştırılmadı: {names}.", $"Not compared, because one of the two scans did not finish them: {names}.");
        }
        DiffExplanationText.Text = text;
    }

    private void OnDeleteGoldenBaselineClick(object sender, RoutedEventArgs args)
    {
        if (_baselineManager.DeleteBaseline())
        {
            RefreshBaselineStatus();
            ShowToast(UiText.Pick("Altın Baz temizlendi.", "Golden Baseline cleared."));
        }
    }

    // =========================================================================
    // FEATURE #11: LOCAL ALLOWLIST STORE
    // =========================================================================

    private void RefreshAllowlistGrid()
    {
        var rules = AllowlistStore.LoadRules().Select(AllowlistRuleVm.From).ToList();
        AllowlistGrid.ItemsSource = rules;
        AllowlistCountTitle.Say($"İzin verilenler ({rules.Count})", $"Allowed items ({rules.Count})");
    }

    /// <summary>The scan on screen is judged again, so what was just allowed leaves the findings at once.</summary>
    private void OnAllowlistChanged()
    {
        RefreshAllowlistGrid();
        if (_activeRecord is not null) BindScanRecord(_activeRecord);
    }

    private void AddToAllowlist(string? sha256, string? path, string? note)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(sha256) && sha256 != "—")
            {
                AllowlistStore.AddRule(AllowlistRuleKind.Sha256, sha256.Trim(), note);
            }
            else if (!string.IsNullOrWhiteSpace(path) && path != "—")
            {
                AllowlistStore.AddRule(AllowlistRuleKind.PathPrefix, path.Trim(), note);
            }
            else
            {
                ShowToast(UiText.Pick("Bu kaydın bir dosyası yok, izin listesine eklenemez.", "This record has no file, so it cannot be put on the allowlist."));
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast(ex.Message);
            return;
        }

        OnAllowlistChanged();
        ShowToast(UiText.Pick("Yerel izin listesine eklendi.", "Added to local allowlist."));
    }

    private void OnAllowlistSelectedFindingClick(object sender, RoutedEventArgs args)
    {
        if (_selectedFinding is null)
        {
            ShowToast(UiText.Pick("Önce bir bulgu seçin.", "Select a finding first."));
            return;
        }
        AddToAllowlist(_selectedFinding.Sha256, _selectedFinding.Path, _selectedFinding.RawTitle);
    }

    private void OnAllowlistSelectedEvidenceClick(object sender, RoutedEventArgs args)
    {
        if (EvidenceGrid.SelectedItem is not EvidenceRowVm row)
        {
            ShowToast(UiText.Pick("Önce bir kanıt satırı seçin.", "Select an evidence row first."));
            return;
        }
        AddToAllowlist(row.Sha256, row.FullPath, row.Title);
    }

    private void OnInspectorAllowlistClick(object sender, RoutedEventArgs args)
    {
        if (_lastInspection is null) return;
        AddToAllowlist(_lastInspection.Sha256, _lastInspection.FullPath, _lastInspection.FileName);
        UpdateInspectorAllowlistButton();
    }

    private void UpdateInspectorAllowlistButton()
    {
        if (_lastInspection is null) return;
        var allowed = AllowlistStore.IsAllowed(_lastInspection.Sha256, _lastInspection.Signer, _lastInspection.FullPath);
        BtnInspAllowlist.Content = allowed
            ? UiText.Pick("İzin Listesinde ✓", "Allowlisted ✓")
            : UiText.Pick("İzin Listesine Ekle", "Allowlist This File");
    }

    private void OnRemoveAllowlistRuleClick(object sender, RoutedEventArgs args)
    {
        if (AllowlistGrid.SelectedItem is not AllowlistRuleVm rule)
        {
            ShowToast(UiText.Pick("Kaldırmak için bir kural seçin.", "Select an allowlist rule to remove."));
            return;
        }
        if (AllowlistStore.RemoveRule(rule.Id))
        {
            OnAllowlistChanged();
            ShowToast(UiText.Pick("Kural izin listesinden kaldırıldı.", "Rule removed from allowlist."));
        }
    }

    // =========================================================================
    // FEATURE #3: PE DEEP PROFILE IN FILE INSPECTOR
    // =========================================================================

    private void UpdatePeDeepProfileUi(FileInspectionResult result)
    {
        UpdateInspectorAllowlistButton();
        if (result.PeProfile is not { IsValidPe: true } pe)
        {
            InspPeProfileSummary.Say("Geçerli PE ikili dosyası değil veya profil üretilemedi.", "Not a valid PE binary or no PE profile available.");
            InspPeRiskyImports.Text = string.Empty;
            return;
        }

        var arch = pe.Is64Bit ? "PE32+ (64-bit)" : "PE32 (32-bit)";
        var imphash = string.IsNullOrWhiteSpace(pe.Imphash) ? "—" : pe.Imphash;
        var compiler = string.IsNullOrWhiteSpace(pe.DetectedCompilerOrPacker) ? "Standard" : pe.DetectedCompilerOrPacker;
        InspPeProfileSummary.Text =
            $"{arch} ({pe.MachineType}) · Compiler/Packer: {compiler} · Max Entropy: {pe.MaxSectionEntropy.ToString("0.00", CultureInfo.InvariantCulture)}\n" +
            $"Imphash: {imphash} · Imports: {pe.ImportedDlls.Count} DLLs / {pe.ImportedFunctionCount} functions · Sections: {pe.Sections.Count}";

        if (pe.RiskyImportFlags.Count > 0)
        {
            InspPeRiskyImports.Text = UiText.Pick("Riskli API İçe Aktarımları: ", "Risky Import Flags: ") +
                string.Join(" | ", pe.RiskyImportFlags.Select(f => $"[{f.Severity.ToUpperInvariant()}] {f.Category}: {string.Join(", ", f.MatchedApis)}"));
            InspPeRiskyImports.Foreground = (Brush)FindResource("StatusWarnFg");
        }
        else
        {
            InspPeRiskyImports.Say("Yüksek riskli API kombinasyonu saptanmadı.", "No high-risk Win32 API import combinations detected.");
            InspPeRiskyImports.Foreground = (Brush)FindResource("StatusCleanFg");
        }
    }

    // =========================================================================
    // FEATURES #1, #2, #5, #6: DEEP INSPECT TAB
    // =========================================================================

    private void OnDeepInspectTabOpened()
    {
        if (!_deepNetLoaded) _ = RefreshLiveNetAsync();
    }

    private void OnDeepSubTabChecked(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || sender is not RadioButton rb || rb.Tag is not string tag) return;
        SubPanelNet.Visibility = tag == "net" ? Visibility.Visible : Visibility.Collapsed;
        SubPanelDrivers.Visibility = tag == "drivers" ? Visibility.Visible : Visibility.Collapsed;
        SubPanelMemory.Visibility = tag == "memory" ? Visibility.Visible : Visibility.Collapsed;
        SubPanelProcTree.Visibility = tag == "proctree" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "net" && !_deepNetLoaded) _ = RefreshLiveNetAsync();
        if (tag == "drivers" && !_deepDriversLoaded) _ = RefreshDriversAsync();
        if (tag == "proctree" && !_deepProcLoaded) _ = RefreshProcTreeAsync();
    }

    // --- #1 Live Network ---
    private async Task RefreshLiveNetAsync()
    {
        _deepNetLoaded = true;
        DeepInspectStatusText.Say("Canlı TCP/UDP bağlantıları okunuyor...", "Reading live TCP/UDP tables...");
        var entries = await Task.Run(() => NetworkConnectionMapper.GetLiveConnections());
        _allLiveNet = entries.Select(LiveNetConnVm.From).ToList();
        ApplyLiveNetFilter();
        DeepInspectStatusText.Say($"Son yenileme: {ShellHelpers.FormatTimestamp(DateTimeOffset.Now)}", $"Updated: {ShellHelpers.FormatTimestamp(DateTimeOffset.Now)}");
    }

    private void ApplyLiveNetFilter()
    {
        var q = LiveNetSearchBox.Text;
        IEnumerable<LiveNetConnVm> pool = _allLiveNet;
        if (!string.IsNullOrWhiteSpace(q))
        {
            pool = pool.Where(c => SmartTriage.ContainsWords(q, c.ProcessName, c.LocalEndpoint, c.RemoteEndpoint, c.State, c.Protocol));
        }
        var list = pool.ToList();
        LiveNetGrid.ItemsSource = list;
        LiveNetCountLabel.Text = UiText.Write($"{list.Count} / {_allLiveNet.Count} {UiText.Pick("bağlantı", "connections")}");
    }

    private void OnRefreshLiveNetClick(object sender, RoutedEventArgs args) => _ = RefreshLiveNetAsync();
    private void OnLiveNetFilterChanged(object sender, TextChangedEventArgs args) => ApplyLiveNetFilter();

    private void OnLiveNetSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (LiveNetGrid.SelectedItem is not LiveNetConnVm c) return;
        LiveNetDetailTitle.Text = $"{c.ProcessName} (PID {c.Pid})  ·  {c.Protocol} {c.LocalEndpoint} → {c.RemoteEndpoint} [{c.State}]";
        LiveNetDetailBody.Text = UiText.Write($"{UiText.Pick("Yol", "Path")}: {(string.IsNullOrWhiteSpace(c.ExecutablePath) ? "—" : c.ExecutablePath)}\n{UiText.Pick("Yayıncı", "Publisher")}: {c.Publisher} · {UiText.Pick("İmza", "Signature")}: {ShellHelpers.LocalizeSignature(c.SignatureStatus)} · {UiText.Pick("Sınıflandırma", "Classification")}: {c.ClassificationLabel}");
    }

    private void OnCopyLiveNetPathClick(object sender, RoutedEventArgs args)
    {
        if (LiveNetGrid.SelectedItem is LiveNetConnVm c && ShellHelpers.TryCopyText(c.ExecutablePath))
            ShowToast(UiText.Pick("Yol kopyalandı.", "Path copied."));
    }

    private void OnInspectLiveNetClick(object sender, RoutedEventArgs args)
    {
        InspectPathInStudio((LiveNetGrid.SelectedItem as LiveNetConnVm)?.ExecutablePath);
    }

    // --- #5 Kernel Drivers & BYOVD ---
    private async Task RefreshDriversAsync()
    {
        _deepDriversLoaded = true;
        DeepInspectStatusText.Say("Çekirdek sürücüleri denetleniyor...", "Auditing loaded kernel drivers...");
        var drivers = await Task.Run(() => KernelDriverAuditor.AuditLoadedDrivers());
        _allDrivers = drivers.Select(KernelDriverVm.From).ToList();
        ApplyDriverFilter();
        DeepInspectStatusText.Say($"Son denetim: {ShellHelpers.FormatTimestamp(DateTimeOffset.Now)}", $"Audited: {ShellHelpers.FormatTimestamp(DateTimeOffset.Now)}");
    }

    private void ApplyDriverFilter()
    {
        var q = DriverSearchBox.Text;
        IEnumerable<KernelDriverVm> pool = _allDrivers;
        if (!string.IsNullOrWhiteSpace(q))
        {
            pool = pool.Where(d => SmartTriage.ContainsWords(q, d.DriverName, d.Signer, d.NormalizedPath, d.StatusLabel));
        }
        var list = pool.ToList();
        DriversGrid.ItemsSource = list;
        DriverCountLabel.Text = UiText.Write($"{list.Count} / {_allDrivers.Count} {UiText.Pick("sürücü", "drivers")}");
    }

    private void OnRefreshDriversClick(object sender, RoutedEventArgs args) => _ = RefreshDriversAsync();
    private void OnDriverFilterChanged(object sender, TextChangedEventArgs args) => ApplyDriverFilter();

    private void OnDriverSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (DriversGrid.SelectedItem is not KernelDriverVm d) return;
        DriverDetailTitle.Text = $"{d.DriverName}  [{d.StatusLabel}]  ·  Base: {d.BaseAddressHex}";
        DriverDetailBody.Text = UiText.Write($"{UiText.Pick("Yol", "Path")}: {d.NormalizedPath}\nSHA-256: {d.Sha256} · BYOVD: {d.ByovdReason}");
    }

    private void OnCopyDriverPathClick(object sender, RoutedEventArgs args)
    {
        if (DriversGrid.SelectedItem is KernelDriverVm d && ShellHelpers.TryCopyText(d.NormalizedPath))
            ShowToast(UiText.Pick("Sürücü yolu kopyalandı.", "Driver path copied."));
    }

    private void OnInspectDriverClick(object sender, RoutedEventArgs args)
    {
        InspectPathInStudio((DriversGrid.SelectedItem as KernelDriverVm)?.NormalizedPath);
    }

    // --- #2 Memory Anomalies ---
    private async void OnRunMemoryScanClick(object sender, RoutedEventArgs args)
    {
        BtnRunMemScan.IsEnabled = false;
        MemScanStatusText.Say("Kullanıcı modu süreçleri taranıyor (salt-okunur)...", "Scanning user-mode processes (read-only)...");
        try
        {
            var findings = await Task.Run(() => MemoryAnomalyScanner.ScanRunningProcesses());
            var vms = findings.Select(MemoryAnomalyVm.From).ToList();
            MemoryGrid.ItemsSource = vms;
            if (vms.Count == 0)
            {
                MemScanStatusText.Say(
                    "Bellek anomalisi saptanmadı (özel RWX veya desteksiz PE başlığı bulunmadı).",
                    "No memory anomalies detected (no private RWX or unbacked reflective PE headers found).");
                MemScanStatusText.Foreground = (Brush)FindResource("StatusCleanFg");
            }
            else
            {
                MemScanStatusText.Say(
                    $"{vms.Count} bellek anomalisi bulundu — ayrıntıları aşağıda inceleyin.",
                    $"{vms.Count} memory anomaly finding(s) detected — review details below.");
                MemScanStatusText.Foreground = (Brush)FindResource("StatusWarnFg");
            }
        }
        finally
        {
            BtnRunMemScan.IsEnabled = true;
        }
    }

    // --- #6 Process Tree & File-Lock Finder ---
    private async Task RefreshProcTreeAsync()
    {
        _deepProcLoaded = true;
        var roots = await Task.Run(() => ProcessTreeAndLockAnalyzer.BuildProcessTree());
        _allProcTree = ProcessTreeRowVm.Flatten(roots);
        ApplyProcTreeFilter();
    }

    private void ApplyProcTreeFilter()
    {
        var q = ProcTreeSearchBox.Text;
        IEnumerable<ProcessTreeRowVm> pool = _allProcTree;
        if (!string.IsNullOrWhiteSpace(q))
        {
            pool = pool.Where(p => SmartTriage.ContainsWords(q, p.IndentedName, p.ExecutablePath, p.Pid.ToString(CultureInfo.InvariantCulture)));
        }
        var list = pool.ToList();
        ProcTreeGrid.ItemsSource = list;
        ProcTreeCountLabel.Text = UiText.Write($"{list.Count} {UiText.Pick("işlem", "processes")}");
    }

    private void OnRefreshProcTreeClick(object sender, RoutedEventArgs args) => _ = RefreshProcTreeAsync();
    private void OnProcTreeFilterChanged(object sender, TextChangedEventArgs args) => ApplyProcTreeFilter();

    private void OnBrowseFileLockClick(object sender, RoutedEventArgs args)
    {
        var dlg = new OpenFileDialog
        {
            Title = UiText.Pick("Kilit Kontrolü İçin Dosya Seçin", "Select File to Check Locks"),
            Filter = "All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true)
            FileLockPathBox.Text = dlg.FileName;
    }

    private async void OnCheckFileLockClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var path = FileLockPathBox.Text?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            ShowToast(UiText.Pick("Geçerli bir dosya yolu girin.", "Enter a valid file path."));
            return;
        }
        var lockers = await Task.Run(() => ProcessTreeAndLockAnalyzer.FindLockingProcesses(path));
        var vms = lockers.Select(FileLockRowVm.From).ToList();
        FileLockGrid.ItemsSource = vms;
        ShowToast(vms.Count == 0
            ? UiText.Pick("Bu dosyayı kilitleyen işlem bulunmadı.", "No processes are currently locking this file.")
            : UiText.Pick($"{vms.Count} kilitleyen işlem bulundu.", $"Found {vms.Count} locking process(es)."));
    }

    // =========================================================================
    // FEATURES #7, #8, #9: APP CACHE CLEANER, ORPHANED APPS, PRIVACY & HOSTS
    // =========================================================================

    private async void OnScanAppCachesClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var cfg = _settings.Load();
        var targets = await Task.Run(() => _appCacheCleaner.PreviewCaches());
        _appCacheItems = targets.Select(t =>
        {
            var vm = SelectableAppCacheVm.From(t);
            if (CacheExclusionPolicy.IsExcluded(t.Id, t.AppName, t.Category, t.Path, cfg.ProtectGameShaderCaches, cfg.ExcludedCacheEntries))
                vm.IsSelected = false;
            return vm;
        }).ToList();
        AppCacheGrid.ItemsSource = _appCacheItems;
        var total = targets.Sum(t => t.SizeBytes);
        var files = targets.Sum(t => t.FileCount);
        AppCacheSummaryText.Say(
            $"Bulunan uygulama önbelleği: {ShellHelpers.FormatBytes(total)} ({files} dosya) · Çerezler ve parolalar korunur.",
            $"Found app caches: {ShellHelpers.FormatBytes(total)} ({files} files) · Cookies & passwords are never touched.");
    }

    private async void OnCleanSelectedAppCachesClick(object sender, RoutedEventArgs args)
    {
        var ids = _appCacheItems.Where(x => x.IsSelected).Select(x => x.Id).ToList();
        if (ids.Count == 0)
        {
            ShowToast(UiText.Pick("Önce temizlenecek önbellekleri tarayıp seçin.", "Scan and select at least one app cache first."));
            return;
        }
        var cfg = _settings.Load();
        BtnCleanAppCaches.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _appCacheCleaner.CleanTargets(ids, cfg.ProtectGameShaderCaches, cfg.ExcludedCacheEntries));
            ShowToast(UiText.Pick(
                $"Uygulama önbelleği temizlendi: {ShellHelpers.FormatBytes(res.FreedBytes)} ({res.DeletedFiles} dosya).",
                $"App caches cleaned: {ShellHelpers.FormatBytes(res.FreedBytes)} ({res.DeletedFiles} files)."));
            OnScanAppCachesClick(sender, args);
        }
        finally
        {
            BtnCleanAppCaches.IsEnabled = true;
        }
    }

    private void OnToggleSelectAllAppCachesClick(object sender, RoutedEventArgs args)
    {
        if (_appCacheItems.Count == 0) return;
        var selectAll = _appCacheItems.Any(x => !x.IsSelected);
        foreach (var item in _appCacheItems)
            item.IsSelected = selectAll;
        AppCacheGrid.Items.Refresh();
        BtnSelectAllAppCaches.Content = selectAll ? UiText.Pick("Temizle", "Clear") : UiText.Pick("Tümünü Seç", "Select All");
    }

    private async void OnScanOrphansClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var candidates = await Task.Run(() => _orphanScanner.ScanOrphans());
        _orphanItems = candidates.Select(OrphanRowVm.From).ToList();
        OrphanGrid.ItemsSource = _orphanItems;
        BtnSelectAllOrphans.Content = UiText.Pick("Tümünü Seç", "Select All");
        var total = candidates.Sum(c => c.SizeBytes);
        OrphanSummaryText.Text = _orphanItems.Count == 0
            ? UiText.Pick("Artık klasör bulunamadı.", "No leftover folders were found.")
            : UiText.Pick(
            $"{_orphanItems.Count} artık klasör bulundu ({ShellHelpers.FormatBytes(total)}). Silme işlemi Geri Dönüşüm Kutusu'na taşır.",
            $"Found {_orphanItems.Count} leftover folder(s) ({ShellHelpers.FormatBytes(total)}). Deletion moves safely to Recycle Bin.");
    }

    private void OnToggleSelectAllOrphansClick(object sender, RoutedEventArgs args)
    {
        if (_orphanItems.Count == 0) return;
        var selectAll = _orphanItems.Any(x => !x.IsSelected);
        foreach (var item in _orphanItems)
            item.IsSelected = selectAll;
        OrphanGrid.Items.Refresh();
        BtnSelectAllOrphans.Content = selectAll ? UiText.Pick("Temizle", "Clear") : UiText.Pick("Tümünü Seç", "Select All");
    }

    private async void OnDeleteSelectedOrphanClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var targets = _orphanItems.Where(x => x.IsSelected).ToList();
        if (targets.Count == 0 && OrphanGrid.SelectedItem is OrphanRowVm selected)
            targets.Add(selected);

        if (targets.Count == 0)
        {
            ShowToast(UiText.Pick("Önce en az bir artık klasör seçin.", "Select at least one orphaned folder first."));
            return;
        }

        var preview = string.Join("\n", targets.Take(6).Select(t => "• " + t.Path));
        if (targets.Count > 6) preview += $"\n... (+{targets.Count - 6})";
        var confirm = MessageBox.Show(
            this,
            UiText.Pick(
                $"{targets.Count} klasör Windows Geri Dönüşüm Kutusu'na taşınacak:\n\n{preview}\n\nOnaylıyor musunuz?",
                $"Move {targets.Count} leftover folder(s) to the Windows Recycle Bin?\n\n{preview}"),
            "Fosheptic",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var moved = 0;
        var failed = 0;
        await Task.Run(() =>
        {
            foreach (var item in targets)
            {
                var res = _orphanScanner.SafeDeleteOrphan(item.Path);
                if (res.Success) moved++; else failed++;
            }
        });

        ShowToast(UiText.Pick(
            $"{moved} klasör Geri Dönüşüm Kutusu'na taşındı" + (failed > 0 ? $" ({failed} atlandı)." : "."),
            $"Moved {moved} folder(s) to Recycle Bin" + (failed > 0 ? $" ({failed} skipped)." : ".")));
        OnScanOrphansClick(this, args);
    }

    private async Task RefreshPrivacyAndHostsAsync()
    {
        _privacyLoaded = true;
        await RefreshPrivacyAsync();
        await RefreshHostsAsync();
    }

    private async Task RefreshPrivacyAsync()
    {
        var status = await Task.Run(() => _privacyManager.GetPrivacyStatus());
        PrivacyTelemetryState.Text = status.TelemetryDisabled == true
            ? WindowsEdition.AllowsTelemetryOff
                ? UiText.Pick("Kapalı (Gizli)", "Disabled (Private)")
                : UiText.Pick("En az (yalnızca gerekli veriler)", "Minimum (required data only)")
            : UiText.Pick("Varsayılan (Açık)", "Default (Enabled)");
        PrivacyAdIdState.Text = status.AdvertisingIdDisabled == true ? UiText.Pick("Kapalı (Gizli)", "Disabled (Private)") : UiText.Pick("Varsayılan (Açık)", "Default (Enabled)");
        PrivacyDiagTrackState.Text = status.DiagTrackDisabled == true ? UiText.Pick("Devre Dışı", "Disabled") : UiText.Pick("Etkin / Varsayılan", "Enabled / Default");
    }

    /// <summary>Reads the file again. Lines that were edited here and not saved are lost, so only do this when asked to.</summary>
    private async Task RefreshHostsAsync()
    {
        ShowHosts(await Task.Run(() => _privacyManager.ReadHostsEntries()));
    }

    internal void ShowHosts(IReadOnlyList<HostsEntry> entries)
    {
        _hostsSamples = entries.Where(PrivacyAndHostsManager.IsWindowsSample).ToList();
        _hostsItems = new(entries.Except(_hostsSamples).Select(EditableHostsRowVm.From));
        HostsGrid.ItemsSource = _hostsItems;
        HostsStatusText.Say(
            _hostsItems.Count == 0 ? "HOSTS dosyasında kural yok." : "",
            _hostsItems.Count == 0 ? "There are no rules in the HOSTS file." : "");
    }

    private void OnHostsBlockClick(object sender, RoutedEventArgs args)
    {
        if (PrivacyAndHostsManager.HostFromInput(TxtHostsSite.Text) is not { } host)
        {
            HostsStatusText.Say("Bir site adresi yazın, örneğin ornek.com.", "Type the address of a site, for example example.com.");
            return;
        }

        // example.com and www.example.com are two names to HOSTS.
        var names = host.StartsWith("www.", StringComparison.Ordinal) ? [host[4..], host] : new[] { host, "www." + host };
        var added = names.Where(n => !_hostsItems.Any(i => i.IsEnabled && string.Equals(i.Hostname.Trim(), n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (added.Count == 0)
        {
            HostsStatusText.Say($"{host} için zaten bir kural var.", $"There already is a rule for {host}.");
            return;
        }

        // "::" too: a site with an IPv6 address would otherwise still open.
        foreach (var name in added)
        {
            _hostsItems.Add(new() { IsEnabled = true, IpAddress = "0.0.0.0", Hostname = name });
            _hostsItems.Add(new() { IsEnabled = true, IpAddress = "::", Hostname = name });
        }
        TxtHostsSite.Clear();
        HostsStatusText.Say($"{host} listeye eklendi. Geçerli olması için HOSTS dosyasını kaydedin.", $"{host} is in the list. Save HOSTS for it to take effect.");
    }

    private void OnHostsRemoveClick(object sender, RoutedEventArgs args)
    {
        if (HostsGrid.SelectedItem is not EditableHostsRowVm row)
        {
            HostsStatusText.Say("Önce listeden bir satır seçin.", "Choose a line in the list first.");
            return;
        }

        HostsGrid.CancelEdit(System.Windows.Controls.DataGridEditingUnit.Row);
        _hostsItems.Remove(row);
        // A blocked site is one line per address family; taking one out unblocks the site, so its pair goes too.
        if (IsBlockAddress(row.IpAddress))
        {
            foreach (var twin in _hostsItems.Where(i => IsBlockAddress(i.IpAddress) &&
                         string.Equals(i.Hostname.Trim(), row.Hostname.Trim(), StringComparison.OrdinalIgnoreCase)).ToList())
                _hostsItems.Remove(twin);
        }
        HostsStatusText.Say($"{row.Hostname} listeden çıkarıldı. Geçerli olması için HOSTS dosyasını kaydedin.", $"{row.Hostname} is out of the list. Save HOSTS for it to take effect.");
    }

    private static bool IsBlockAddress(string address) => address.Trim() is "0.0.0.0" or "::";

    private async void OnToggleTelemetryClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var cur = await Task.Run(() => _privacyManager.GetPrivacyStatus());
        var res = await Task.Run(() => _privacyManager.DisableWindowsTelemetry(!(cur.TelemetryDisabled == true)));
        await RefreshPrivacyAsync();
        await RefreshPerformanceAsync();
        ShowToast(res.Message);
    }

    private async void OnToggleAdIdClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var cur = await Task.Run(() => _privacyManager.GetPrivacyStatus());
        var res = await Task.Run(() => _privacyManager.DisableAdvertisingId(!(cur.AdvertisingIdDisabled == true)));
        await RefreshPrivacyAsync();
        await RefreshPerformanceAsync();
        ShowToast(res.Message);
    }

    private async void OnToggleDiagTrackClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var cur = await Task.Run(() => _privacyManager.GetPrivacyStatus());
        var res = await Task.Run(() => _privacyManager.DisableDiagTrackService(!(cur.DiagTrackDisabled == true)));
        await RefreshPrivacyAsync();
        await RefreshPerformanceAsync();
        ShowToast(res.Message);
    }

    private async void OnRestorePrivacyDefaultsClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var res = await Task.Run(() => _privacyManager.RestorePrivacyDefaults());
        await RefreshPrivacyAsync();
        await RefreshPerformanceAsync();
        ShowToast(res.Message);
    }

    private void OnReloadHostsClick(object sender, RoutedEventArgs args) => _ = RefreshHostsAsync();

    private async void OnSaveHostsClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        HostsGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, exitEditingMode: true);
        var payload = _hostsItems.Select(x => x.ToEntry()).Concat(_hostsSamples).ToList();
        var res = await Task.Run(() => _privacyManager.SaveHostsWithBackup(payload));
        ShowToast(res.Message);
        if (res.Success) await RefreshHostsAsync();
    }
}
