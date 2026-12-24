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
    }

    private void ApplyGuidedLanguage()
    {
        TxtPcMgrBoostSubtitle.Text = GuidedClean.LastCleanText();
        BtnHomeClean.Content = UiText.Pick("PC'mi Temizle", "Clean My PC");
        BtnPcMgrBoost.Content = UiText.Pick("RAM'i boşalt", "Free Up RAM");
        BtnOverviewUndo.Content = UiText.Pick("Geri Al Merkezi", "Undo Center");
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

    private void OnHomeUndoClick(object sender, RoutedEventArgs args) => SwitchTab("undo");

    // The tool pages cache what they read, so they read it again the next time they open.
    private void ReloadToolsAfterUndo()
    {
        _perfLoaded = false;
        _privacyLoaded = false;
        _deepTweaksLoaded = false;
        _startupLoaded = false;
    }
}
