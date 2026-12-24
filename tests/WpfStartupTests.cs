using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class WpfStartupTests
{
    [Fact]
    public void Globalization_supports_en_culture_required_by_wpf_font_cache()
    {
        var en = CultureInfo.GetCultureInfo("en");
        Assert.Equal("en", en.TwoLetterISOLanguageName);
    }

    [Fact]
    public void App_theme_and_ScanWindow_instantiate_cleanly_on_sta_thread_with_studio_defaults()
    {
        if (!OperatingSystem.IsWindows()) return;

        var themeResourceCount = 0;
        var showInTaskbar = false;
        var resizeMode = ResizeMode.NoResize;
        var windowState = WindowState.Minimized;
        var width = 0.0;
        var height = 0.0;

        WpfHost.Run(() =>
        {
            var themeUri = new Uri("pack://application:,,,/FOSHEPTIC;component/UI/Theme.xaml", UriKind.Absolute);
            var theme = new ResourceDictionary { Source = themeUri };
            themeResourceCount = theme.Count;

            var window = new ScanWindow();
            showInTaskbar = window.ShowInTaskbar;
            resizeMode = window.ResizeMode;
            windowState = window.WindowState;
            width = window.Width;
            height = window.Height;

            // Verify EN -> TR -> EN language toggle switches key WPF labels, buttons & DataGrid headers cleanly
            UiText.IsTurkish = false;
            window.ApplyLanguage();
            Assert.Equal("Run Scan", ((Button)window.FindName("RescanButton")!).Content);
            Assert.Equal("SCAN & RESULTS", ((TextBlock)window.FindName("LblCatScanResults")!).Text);
            Assert.Equal("SEVERITY", ((DataGrid)window.FindName("FindingsGrid")!).Columns[0].Header);

            UiText.IsTurkish = true;
            window.ApplyLanguage();
            Assert.Equal("Tarama Yap", ((Button)window.FindName("RescanButton")!).Content);
            Assert.Equal("TARAMA & SONUÇLAR", ((TextBlock)window.FindName("LblCatScanResults")!).Text);
            Assert.Equal("SEVİYE", ((DataGrid)window.FindName("FindingsGrid")!).Columns[0].Header);

            UiText.IsTurkish = false;
            window.ApplyLanguage();
            Assert.Equal("Run Scan", ((Button)window.FindName("RescanButton")!).Content);
            Assert.Equal("SCAN & RESULTS", ((TextBlock)window.FindName("LblCatScanResults")!).Text);
            Assert.Equal("SEVERITY", ((DataGrid)window.FindName("FindingsGrid")!).Columns[0].Header);

            window.Close();
        });

        Assert.True(themeResourceCount > 10, $"Expected Theme.xaml to load resources, got {themeResourceCount}.");
        Assert.True(showInTaskbar);
        Assert.Equal(ResizeMode.CanResize, resizeMode);
        Assert.NotEqual(WindowState.Minimized, windowState);
        Assert.True(width >= 640, $"Unexpected initial width: {width}");
        Assert.True(height >= 400, $"Unexpected initial height: {height}");
    }
}
