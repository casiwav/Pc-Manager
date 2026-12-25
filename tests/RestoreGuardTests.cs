using System.Diagnostics;
using System.Text.Json;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class RestoreGuardTests : IDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("fosheptic-restore-");
    private string Root => _folder.FullName;

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Files_go_back_only_to_local_places_outside_windows()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(RestoreGuard.IsSafeFileTarget(Path.Combine(Root, "new", "tool.exe")));
        Assert.False(RestoreGuard.IsSafeFileTarget(Path.Combine(windows, "System32", "new.dll")));
        Assert.False(RestoreGuard.IsSafeFileTarget(Path.Combine(windows, "new.dll")));
        Assert.False(RestoreGuard.IsSafeFileTarget(Path.Combine(Root, "..", "..", "..", "..", "..", "..", "..", "..", "Windows", "new.dll")));
        Assert.False(RestoreGuard.IsSafeFileTarget(@"\\server\share\tool.exe"));
        Assert.False(RestoreGuard.IsSafeFileTarget("tool.exe"));
        Assert.False(RestoreGuard.IsSafeFileTarget(null));
    }

    [Fact]
    public void A_folder_link_cannot_lead_a_restore_into_windows()
    {
        var target = Path.Combine(Root, "target");
        Directory.CreateDirectory(target);
        Assert.True(AllowedThroughLinkTo(target));
        Assert.False(AllowedThroughLinkTo(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));

        bool AllowedThroughLinkTo(string folder)
        {
            var link = MakeJunction("link", folder);
            try { return RestoreGuard.IsSafeFileTarget(Path.Combine(link, "tool.exe")); }
            finally { Directory.Delete(link); }
        }
    }

    [Fact]
    public void A_quarantined_file_from_the_windows_folder_goes_to_the_desktop()
    {
        var desktop = Path.Combine(Root, "desktop");
        var vault = new DefenderAndQuarantineService(Path.Combine(Root, "vault")) { FallbackRestoreFolder = desktop };
        var original = Path.Combine(Root, "odd-tool.exe");
        File.WriteAllText(original, "content");
        var entry = vault.QuarantineFile(original).Entry!;

        var inWindows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "odd-tool.exe");
        File.WriteAllText(vault.ManifestPath, File.ReadAllText(vault.ManifestPath)
            .Replace(JsonEncodedText.Encode(original).ToString(), JsonEncodedText.Encode(inWindows).ToString(), StringComparison.Ordinal));
        Assert.Equal(inWindows, Assert.Single(vault.ListQuarantined()).OriginalPath);

        var shown = Assert.Single(UndoCenterService.FromQuarantine(vault)).Detail;
        Assert.Contains(Path.Combine(desktop, "odd-tool.exe"), shown, StringComparison.Ordinal);
        Assert.DoesNotContain(inWindows, shown, StringComparison.Ordinal);

        Assert.True(vault.RestoreFile(entry.Id).Success);
        Assert.Equal("content", File.ReadAllText(Path.Combine(desktop, "odd-tool.exe")));
        Assert.False(File.Exists(inWindows));
    }

    [Theory]
    [InlineData("vault", "windows")]
    [InlineData("elsewhere", "root")]
    public void An_edited_remnant_record_moves_nothing(string from, string to)
    {
        var vault = Directory.CreateDirectory(Path.Combine(Root, "vault")).FullName;
        Directory.CreateDirectory(Path.Combine(Root, "elsewhere"));
        var source = Path.Combine(Root, from, "abc_dxgi.dll.quar");
        File.WriteAllText(source, "x");
        var target = to == "windows"
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), $"fosheptic-{Guid.NewGuid():N}", "dxgi.dll")
            : Path.Combine(Root, "dxgi.dll");
        var log = Path.Combine(Root, "log.json");
        File.WriteAllText(log, JsonSerializer.Serialize(new[]
        {
            new RemnantRollbackEntry("abc", DateTimeOffset.UtcNow, RemnantRemovalMode.Quarantine, target, source, "", "test", false)
        }, Web));

        Assert.NotEmpty(CheatRemnantCleaner.LoadRollbackLog(log));
        Assert.False(CheatRemnantCleaner.RestoreQuarantinedRemnant("abc", log, vault).Success);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(target));
    }

    private string MakeJunction(string name, string target)
    {
        var link = Path.Combine(Root, name);
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.WaitForExit(10_000);
        Assert.True(Directory.Exists(link));
        return link;
    }
}
