using System.Windows;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner;

// "Clean my PC", the Undo Center and their entry points on Home.
public partial class ScanWindow
{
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
