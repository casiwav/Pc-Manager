using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class CleanerSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "FoshepticSafety-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Dir(params string[] parts) =>
        Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    private AppUninstallerAndLeftoverService Leftovers(params InstalledProgramEntry[] installed) => new(
        roamingAppDataOverride: Dir("Roaming"),
        localAppDataOverride: Dir("Local"),
        programDataOverride: Dir("ProgramData"),
        recycleMoverOverride: p => new FindingCleanResult(true, "Moved", p),
        installedProgramsOverride: () => installed);

    private static InstalledProgramEntry Program(string name, string location) =>
        new(name, "", "", location, "uninstall.exe", 0);

    [Fact]
    public void Leftovers_match_exact_product_folders_and_never_a_vendor_root()
    {
        var chrome = Dir("Local", "Google", "Chrome");
        var drive = Dir("Local", "Google", "Drive");
        Dir("Local", "Google Drive Backup Of Mine");

        var found = Leftovers().ScanProgramLeftovers("Google Drive").Select(l => l.Path).ToList();

        Assert.Equal([drive], found);
        Assert.DoesNotContain(chrome, found);
    }

    [Fact]
    public void Leftovers_do_not_use_first_word_substring_or_generic_install_leaf()
    {
        Dir("Local", "DiscordBotProject");
        Dir("Roaming", "Application");
        var exact = Dir("Roaming", "Discord");
        var perUser = Dir("Local", "Programs", "Discord");

        var found = Leftovers()
            .ScanProgramLeftovers("Discord 1.0.9", Path.Combine(_root, "missing", "Application"))
            .Select(l => l.Path)
            .ToList();

        Assert.Equal([exact, perUser], found.Order(StringComparer.OrdinalIgnoreCase).Reverse());
    }

    [Theory]
    [InlineData("Discord 1.0.9", "Discord")]
    [InlineData("7-Zip 24.08 (x64)", "7-Zip")]
    [InlineData("Mozilla Firefox (x64 en-US)", "Mozilla Firefox")]
    [InlineData("Microsoft Visual Studio Code (User)", "Microsoft Visual Studio Code")]
    [InlineData("Windows 10 Helper", "Windows 10 Helper")]
    public void StripVersionSuffix_removes_only_trailing_version_and_arch(string input, string expected) =>
        Assert.Equal(expected, AppUninstallerAndLeftoverService.StripVersionSuffix(input));

    [Fact]
    public void Leftovers_skip_folders_used_by_another_installed_program()
    {
        var shared = Dir("Local", "Acme Suite");
        var other = Dir("Local", "Acme Suite", "Editor");
        var own = Dir("Roaming", "Acme Suite");

        var found = Leftovers(Program("Acme Editor", other))
            .ScanProgramLeftovers("Acme Suite", shared)
            .Select(l => l.Path)
            .ToList();

        Assert.Equal([own], found);
    }

    [Fact]
    public void Clean_confirmation_lists_every_full_path()
    {
        var text = AppUninstallerAndLeftoverService.BuildCleanConfirmation([@"C:\a\one", @"C:\b\two"]);
        Assert.Contains(@"C:\a\one", text);
        Assert.Contains(@"C:\b\two", text);
    }

    [Theory]
    [InlineData(DriveType.Removable, false, false, null, 1L)]
    [InlineData(DriveType.Network, false, false, null, 1L)]
    [InlineData(DriveType.Fixed, true, false, null, 1L)]
    [InlineData(DriveType.Fixed, false, true, null, 1L)]
    [InlineData(DriveType.Fixed, false, false, 100L, 101L)]
    public void Recycle_is_refused_when_Windows_would_delete_permanently(
        DriveType type, bool policy, bool nuke, long? capacity, long size)
    {
        var shellCalls = 0;
        var file = Path.Combine(_root, "keep.bin");
        File.WriteAllBytes(file, new byte[size]);

        var outcome = SafeRecycleBin.Move(
            file,
            _ => new RecycleBinVolumeState(type, policy, nuke, capacity),
            (_, _) => { shellCalls++; return (0, false); },
            (_, _) => true);

        Assert.False(outcome.Success);
        Assert.Equal(0, shellCalls);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Recycle_reports_failure_on_abort_and_on_unverified_delete()
    {
        var file = Path.Combine(_root, "gone.txt");
        File.WriteAllText(file, "x");
        Func<string, RecycleBinVolumeState?> ok = _ => new(DriveType.Fixed, false, false, null);
        ushort seenFlags = 0;

        var aborted = SafeRecycleBin.Move(file, ok, (_, flags) => { seenFlags = flags; return (0, true); }, (_, _) => true);
        Assert.False(aborted.Success);
        Assert.NotEqual(0, seenFlags & 0x4000);

        var destroyed = SafeRecycleBin.Move(file, ok, (path, _) => { File.Delete(path); return (0, false); }, (_, _) => false);
        Assert.False(destroyed.Success);

        Assert.False(SafeRecycleBin.Move(file, _ => null, (_, _) => (0, false), (_, _) => true).Success);
    }

    [Fact]
    public void Recycle_record_path_is_parsed_for_both_layouts()
    {
        const string original = @"C:\Users\demo\a.txt";
        var name = System.Text.Encoding.Unicode.GetBytes(original + "\0");
        byte[] v2 = [.. BitConverter.GetBytes(2L), .. new byte[16], .. BitConverter.GetBytes(original.Length + 1), .. name];
        byte[] v1 = [.. BitConverter.GetBytes(1L), .. new byte[16], .. name];

        Assert.Equal(original, SafeRecycleBin.ParseRecycleRecordPath(v2));
        Assert.Equal(original, SafeRecycleBin.ParseRecycleRecordPath(v1));
        Assert.Null(SafeRecycleBin.ParseRecycleRecordPath([1, 2, 3]));
    }

    private DefenderAndQuarantineService Vault() => new(quarantineRoot: Path.Combine(_root, "vault"));

    private string Sample(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, name);
        return path;
    }

    [Fact]
    public void Damaged_manifest_is_recovered_from_the_backup_copy()
    {
        var vault = Vault();
        Assert.True(vault.QuarantineFile(Sample("one.txt")).Success);
        File.WriteAllText(vault.ManifestPath, "{ broken");

        Assert.Single(vault.ListQuarantined());
        Assert.Single(Directory.GetFiles(vault.QuarantineRoot, "manifest.damaged-*.json"));
        Assert.Empty(Directory.GetFiles(vault.QuarantineRoot, "*.tmp"));
    }

    [Fact]
    public void Damaged_manifest_without_backup_refuses_new_quarantine_and_keeps_evidence()
    {
        var vault = Vault();
        Directory.CreateDirectory(vault.QuarantineRoot);
        File.WriteAllText(vault.ManifestPath, "{ broken");
        var source = Sample("two.txt");

        Assert.False(vault.QuarantineFile(source).Success);
        Assert.False(vault.QuarantineFile(source).Success);
        Assert.Throws<QuarantineManifestDamagedException>(() => vault.ListQuarantined());
        Assert.False(vault.RestoreFile("abc").Success);

        Assert.True(File.Exists(source));
        Assert.Equal("{ broken", File.ReadAllText(vault.ManifestPath));
        Assert.Single(Directory.GetFiles(vault.QuarantineRoot, "manifest.damaged-*.json"));
        Assert.Empty(Directory.GetFiles(vault.QuarantineRoot, "*.fshq"));
    }

    [Fact]
    public void Service_key_export_uses_reg_export_and_requires_a_written_file()
    {
        IReadOnlyList<string> seen = [];
        var ok = CheatRemnantCleaner.TryExportServiceKey("demo", _root, out var path, out _, args =>
        {
            seen = args;
            File.WriteAllText(args[2], "Windows Registry Editor Version 5.00");
            return (true, "");
        });

        Assert.True(ok);
        Assert.Equal("export", seen[0]);
        Assert.Equal(@"HKLM\SYSTEM\CurrentControlSet\Services\demo", seen[1]);
        Assert.Equal(path, seen[2]);
        // Repeated at once: an earlier export of the same service must never count as this one
        for (var i = 0; i < 200; i++)
            Assert.False(CheatRemnantCleaner.TryExportServiceKey("demo", _root, out _, out _, _ => (true, "")));
        Assert.False(CheatRemnantCleaner.TryExportServiceKey("demo", _root, out _, out var error, _ => (true, "")));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Dns_automatic_is_decided_by_NameServer_and_restore_puts_static_servers_back()
    {
        var commands = new List<string>();
        string? nameServer = "10.0.0.53,10.0.0.54";
        NetworkAndDnsTool tool = null!;
        tool = new NetworkAndDnsTool(
            Path.Combine(_root, "dns.json"),
            _ => nameServer,
            (_, args, _) => { commands.Add(args); return (true, "", ""); },
            () => [tool.BuildAdapterInfo("{id}", "Ethernet", "NIC", "Ethernet", ["192.168.1.1"])]);

        var saved = Assert.Single(tool.CaptureAndSaveDnsBackup().Adapters);
        Assert.False(saved.WasDhcp);
        Assert.Equal(["10.0.0.53", "10.0.0.54"], saved.PreviousDnsServers);

        nameServer = "1.1.1.1";
        Assert.True(tool.RestoreDnsFromBackup("Ethernet").Success);
        Assert.Contains(commands, c => c.Contains("source=static address=10.0.0.53"));
        Assert.Contains(commands, c => c.Contains("address=10.0.0.54 index=2"));

        commands.Clear();
        // Nothing saved for this adapter: its servers are left as they are.
        Assert.False(tool.RestoreDnsFromBackup("Wi-Fi").Success);
        Assert.Empty(commands);

        nameServer = "";
        Assert.True(tool.BuildAdapterInfo("{id}", "Ethernet", "NIC", "Ethernet", ["192.168.1.1"]).IsDhcpDns);
    }

    [Fact]
    public void Confirmations_list_exactly_what_will_change()
    {
        var restore = PersistenceAndHijackCleaner.BuildRestoreConfirmation(
            [new WinlogonHijackEntry("Shell", "evil.exe", "explorer.exe", "r")], []);
        Assert.Contains("evil.exe", restore);
        Assert.Contains("explorer.exe", restore);
        Assert.DoesNotContain("Policies", restore);

        var policy = PersistenceAndHijackCleaner.BuildBrowserPolicyConfirmation(
            [new BrowserPolicyHijackEntry("HKLM", "Chrome", @"SOFTWARE\Policies\Google\Chrome", "ProxyServer", "x:1", "r")]);
        Assert.Contains(@"HKLM\SOFTWARE\Policies\Google\Chrome\ProxyServer = x:1", policy);

        var service = CheatRemnantCleaner.BuildServiceRemovalConfirmation([("demo", @"C:\t\demo.sys")]);
        Assert.Contains(@"Services\demo", service);
        Assert.Contains(@"C:\t\demo.sys", service);
    }
}
