using System.Diagnostics;
using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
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
        var root = RepoRoot();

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
        UiText.Lang = "tr";
        try
        {
            foreach (var kind in Enum.GetValues<CleanGroupKind>()) Assert.NotEqual(string.Empty, CleanGroupVm.Texts(kind).Description);
            // Only names of programs may read the same in both languages.
            string[] windows = ["user-temp", "windows-temp", "store-temp", "inet-cache", "crash-dumps", "win-", "wer", "driver-setup", "adobe-media"];
            Assert.All(
                CleanPlaces.Discover().Where(s => windows.Any(w => s.Id.StartsWith(w, StringComparison.Ordinal))),
                s => Assert.NotEqual(s.Name, CleanGroupVm.SourceName(s)));
        }
        finally
        {
            UiText.Lang = "en";
        }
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

    [Fact]
    public void Folder_in_use_is_not_called_a_leftover()
    {
        var used = Directory.CreateDirectory(Path.Combine(_folder, "PortableThing")).FullName;
        File.WriteAllText(Path.Combine(used, "save.dat"), "x");
        var old = Directory.CreateDirectory(Path.Combine(_folder, "ForgottenThing")).FullName;
        File.WriteAllText(Path.Combine(old, "save.dat"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(old, "save.dat"), DateTime.UtcNow.AddDays(-200));

        var found = new OrphanedAppScanner([("LocalAppData", _folder)], []).ScanOrphans();
        Assert.Equal(old, Assert.Single(found).Path);
        Assert.Equal("Example", OrphanedAppScanner.StoreAppName("Example_1.2.0.0_x64__8wekyb3d8bbwe"));
    }

    [Fact]
    public void Driver_list_is_read_whatever_language_Windows_speaks()
    {
        const string text = """
            Microsoft PnP Yardımcı Programı

            Yayımlanan Ad:     oem9.inf
            Özgün Ad:          amdgpio2.inf
            Sağlayıcı Adı:     Advanced Micro Devices, Inc
            Sınıf Adı:         Sistem
            Sınıf GUID:        {4d36e97d-e325-11ce-bfc1-08002be10318}
            Sürücü Sürümü:     03/22/2026 2.2.0.137
            İmzalayan Adı:     Microsoft Windows Hardware Compatibility Publisher
            """;
        var driver = Assert.Single(BsodAndHardwareDiagnostics.ParsePnpUtilEnumDrivers(text));
        Assert.Equal(new ThirdPartyDriverInfo("oem9.inf", "amdgpio2.inf", "Advanced Micro Devices, Inc", "Sistem", "03/22/2026 2.2.0.137",
            "Microsoft Windows Hardware Compatibility Publisher"), driver);
    }

    [Theory]
    [InlineData("20230202000000.000000+000", "2023-02-02")]
    [InlineData("garbage!!", null)]
    [InlineData(null, null)]
    public void Bios_date_is_readable(string? wmi, string? expected) => Assert.Equal(expected, BsodAndHardwareDiagnostics.FormatBiosDate(wmi));

    [Fact]
    public void Crash_events_name_the_program_in_any_language()
    {
        var crash = BsodAndHardwareDiagnostics.ClassifyCrashEvent(1000, "Application Error", DateTimeOffset.UtcNow, "Hatalı uygulama adı",
            ["game.exe", "1.0", "6b1aa3d9", "nvwgf2umx.dll", "32.0", "x", "c0000005"]);
        Assert.Equal("game.exe çöktü (modül: nvwgf2umx.dll).", crash.SummaryTr);
        Assert.Null(crash.BugCheckCode);

        var blue = BsodAndHardwareDiagnostics.ClassifyCrashEvent(41, "Microsoft-Windows-Kernel-Power", DateTimeOffset.UtcNow, "", ["159", "0x3"]);
        Assert.StartsWith("Mavi Ekran 0x0000009F", blue.SummaryTr);
        Assert.StartsWith("Kernel-Power 41", BsodAndHardwareDiagnostics.ClassifyCrashEvent(41, "Microsoft-Windows-Kernel-Power", DateTimeOffset.UtcNow, "", ["0"]).SummaryTr);
    }

    [Fact]
    public async Task A_failed_exclusion_list_does_not_hide_the_Defender_status()
    {
        // The shape of the Defender command: the second part fails on a PC whose Defender is off.
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        async Task<int> Run(string end)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }.Reads(ToolOutput.Utf8);
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", "'a=True'; try { Get-Item C:\\does\\not\\exist -ErrorAction Stop } catch {}" + end }) start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            return process.ExitCode;
        }

        Assert.Equal(0, await Run(" exit 0"));
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "scanner", "QuickScan.Windows.cs"));
        Assert.Contains("} catch {} exit 0", source);
    }

    private static string RepoRoot()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "scanner", "ScanWindow.xaml"))) root = Path.GetDirectoryName(root);
        return root ?? throw new DirectoryNotFoundException("scanner");
    }

    private void Locale(string name, string json)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "_locales", name)).FullName;
        File.WriteAllText(Path.Combine(folder, "messages.json"), json);
    }
}
