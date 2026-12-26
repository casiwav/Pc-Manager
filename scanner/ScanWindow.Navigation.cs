using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Fosheptic.Scanner;

public partial class ScanWindow
{
    // Set while the sidebar and pill states are being mirrored from code, so their Checked
    // handlers do not navigate again.
    private bool _syncingNavigation;

    /// <summary>The sidebar hub that owns a tab, or null for an unknown tag.</summary>
    internal static string? HubForTab(string tag) => tag switch
    {
        "overview" => "overview",
        "findings" or "report" or "securitycenter" or "pro-guard" or "pro-privacy" or "inspector" => "sechub",
        "clean-guided" or "clean-disk" or "clean-apps" or "clean-cache" or "clean-unlock" or "undo" => "cleanhub",
        "performance" or "startup" or "fancontrol" => "speedhub",
        "health" or "pro-net" or "pro-boot" or "clean-repair" => "syshub",
        "updateshub" => "updateshub",
        "evidence" or "thirdparty" or "usb" or "anticheat" or "deepinspect" or "deeptweaks" or "netgamediag" or "history" or "diff"
            or "intel" => "experthub",
        "settings" or "themestudio" => "settings",
        _ => null
    };

    private readonly HashSet<string> _filled = [];

    /// <summary>A page that is only a list has its list when it opens. Nobody should have to press "load".</summary>
    private void FillPage(string tag)
    {
        var load = tag switch
        {
            "clean-apps" => BtnLoadInstalledApps,
            "pro-privacy" => BtnRefreshCamMic,
            "updateshub" => BtnScanDriversUpd,
            _ => null
        };
        if (load is { IsEnabled: true } && IsLoaded && _filled.Add(tag))
            load.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, load));
    }

    private void SyncNavigation(string tag)
    {
        var hub = HubForTab(tag);
        foreach (var (name, bar) in TabBars)
            bar.Visibility = hub == name ? Visibility.Visible : Visibility.Collapsed;
        // The church stands behind Home; the other pages are for reading.
        BackdropDim.Opacity = hub == "overview" ? 0 : 0.66;
        SizeBackdrop(hub == "overview" ? Home.HeroScale : 1);

        ToggleButton? hubButton = hub switch
        {
            "overview" => NavOverview,
            "sechub" => NavSecurityHub,
            "cleanhub" => NavCleanHub,
            "speedhub" => NavSpeedHub,
            "syshub" => NavSystemHub,
            "updateshub" => NavUpdatesHub,
            "experthub" => NavExpertHub,
            "settings" => NavThemeStudio,
            _ => null
        };
        var pill = Tabs()
            .FirstOrDefault(button => string.Equals(button.Tag as string, tag, StringComparison.Ordinal));

        _syncingNavigation = true;
        try
        {
            if (hubButton is not null) hubButton.IsChecked = true;
            if (pill is not null) pill.IsChecked = true;
        }
        finally
        {
            _syncingNavigation = false;
        }
        ShowPagesForView();
    }

    /// <summary>The row of tabs of every hub that has one, by the tag of the hub.</summary>
    private (string Hub, WrapPanel Bar)[] TabBars =>
    [
        ("sechub", SubNavSecurity), ("cleanhub", SubNavClean), ("speedhub", SubNavSpeed), ("syshub", SubNavSystem),
        ("updateshub", SubNavUpdates), ("experthub", SubNavExpert), ("settings", SubNavSettings)
    ];

    /// <summary>The tabs that are pages of their own. The ones on Updates only move around on one page.</summary>
    private IEnumerable<RadioButton> Tabs() =>
        TabBars.Where(t => t.Hub != "updateshub").SelectMany(t => t.Bar.Children.OfType<RadioButton>());

    private bool _simpleView;

    /// <summary>The simple view leaves the expert tools out of the menu, except while one of them is open.</summary>
    private void ShowPagesForView() =>
        NavExpertHub.Visibility = _simpleView && NavExpertHub.IsChecked != true ? Visibility.Collapsed : Visibility.Visible;

    internal void SetSimpleView(bool simple)
    {
        _simpleView = simple;
        ChkSimpleView.IsChecked = simple;
        ShowPagesForView();
    }

    private void OnSimpleViewChanged(object sender, RoutedEventArgs args)
    {
        var chosen = ChkSimpleView.IsChecked == true;
        if (chosen == _simpleView) return;
        _settings.Update(s => s with { SimpleView = chosen });
        SetSimpleView(chosen);
    }
}
