using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

/// <summary>Tests that touch WPF or the process-wide UI language run alone, on one shared STA thread.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WpfCollection
{
    public const string Name = "Wpf";
}

internal static class WpfHost
{
    private static readonly Lazy<Dispatcher> Ui = new(Start);

    private static Dispatcher Start()
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    internal static void Run(Action action)
    {
        Exception? captured = null;
        var operation = Ui.Value.InvokeAsync(() =>
        {
            try
            {
                // A plain Application, never App.InitializeComponent(): its StartupUri would open and
                // show the real window as soon as this dispatcher pumps.
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/FOSHEPTIC;component/UI/Theme.xaml", UriKind.Absolute)
                    });
                }
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        Assert.True(operation.Task.Wait(TimeSpan.FromSeconds(30)), "WPF STA test timed out.");
        if (captured is not null) ExceptionDispatchInfo.Capture(captured).Throw();
    }
}

[Collection(WpfCollection.Name)]
public sealed partial class UiAndHeuristicsTests
{
    [GeneratedRegex(@"[ğĞşŞıİ]|\b(Ana Sayfa|Tara|Temizle|Güncellemeler|Güncelle|Üst Çubuk|Açık|Kapalı|Gizle|Yenile|Önbellek|Güvenlik|Sürücü|Bellek|Yerel|Tema Stüdyosu|Kapat)\b")]
    private static partial Regex TurkishText();

    private static void WithWindow(Action<ScanWindow> action) => WpfHost.Run(() =>
    {
        var previous = UiText.Lang;
        var window = new ScanWindow();
        try
        {
            action(window);
        }
        finally
        {
            UiText.Lang = previous;
            window.Close();
        }
    });

    private static T Find<T>(ScanWindow window, string name) where T : class =>
        Assert.IsAssignableFrom<T>(window.FindName(name));

    private static IEnumerable<string> VisibleStrings(DependencyObject root)
    {
        if (root is FrameworkElement element)
        {
            if (element.ToolTip is string tip) yield return tip;
            if (element.ContextMenu is { } menu)
                foreach (var text in VisibleStrings(menu)) yield return text;
        }
        switch (root)
        {
            case TextBlock block: yield return block.Text; break;
            case System.Windows.Documents.Run run: yield return run.Text; break;
            case TextBox { Tag: string placeholder }: yield return placeholder; break;
            case DataGrid grid:
                foreach (var column in grid.Columns)
                    if (column.Header is string header) yield return header;
                break;
            case HeaderedContentControl headered:
                if (headered.Header is string title) yield return title;
                if (headered.Content is string body) yield return body;
                break;
            case HeaderedItemsControl { Header: string menuHeader }: yield return menuHeader; break;
            case ContentControl { Content: string content }: yield return content; break;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var text in VisibleStrings(child))
                yield return text;
    }

    [Theory]
    [InlineData("en")]
    [InlineData("tr")]
    public void Top_bar_identity_fits_beside_the_buttons_at_minimum_width(string lang) => WithWindow(window =>
    {
        UiText.Lang = lang;
        window.ApplyLanguage();
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        for (var pass = 0; pass < 2; pass++)
        {
            root.Measure(new Size(window.MinWidth, window.MinHeight));
            root.Arrange(new Rect(0, 0, window.MinWidth, window.MinHeight));
            root.UpdateLayout();
        }

        var column = Find<ColumnDefinition>(window, "TopBarIdentityColumn");
        var grid = Find<Grid>(window, "TopBarGrid");
        var pill = Find<Border>(window, "HeaderVerdictPill");
        var right = pill.TranslatePoint(new Point(pill.ActualWidth, 0), grid).X;
        Assert.True(right <= column.ActualWidth + 0.5, $"Pill ends at {right}, buttons start at {column.ActualWidth}.");
    });

    [Theory]
    [InlineData("trusted-offline", "Trusted Signature")]
    [InlineData("Trusted Signature", "Trusted Signature")]
    [InlineData("something-else", "Unrecorded")]
    public void Signature_labels_survive_being_labelled_twice(string input, string expected) =>
        Assert.Equal(expected, SmartTriage.SignatureLabel(input));

    [Fact]
    public void English_window_contains_no_Turkish_text_and_Turkish_mode_translates_it_back() => WithWindow(window =>
    {
        UiText.Lang = "en";
        window.ApplyLanguage();
        var leaked = VisibleStrings(window)
            .Where(text => TurkishText().IsMatch(text.Replace("English / Türkçe", string.Empty, StringComparison.Ordinal)))
            .Distinct()
            .ToList();
        Assert.True(leaked.Count == 0, "Turkish text in English mode: " + string.Join(" | ", leaked));

        UiText.Lang = "tr";
        window.ApplyLanguage();
        Assert.Equal("PC HIZLANDIRMA", Find<TextBlock>(window, "LblPcMgrBoostTitle").Text);
        Assert.Equal("⚡ Hızlı Boost (RAM & Önbellek)", Find<Button>(window, "BtnPcMgrBoost").Content);
        Assert.Equal("Tema Stüdyosu", Find<Button>(window, "BtnOverviewOpenTheme").Content);
        Assert.Equal("Mini Oyun HUD", Find<Button>(window, "BtnOverviewToggleHud").Content);
        Assert.Equal("Ana Sayfa", Find<TextBlock>(window, "AttachedDockSectionTitle").Text);
        Assert.Equal("Dosya İnceleyici", Find<RadioButton>(window, "SubSecInspector").Content);
        Assert.Equal("Başlangıç Yöneticisi", Find<RadioButton>(window, "SubCleanStartup").Content);
        Assert.Equal("Tarama Geçmişi", Find<RadioButton>(window, "SubSysHistory").Content);
        Assert.StartsWith("Gelişmiş Tarama", (string)Find<Expander>(window, "ExpOverviewAdvanced").Header);
        var strings = VisibleStrings(window).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in new[]
                 {
                     "BELLEK (RAM)", "İŞLEMCİ (CPU)", "CANLI SİSTEM NABZI & AKILLI BAKIM",
                     "TARAMA ÖZETİ & MASAÜSTÜ KONTROLLERİ", "Güvenlik & Koruma", "Temizlik & Onarım",
                     "Belleği boşaltın ve geçici sistem dosyalarını güvenle temizleyin (oyun önbellekleri korunur)."
                 })
            Assert.Contains(expected, strings);
    });

    [Theory]
    [InlineData("findings", "PanelFindings", "SubSecFindings", "NavSecurityHub")]
    [InlineData("evidence", "PanelEvidence", "SubSecEvidence", "NavSecurityHub")]
    [InlineData("thirdparty", "PanelThirdParty", "SubSecThirdParty", "NavSecurityHub")]
    [InlineData("usb", "PanelUsb", "SubSecUsb", "NavSecurityHub")]
    [InlineData("deepinspect", "PanelDeepInspect", "SubSecDeepInspect", "NavSecurityHub")]
    [InlineData("intel", "PanelIntel", "SubSecIntel", "NavSecurityHub")]
    [InlineData("clean-apps", "PanelProSuite", "SubCleanApps", "NavCleanHub")]
    [InlineData("startup", "PanelStartup", "SubCleanStartup", "NavCleanHub")]
    [InlineData("deeptweaks", "PanelDeepTweaks", "SubCleanTweaks", "NavCleanHub")]
    [InlineData("history", "PanelHistory", "SubSysHistory", "NavSystemHub")]
    public void Every_panel_opens_with_its_pill_and_hub_highlighted(string tag, string panel, string pill, string hub) => WithWindow(window =>
    {
        typeof(ScanWindow).GetMethod("SwitchTab", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [tag]);

        Assert.Equal(Visibility.Visible, Find<FrameworkElement>(window, panel).Visibility);
        Assert.True(Find<RadioButton>(window, pill).IsChecked);
        Assert.Equal(tag, Find<RadioButton>(window, pill).Tag);
        Assert.True(Find<ToggleButton>(window, hub).IsChecked);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)Find<RadioButton>(window, pill).Parent).Visibility);
        Assert.Equal(tag == "clean-apps" ? Visibility.Visible : Visibility.Collapsed,
            Find<FrameworkElement>(window, "CardStorageBloatware").Visibility);
    });

    [Fact]
    public void Pill_rows_wrap_without_clipping_at_the_minimum_window_width() => WithWindow(window =>
    {
        const double available = 960 - 256 - 36; // minimum width - sidebar - content margins
        foreach (var language in new[] { "en", "tr" })
        {
            UiText.Lang = language;
            window.ApplyLanguage();
            foreach (var name in new[] { "SubNavSecurity", "SubNavClean", "SubNavSystem" })
            {
                var row = Find<WrapPanel>(window, name);
                row.Visibility = Visibility.Visible;
                row.Measure(new Size(available, double.PositiveInfinity));
                row.Arrange(new Rect(0, 0, available, row.DesiredSize.Height));
                foreach (var pill in row.Children.OfType<RadioButton>())
                {
                    var slot = LayoutInformation.GetLayoutSlot(pill);
                    Assert.True(slot.Right <= available + 0.5 && slot.Width + 0.5 >= pill.DesiredSize.Width,
                        $"{language} {name}/{pill.Name} is clipped: {slot}");
                }
            }
        }
    });

    [Fact]
    public void Verdicts_and_scan_stages_follow_the_ui_language() => WpfHost.Run(() =>
    {
        var previous = UiText.Lang;
        try
        {
            UiText.Lang = "tr";
            Assert.Equal("İşlem Gerekli", ShellHelpers.GetVerdictVisual("action").Label);
            Assert.Equal("İnceleme Gerekli", ShellHelpers.GetVerdictVisual("review_required").Label);
            Assert.Equal("İnceleme Önerilir", ShellHelpers.LocalizeVerdictTitle("Review Recommended"));
            Assert.Equal("Program ve modül bütünlüğü doğrulanıyor", ScanRunner.LocalizeStage("Verifying binary & module integrity"));
            UiText.Lang = "en";
            Assert.Equal("Action Needed", ShellHelpers.GetVerdictVisual("action").Label);
            Assert.Equal("Verifying binary & module integrity", ScanRunner.LocalizeStage("Verifying binary & module integrity"));
        }
        finally
        {
            UiText.Lang = previous;
        }
    });

    [Theory]
    [InlineData(true, WindowState.Normal, true, true)]
    [InlineData(true, WindowState.Maximized, true, true)]
    [InlineData(false, WindowState.Normal, true, false)]
    [InlineData(true, WindowState.Minimized, true, false)]
    [InlineData(true, WindowState.Normal, false, false)]
    public void Live_sampling_resumes_only_for_a_visible_live_panel(bool visible, WindowState state, bool studio, bool expected)
    {
        const Visibility on = Visibility.Visible, off = Visibility.Collapsed;
        foreach (var (overview, health, fan) in new[] { (on, off, off), (off, on, off), (off, off, on) })
            Assert.Equal(expected, ScanWindow.ShouldSampleLive(visible, state, studio, overview, health, fan));
        Assert.False(ScanWindow.ShouldSampleLive(visible, state, studio, off, off, off));
    }

    private static bool Hovered(DockEdge edge, double x, double y, bool revealed = false)
    {
        var bounds = edge switch
        {
            DockEdge.Top => new Rect(260, 0, 760, 40),
            DockEdge.Bottom => new Rect(260, 680, 760, 40),
            DockEdge.Left => new Rect(0, 160, 60, 400),
            _ => new Rect(1220, 160, 60, 400)
        };
        return CommandDockWindow.IsDockHovered(edge, new Point(x, y), revealed, bounds, 1280, 720);
    }

    [Fact]
    public void Dock_ignores_a_cursor_on_a_monitor_above_or_left_of_the_primary_screen()
    {
        Assert.True(Hovered(DockEdge.Top, 640, 0));
        Assert.False(Hovered(DockEdge.Top, 640, -500));
        Assert.False(Hovered(DockEdge.Top, 640, -1, revealed: true));
        Assert.True(Hovered(DockEdge.Left, 0, 360));
        Assert.False(Hovered(DockEdge.Left, -800, 360));
        Assert.False(Hovered(DockEdge.Left, -1, 360, revealed: true));
        Assert.False(Hovered(DockEdge.Right, 1280, 360));
        Assert.False(Hovered(DockEdge.Bottom, 640, 720));
    }

    [Fact]
    public void Dock_hit_test_works_in_dips_at_150_percent_scaling()
    {
        // A 1920x1080 screen at 150% is 1280x720 DIP; physical pixels are divided by 1.5 first.
        Assert.True(Hovered(DockEdge.Bottom, 960 / 1.5, 1079 / 1.5));
        Assert.True(Hovered(DockEdge.Right, 1919 / 1.5, 540 / 1.5));
        Assert.False(Hovered(DockEdge.Bottom, 960 / 1.5, 900 / 1.5));
        // Without the transform the same physical cursor would fall outside the screen.
        Assert.False(Hovered(DockEdge.Right, 1919, 540));
    }

    private static byte[] Pe(params string[] tokens)
    {
        var data = new byte[0x1000];
        data[0] = (byte)'M';
        data[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0x3C, 4), 0x80);
        data[0x80] = (byte)'P';
        data[0x81] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x86, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x94, 2), 0xF0);
        var offset = 0x400;
        foreach (var token in tokens)
            offset += Encoding.ASCII.GetBytes(token + " ", data.AsSpan(offset));
        return data;
    }

    [Theory]
    [InlineData("ImGui", "D3D11CreateDeviceAndSwapChain")]
    [InlineData("ImGui", "Direct3DCreate9")]
    [InlineData("ImGui", "D3D11CreateDeviceAndSwapChain", "Direct3DCreate9")]
    public void Ordinary_gui_and_graphics_apps_are_not_flagged(params string[] tokens)
    {
        Assert.False(FileHeuristics.InspectPeBytes(Pe(tokens)).IsHeuristicMatch);
        Assert.False(FileHeuristics.HasDirectIndicatorString(Pe(tokens), out _));
    }

    [Theory]
    [InlineData("ImGui", "CreateRemoteThread")]
    [InlineData("ImGui", "D3D11CreateDeviceAndSwapChain", "Aimbot")]
    [InlineData("VirtualAllocEx", "NtCreateThreadEx")]
    [InlineData("Direct3DCreate9", "BoxESP")]
    public void An_injection_or_cheat_token_still_triggers_the_heuristic(params string[] tokens)
    {
        Assert.True(FileHeuristics.InspectPeBytes(Pe(tokens)).IsHeuristicMatch);
        Assert.True(FileHeuristics.HasDirectIndicatorString(Pe(tokens), out var rule));
        Assert.Contains(" - ", rule);
    }

    [Fact]
    public void Ioc_folder_listing_skips_denied_subfolders_and_reports_the_cap()
    {
        var root = Directory.CreateTempSubdirectory("fosheptic-ioc-").FullName;
        var denied = Directory.CreateDirectory(Path.Combine(root, "denied"));
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        try
        {
            for (var i = 0; i < 5; i++) File.WriteAllText(Path.Combine(root, $"{i}.txt"), "x");
            var security = denied.GetAccessControl();
            security.AddAccessRule(rule);
            denied.SetAccessControl(security);

            var all = OfflineIocScanner.CollectFolderTargets(root);
            Assert.Equal(5, all.Files.Count);
            Assert.False(all.CapReached);

            var exact = OfflineIocScanner.CollectFolderTargets(root, cap: 5);
            Assert.False(exact.CapReached);

            var capped = OfflineIocScanner.CollectFolderTargets(root, cap: 3);
            Assert.Equal(3, capped.Files.Count);
            Assert.True(capped.CapReached);
        }
        finally
        {
            var security = denied.GetAccessControl();
            security.RemoveAccessRule(rule);
            denied.SetAccessControl(security);
            Directory.Delete(root, recursive: true);
        }
    }
}
