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
        "findings" or "evidence" or "thirdparty" or "usb" or "securitycenter" or "pro-guard" or "pro-privacy"
            or "anticheat" or "inspector" or "deepinspect" or "intel" => "sechub",
        "clean-guided" or "undo" or "clean-repair" or "clean-disk" or "clean-apps" or "clean-unlock" or "performance" or "startup"
            or "deeptweaks" => "cleanhub",
        "updateshub" => "updateshub",
        "health" or "fancontrol" or "pro-net" or "pro-boot" or "netgamediag" or "diff" or "history" => "syshub",
        "themestudio" => "themestudio",
        _ => null
    };

    private void SyncNavigation(string tag)
    {
        var hub = HubForTab(tag);
        SubNavSecurity.Visibility = hub == "sechub" ? Visibility.Visible : Visibility.Collapsed;
        SubNavClean.Visibility = hub == "cleanhub" ? Visibility.Visible : Visibility.Collapsed;
        SubNavUpdates.Visibility = hub == "updateshub" ? Visibility.Visible : Visibility.Collapsed;
        SubNavSystem.Visibility = hub == "syshub" ? Visibility.Visible : Visibility.Collapsed;

        ToggleButton? hubButton = hub switch
        {
            "overview" => NavOverview,
            "sechub" => NavSecurityHub,
            "cleanhub" => NavCleanHub,
            "updateshub" => NavUpdatesHub,
            "syshub" => NavSystemHub,
            "themestudio" => NavThemeStudio,
            _ => null
        };
        var pill = new[] { SubNavSecurity, SubNavClean, SubNavSystem }
            .SelectMany(panel => panel.Children.OfType<RadioButton>())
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
    }
}
