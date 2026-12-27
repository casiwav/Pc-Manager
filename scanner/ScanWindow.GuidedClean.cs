using System.Windows;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner;

// "Clean my PC", the Undo Center and their entry points on Home.
public partial class ScanWindow
{
    private readonly GuidedCleanService _cleaner = new();
    private bool _cachesRead;

    private IReadOnlyList<CacheRowVm> CacheRows => CacheGrid.ItemsSource as IReadOnlyList<CacheRowVm> ?? [];

    private async Task RefreshCachesAsync()
    {
        _cachesRead = true;
        var cfg = _settings.Load();
        SyncCacheProtectionUi(cfg);
        CacheTotalText.Say("Klasörler ölçülüyor…", "Measuring folders…");
        ShowCaches(await Task.Run(() => _cleaner.Preview(cfg.ProtectGameShaderCaches, cfg.ExcludedCacheEntries)));
    }

    internal void ShowCaches(IReadOnlyList<CleanGroupPreview> groups)
    {
        var rows = groups.SelectMany(g => g.Sources.Select(s => new CacheRowVm(s, g))).OrderByDescending(r => r.Bytes).ToList();
        CacheGrid.ItemsSource = rows;
        var free = rows.Where(r => r.CanSelect).Sum(r => r.Bytes);
        var rest = rows.Sum(r => r.Bytes) - free;
        CacheTotalText.Say(
            $"{rows.Count} yerde {ShellHelpers.FormatBytes(free)} temizlenebilir" + (rest > 0 ? $", {ShellHelpers.FormatBytes(rest)} açık programlarda ya da korumada." : "."),
            $"{ShellHelpers.FormatBytes(free)} can be cleaned in {rows.Count} places" + (rest > 0 ? $"; {ShellHelpers.FormatBytes(rest)} belongs to open programs or is protected." : "."));
    }

    private async void OnScanCachesClick(object sender, RoutedEventArgs args)
    {
        using var busy = BusyButton.Hold(sender);
        if (busy is not null) await RefreshCachesAsync();
    }

    private void OnSelectAllCachesClick(object sender, RoutedEventArgs args)
    {
        var all = CacheRows.Any(r => r.CanSelect && !r.IsSelected);
        foreach (var row in CacheRows) row.IsSelected = all;
        CacheGrid.Items.Refresh();
    }

    private async void OnCleanCachesClick(object sender, RoutedEventArgs args)
    {
        var chosen = CacheRows.Where(r => r.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            ShowToast(UiText.Pick("Önce temizlenecek önbellekleri işaretleyin.", "Tick the caches to clean first."));
            return;
        }
        if (chosen.Any(r => r.Kind == CleanGroupKind.SetupLeftovers) && MessageBox.Show(
                this,
                UiText.Pick(
                    "Eski kurulum dosyaları kalıcı olarak silinir. Windows.old seçiliyse önceki Windows sürümüne dönülemez ve içindeki eski dosyalarınız da gider. Devam edilsin mi?",
                    "Old setup files are deleted for good. If Windows.old is ticked, you cannot go back to the previous Windows, and your old files in it are lost. Continue?"),
                "Fosheptic", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        using var busy = BusyButton.Hold(sender);
        if (busy is null) return;
        var cfg = _settings.Load();
        CacheTotalText.Say("Seçtikleriniz temizleniyor…", "Cleaning your selection…");
        var paths = chosen.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kinds = chosen.Select(r => r.Kind).Distinct().ToList();
        var result = await Task.Run(() => _cleaner.Clean(kinds, cfg.ProtectGameShaderCaches, cfg.ExcludedCacheEntries, onlyPaths: paths));
        await RefreshCachesAsync();
        var message = UiText.Pick(
            $"{ShellHelpers.FormatBytes(result.FreedBytes)} açıldı, {UiText.Count(result.DeletedFiles)} dosya silindi." +
            (result.SkippedFiles > 0 ? $" {UiText.Count(result.SkippedFiles)} dosya kullanımda olduğu için kaldı." : ""),
            $"Freed {ShellHelpers.FormatBytes(result.FreedBytes)}, {UiText.Count(result.DeletedFiles)} files deleted." +
            (result.SkippedFiles > 0 ? $" {UiText.Count(result.SkippedFiles)} files stayed because they are in use." : ""));
        CacheTotalText.Text = message;
        ShowToast(message);
    }

    private void InitializeGuidedPanels()
    {
        GuidedClean.ReadRules = () =>
        {
            var cfg = _settings.Load();
            return (cfg.ProtectGameShaderCaches, cfg.ExcludedCacheEntries);
        };
        GuidedClean.Cleaned += (_, _) => ApplyGuidedLanguage();
        UndoCenter.Changed += (_, _) => ReloadToolsAfterUndo();
        Home.Asked += OnHomeAsked;
        PanelOverview.SizeChanged += (_, args) => Home.Fit(args.NewSize.Height);
        Home.HeroSized += SizeBackdrop;
        // The details of a row never take more than two fifths of the page.
        PanelFindings.SizeChanged += (_, args) => FindingDetailCard.MaxHeight = Math.Clamp(args.NewSize.Height * .4, 130, 260);
        PanelEvidence.SizeChanged += (_, args) => EvidenceDetailCard.MaxHeight = Math.Clamp(args.NewSize.Height * .4, 130, 260);
    }

    private void ApplyGuidedLanguage()
    {
        var last = GuidedClean.LastClean;
        Home.Learn(f => f with { LastClean = last });
        SubCleanGuided.Content = UiText.Pick("PC'mi Temizle", "Clean My PC");
        SubCleanUndo.Content = UiText.Pick("Geri Al Merkezi", "Undo Center");
    }

    private void OnHomeCleanClick(object sender, RoutedEventArgs args)
    {
        SwitchTab("clean-guided");
        // The scan only reads, so one click on Home goes straight to the preview.
        if (GuidedClean.State is not (GuidedCleanState.Ready or GuidedCleanState.ConfirmBin))
            _ = GuidedClean.ScanAsync();
    }

    private void SizeBackdrop(double scale)
    {
        Backdrop.Width = 1360 * scale;
        Backdrop.Height = 765 * scale;
        Backdrop.Margin = new Thickness(0, -150 * scale, -440 * scale - 10, 0);
    }

    private void OnHomeAsked(string what)
    {
        switch (what)
        {
            case "scan": OnRequestRescanClick(this, new RoutedEventArgs()); break;
            case "clean": OnHomeCleanClick(this, new RoutedEventArgs()); break;
            case "ram": OnPcManagerBoostClick(this, new RoutedEventArgs()); break;
            case "update": OnOpenUpdateModalClick(this, new RoutedEventArgs()); break;
            default: SwitchTab(what); break;
        }
    }

    // The tool pages cache what they read, so they read it again the next time they open.
    private void ReloadToolsAfterUndo()
    {
        _perfLoaded = false;
        _cachesRead = false;
        _privacyLoaded = false;
        _deepTweaksLoaded = false;
        _startupLoaded = false;
    }
}
