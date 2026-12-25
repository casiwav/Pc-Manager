using System.Diagnostics;
using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

/// <summary>Mistakes that only showed when the tools read a real, Turkish Windows.</summary>
[Collection(WpfCollection.Name)]
public sealed class RealPcOutputTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fosh-out-").FullName;
    private readonly string _lang = UiText.Lang;

    public void Dispose()
    {
        UiText.Lang = _lang;
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void Every_tool_that_is_read_says_which_encoding_it_writes()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "scanner", "ScanWindow.xaml"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "scanner"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\") || file.Contains(@"\bin\")) continue;
            var text = File.ReadAllText(file);
            Assert.True(Count(text, "RedirectStandardOutput = true") <= Count(text, "StandardOutputEncoding = "), file);
        }

        static int Count(string text, string part) => text.Split(part).Length - 1;
    }

    [Fact]
    public async Task PowerShell_output_keeps_Turkish_letters()
    {
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }
            .Reads(ToolOutput.Utf8);
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", ToolOutput.PowerShellUtf8 + "-join ([char[]](0x131,0x15F,0x11F,0x130))" })
            start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var text = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Equal("ışğİ", text.Trim());
    }

    [Fact]
    public void Extension_name_comes_from_its_language_file()
    {
        Locale("en", """{ "appname": { "message": "Tab Keeper" } }""");
        Locale("tr", """{ "appName": { "message": "Sekme Bekçisi" }, }""");
        const string manifest = """{ "name": "__MSG_appName__", "version": "1.2", "default_locale": "en" }""";

        UiText.Lang = "tr";
        Assert.Equal("Sekme Bekçisi", PrivacyAndBrowserAuditService.ParseExtensionManifest("Chrome", "abc", _folder, manifest).Name);
        UiText.Lang = "en";
        Assert.Equal("Tab Keeper", PrivacyAndBrowserAuditService.ParseExtensionManifest("Chrome", "abc", _folder, manifest).Name);
    }

    [Theory]
    [InlineData("""{ "name": "__MSG_missing__", "default_locale": "en" }""", "abc")]
    [InlineData("""{ "name": "__MSG_x__", "default_locale": "..\\..\\secret" }""", "abc")]
    [InlineData("""{ "name": "Plain name" }""", "Plain name")]
    [InlineData("""{ "name": "" }""", "abc")]
    public void Extension_without_a_readable_name_shows_its_id(string manifest, string expected)
    {
        Locale("en", """{ "other": { "message": "Nope" } }""");
        Assert.Equal(expected, PrivacyAndBrowserAuditService.ParseExtensionManifest("Chrome", "abc", _folder, manifest).Name);
    }

    [Fact]
    public void Adapters_without_an_address_are_not_offered()
    {
        Assert.DoesNotContain(new NetworkAndDnsTool().GetActiveAdapters(), a => a.InterfaceName.EndsWith("-0000", StringComparison.Ordinal));
    }

    [Fact]
    public void Everything_that_can_be_cleaned_has_a_Turkish_name()
    {
        var names = new DeepSystemCleanerAndRepair().DiscoverTargets().SelectMany(t => new[] { t.Name, t.Category })
            .Concat(new AppCacheCleaner().DiscoverTargets().Select(t => t.Category))
            .Concat(new PerformanceOptimizer().PreviewCaches().SelectMany(c => new[] { c.Label, c.Description }));
        Assert.Empty(names.Where(n => !CleanNames.Knows(n)).Distinct());

        UiText.Lang = "tr";
        Assert.Equal("Windows Update indirmeleri", CleanNames.Show("Windows Update Download Cache"));
        UiText.Lang = "en";
        Assert.Equal("Windows Update Download Cache", CleanNames.Show("Windows Update Download Cache"));
    }

    [Theory]
    [InlineData(0, "Bilinmiyor")]
    [InlineData(92832.2, "Bilinmiyor")]
    [InlineData(512, "En çok 512 MB")]
    public void Update_size_is_only_shown_when_it_means_something(double mb, string expected)
    {
        UiText.Lang = "tr";
        Assert.Equal(expected, new PendingWindowsUpdateEntry("KB", "KB1", mb, false).SizeText.Replace(".0", "").Replace(",0", ""));
    }

    [Fact]
    public void Driver_updates_are_named_as_drivers()
    {
        UiText.Lang = "tr";
        PendingWindowsUpdateEntry update = new("Windows", "KB1", 1, false), driver = new("Realtek", "", 0, false, IsDriver: true);
        Assert.Equal("Sürücü: Realtek", driver.DisplayTitle);
        Assert.Equal("Bekleyen Windows güncellemesi: 2 (1 sürücü).", DriverAndWindowsUpdateService.Summarize([update, driver]));
        Assert.Equal("Bekleyen Windows güncellemesi: 1.", DriverAndWindowsUpdateService.Summarize([update]));
    }

    private void Locale(string name, string json)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "_locales", name)).FullName;
        File.WriteAllText(Path.Combine(folder, "messages.json"), json);
    }
}
