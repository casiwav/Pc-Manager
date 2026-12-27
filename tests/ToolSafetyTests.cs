using System.Diagnostics;
using System.Xml.Linq;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

public sealed class ToolSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "FoshepticTools-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    private static string Write(string directory, string name, string content = "same content")
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static DiskAndDuplicateAnalyzer Analyzer(List<string> moved) => new(path =>
    {
        moved.Add(path);
        return new FindingCleanResult(true, "Moved", path);
    });

    private static DuplicateGroup Group(long size, params string[] paths) => new(
        "0123456789ABCDEF", size, size * (paths.Length - 1),
        paths.Select((p, i) => new DuplicateFileItem(p, Path.GetDirectoryName(p)!, size, DateTime.UtcNow, i == 0)).ToList());

    [Theory]
    [InlineData("StorageDuplicatesGrid")]
    [InlineData("DeepCleanTargetsGrid")]
    public void Checkbox_grids_are_editable_and_bind_both_ways(string gridName)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Fosheptic.slnx")))
            folder = folder.Parent;
        Assert.NotNull(folder);
        var xaml = XDocument.Load(Path.Combine(folder.FullName, "scanner", "ScanWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var grid = Assert.Single(xaml.Descendants(), e => (string?)e.Attribute(x + "Name") == gridName);

        Assert.Equal("False", (string?)grid.Attribute("IsReadOnly"));
        var checkBox = Assert.Single(grid.Descendants(), e => e.Name.LocalName == "CheckBox");
        var binding = (string)checkBox.Attribute("IsChecked")!;
        Assert.Contains("Mode=TwoWay", binding);
        Assert.Contains("UpdateSourceTrigger=PropertyChanged", binding);
    }

    [Fact]
    public void Nothing_is_preselected_and_protected_clean_targets_cannot_be_ticked()
    {
        Assert.False(new DuplicateFileRowVm().IsSelected);

        var protectedRow = new DeepCleanTargetRowVm { CanSelect = false };
        protectedRow.IsSelected = true;
        Assert.False(protectedRow.IsSelected);
    }

    [Fact]
    public void Only_ticked_deep_clean_targets_are_cleaned()
    {
        var first = Dir("a", "D3DSCache");
        var second = Dir("b", "D3DSCache");
        var kept = Write(second, "keep.bin");
        var removed = Write(first, "remove.bin");
        var cleaner = new DeepSystemCleanerAndRepair(targetsOverride:
        [
            new DeepCleanTargetSpec("first", "First", "Cache", first, false),
            new DeepCleanTargetSpec("second", "Second", "Cache", second, false)
        ]);

        cleaner.CleanTargets(["first"], protectGameShaderCaches: false, excludedEntries: []);

        Assert.False(File.Exists(removed));
        Assert.True(File.Exists(kept));
    }

    [Theory]
    [InlineData(@"C:\Users\x\AppData\Local\a", @"C:\Users\x", true)]
    [InlineData(@"D:\Games\steamapps\common", @"D:\", true)]
    [InlineData(@"D:\Epic Games\Game", @"D:\", true)]
    [InlineData(@"C:\Program Files\App", @"C:\", true)]
    [InlineData(@"C:\ProgramData\App", @"C:\", true)]
    [InlineData(@"C:\Users\x\Documents\Windows", @"C:\", false)]
    [InlineData(@"C:\Users\x\AppData\Local\a", @"C:\Users\x\AppData\Local", false)]
    [InlineData(@"D:\Games\steamapps\common", @"D:\Games\steamapps", false)]
    public void Duplicate_search_skips_app_and_game_folders_below_the_picked_root(string directory, string root, bool excluded) =>
        Assert.Equal(excluded, DiskAndDuplicateAnalyzer.IsExcludedFromDuplicates(directory, root));

    [Fact]
    public async Task Duplicate_search_does_not_return_files_from_excluded_folders()
    {
        Write(Dir("one"), "f.bin");
        Write(Dir("two"), "f.bin");
        Write(Dir("AppData", "x"), "f.bin");
        Write(Dir("lib", "steamapps"), "f.bin");

        var result = await new DiskAndDuplicateAnalyzer().FindDuplicatesAsync(
            _root, minFileSizeBytes: 1, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, Assert.Single(result.Groups).Files.Count);
    }

    [Fact]
    public void Duplicates_are_not_moved_when_the_kept_copy_is_gone_or_changed()
    {
        var folder = Dir("dup");
        var keep = Write(folder, "keep.txt", "12345");
        var extra = Write(folder, "extra.txt", "12345");
        var moved = new List<string>();

        File.WriteAllText(keep, "changed content");
        var changed = Analyzer(moved).MoveSelectedDuplicatesToRecycleBin([Group(5, keep, extra)], [extra]);
        File.Delete(keep);
        var gone = Analyzer(moved).MoveSelectedDuplicatesToRecycleBin([Group(5, keep, extra)], [extra]);

        Assert.Empty(moved);
        Assert.Equal(1, changed.FailedCount);
        Assert.Equal(1, gone.FailedCount);
    }

    [Fact]
    public void Ticking_every_copy_keeps_one_and_moved_files_leave_the_groups()
    {
        var folder = Dir("dup");
        var a = Write(folder, "a.txt", "12345");
        var b = Write(folder, "b.txt", "12345");
        var c = Write(folder, "c.txt", "12345");
        var moved = new List<string>();
        var group = Group(5, a, b, c);

        var result = Analyzer(moved).MoveSelectedDuplicatesToRecycleBin([group], [a, b, c]);

        Assert.Equal([b, c], moved.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Single(result.Errors);
        Assert.Empty(DiskAndDuplicateAnalyzer.RemoveFromGroups([group], result.MovedPaths));
        Assert.Equal(2, Assert.Single(DiskAndDuplicateAnalyzer.RemoveFromGroups([group], [c])).Files.Count);
    }

    [Fact]
    public void A_job_cannot_start_twice()
    {
        var guard = new SingleRunGuard();
        var lease = guard.TryEnter("repair");

        Assert.NotNull(lease);
        Assert.Null(guard.TryEnter("repair"));
        Assert.NotNull(guard.TryEnter("appx"));
        lease.Dispose();
        Assert.NotNull(guard.TryEnter("repair"));
    }

    [Fact]
    public void Confirmations_name_the_items()
    {
        Assert.Contains("Contoso.App", ToolConfirmations.RemoveAppx(["Contoso.App"]));
        Assert.Contains("bad.exe", ToolConfirmations.DeleteQuarantined(["bad.exe"]));
        Assert.Contains(@"Path: C:\x", ToolConfirmations.RemoveExclusions([@"Path: C:\x"]));
        Assert.Contains("Winsock", ToolConfirmations.NetworkRepair());
        Assert.Contains("notepad.exe", ToolConfirmations.CleanIfeo(["notepad.exe"]));
        Assert.Contains("Updater", ToolConfirmations.CleanWmi(["Updater"]));
        Assert.Contains(@"C:\secret.txt", ToolConfirmations.Shred(@"C:\secret.txt"));
        var many = ToolConfirmations.RemoveAppx(Enumerable.Range(1, 40).Select(i => $"pkg{i}").ToList());
        Assert.Contains("25", many);
    }

    [Fact]
    public void Leftovers_of_an_installed_program_are_neither_offered_nor_cleaned()
    {
        var folder = Dir("Roaming", "Acme Tool");
        var installed = new List<InstalledProgramEntry> { new("Acme Tool 2.0", "", "", "", "un.exe", 0) };
        var moved = new List<string>();
        var service = new AppUninstallerAndLeftoverService(
            Dir("Roaming"), Dir("Local"), Dir("ProgramData"),
            p => { moved.Add(p); return new FindingCleanResult(true, "Moved", p); },
            () => installed);

        Assert.True(service.IsStillInstalled("Acme Tool 2.0"));
        Assert.Empty(service.ScanProgramLeftovers("Acme Tool 2.0"));

        installed.Clear();
        Assert.Equal(folder, Assert.Single(service.ScanProgramLeftovers("Acme Tool 2.0")).Path);

        installed.Add(new("Acme Tool 2.1", "", "", "", "un.exe", 0)); // reinstalled between scan and clean
        var result = service.CleanLeftoversToRecycleBin([folder], "Acme Tool 2.0");
        Assert.Empty(moved);
        Assert.Equal(1, result.FailedCount);
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\uninstall.exe", @"C:\Program Files (x86)\Steam\uninstall.exe", "")]
    [InlineData(@"C:\Program Files (x86)\Steam\uninstall.exe /S _?=C:\x y", @"C:\Program Files (x86)\Steam\uninstall.exe", @"/S _?=C:\x y")]
    [InlineData("\"C:\\Program Files\\A\\un.exe\" /x", @"C:\Program Files\A\un.exe", "/x")]
    [InlineData("MsiExec.exe /X{1111}", "MsiExec.exe", "/X{1111}")]
    [InlineData("MsiExec.exe/I{1111}", "MsiExec.exe", "/I{1111}")]
    [InlineData(@"RunDll32 C:\PROGRA~1\a b\x.dll,Setup /u", "RunDll32", @"C:\PROGRA~1\a b\x.dll,Setup /u")]
    public void SplitCommandLine_resolves_unquoted_paths_and_system_tools(string command, string file, string arguments)
    {
        var (actualFile, actualArguments) = AppUninstallerAndLeftoverService.SplitCommandLine(
            command, path => path == @"C:\Program Files (x86)\Steam\uninstall.exe");

        Assert.Equal(file, actualFile);
        Assert.Equal(arguments, actualArguments);
    }

    [Fact]
    public void Sfc_output_is_read_as_utf16_and_its_closing_message_decides_the_result()
    {
        var info = DeepSystemCleanerAndRepair.BuildRepairStartInfo(RepairCommandKind.SfcScanNow, "sfc.exe", "/scannow");
        Assert.Equal(System.Text.Encoding.Unicode.WebName, info.StandardOutputEncoding!.WebName);

        var (ok, summary) = DeepSystemCleanerAndRepair.SummarizeRepair(RepairCommandKind.SfcScanNow, 0,
        [
            "Verification 100% complete.",
            "Windows Resource Protection found corrupt files but was unable to fix some of them."
        ]);
        Assert.False(ok);
        Assert.Contains("unable to fix", summary);

        var clean = DeepSystemCleanerAndRepair.SummarizeRepair(RepairCommandKind.SfcScanNow, 0,
            ["Verification 100% complete.", "Windows Resource Protection did not find any integrity violations."]);
        Assert.True(clean.Success);
        Assert.Contains("did not find", clean.Summary);
    }

    [Fact]
    public async Task Cancelling_a_repair_kills_the_process()
    {
        // ping to the loopback address stands in for a long repair; it changes nothing.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var watch = Stopwatch.StartNew();

        var result = await DeepSystemCleanerAndRepair.RunStreamingProcessAsync(
            RepairCommandKind.DismRestoreHealth,
            Path.Combine(Environment.SystemDirectory, "ping.exe"),
            "-n 60 127.0.0.1",
            null,
            cts.Token);

        Assert.False(result.Success);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Restore_point_reports_when_Windows_skipped_it()
    {
        var points = new List<RestorePointInfo> { new(7, "old", "", null, 12, 100) };

        var skipped = DeepSystemCleanerAndRepair.CreateRestorePoint("test", () => points, _ => 0);
        var made = DeepSystemCleanerAndRepair.CreateRestorePoint("test", () => points.ToList(), _ =>
        {
            points.Add(new(8, "test", "", null, 12, 100));
            return 0;
        });

        Assert.False(skipped.Success);
        Assert.Contains("24", skipped.Message);
        Assert.True(made.Success);
        Assert.Equal(8u, made.SequenceNumber);
    }

    [Fact]
    public void Boost_removes_only_day_old_temp_files()
    {
        var temp = Dir("temp");
        var shader = Dir("DXCache");
        var dumps = Dir("CrashDumps");
        var old = Write(temp, "old.tmp");
        var fresh = Write(temp, "fresh.tmp");
        var unpacked = Write(temp, "unpacked.tmp");
        var dump = Write(temp, "app.dmp");
        var shaderFile = Write(shader, "s.bin");
        var crashFile = Write(dumps, "c.dmp");
        var past = DateTime.UtcNow.AddDays(-3);
        foreach (var file in new[] { old, dump, shaderFile, crashFile })
        {
            File.SetCreationTimeUtc(file, past);
            File.SetLastWriteTimeUtc(file, past);
        }
        File.SetLastWriteTimeUtc(unpacked, past); // old write time, created just now

        new PerformanceOptimizer(Path.Combine(_root, "b.json"), cacheTargetsOverride:
        [
            ("user-temp", "Temp", temp),
            ("nvidia-dxcache", "NVIDIA DXCache", shader),
            ("crash-dumps", "Crash Dumps", dumps)
        ]).CleanCachesForBoost();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(unpacked));
        Assert.True(File.Exists(dump));
        Assert.True(File.Exists(shaderFile));
        Assert.True(File.Exists(crashFile));
    }

    private sealed class MemoryRegistry : IPrivacyRegistryStore
    {
        public Dictionary<string, int> Values { get; } = [];

        public (bool Exists, int? Value) ReadDword(bool localMachine, string subKey, string valueName) =>
            Values.TryGetValue(valueName, out var v) ? (true, v) : (false, null);

        public bool TryWriteDword(bool localMachine, string subKey, string valueName, int value, out string? error)
        {
            error = null;
            Values[valueName] = value;
            return true;
        }

        public bool TryDeleteValue(bool localMachine, string subKey, string valueName, out string? error)
        {
            error = null;
            Values.Remove(valueName);
            return true;
        }
    }

    [Fact]
    public void Performance_restore_touches_only_changed_values_and_retires_the_backup()
    {
        var registry = new MemoryRegistry { Values = { ["AutoGameModeEnabled"] = 0, ["HwSchMode"] = 1 } };
        var commands = new List<string>();
        var optimizer = new PerformanceOptimizer(Path.Combine(_root, "perf.json"), registryStore: registry,
            toolRunner: (_, args) => { commands.Add(args); return (true, "", ""); });

        Assert.True(optimizer.SetGameMode(true).Success);
        registry.Values["HwSchMode"] = 2; // changed by the user, not by the app

        Assert.True(optimizer.RestoreBackup().Success);
        Assert.Equal(0, registry.Values["AutoGameModeEnabled"]);
        Assert.Equal(2, registry.Values["HwSchMode"]);
        Assert.DoesNotContain(commands, c => c.StartsWith("/setactive", StringComparison.Ordinal));
        Assert.Null(optimizer.ReadBackup());

        registry.Values["AutoGameModeEnabled"] = 1;
        optimizer.SetGameMode(false);
        Assert.Equal(1, optimizer.ReadBackup()!.PreviousAutoGameMode);
    }

    [Fact]
    public void A_failed_secondary_dns_is_reported()
    {
        var tool = new NetworkAndDnsTool(
            Path.Combine(_root, "dns.json"),
            _ => null,
            (_, args, _) => args.Contains("add dnsservers", StringComparison.Ordinal) ? (false, "", "refused") : (true, "", ""),
            () => []);

        var result = tool.ApplyCustomDns("Ethernet", "1.1.1.1", "1.0.0.1");

        Assert.False(result.Success);
        Assert.Contains("1.0.0.1", result.Message);
        Assert.Contains("refused", result.Message);
    }

    private sealed class FakeStartup : IStartupSources
    {
        public Dictionary<(StartupSourceKind, string), byte[]> Approved { get; } = [];
        public List<(string, bool)> TaskChanges { get; } = [];

        public IReadOnlyList<(string Name, string Command)> ReadRunValues(StartupSourceKind source) =>
            [($"{source}App", @"C:\nowhere\app.exe")];

        public IReadOnlyList<(string Name, string Target)> ReadFolderItems(StartupSourceKind source) =>
            [($"{source}.lnk", @"C:\nowhere\tool.exe")];

        public IReadOnlyList<StartupTaskInfo> ReadLogonTasks() => [new(@"\Vendor\Updater", @"C:\nowhere\u.exe", "/q", true)];

        public byte[]? ReadApproved(StartupSourceKind source, string name) => Approved.GetValueOrDefault((source, name));

        public bool WriteApproved(StartupSourceKind source, string name, byte[] value)
        {
            Approved[(source, name)] = value;
            return true;
        }

        public bool SetTaskEnabled(string fullName, bool enabled)
        {
            TaskChanges.Add((fullName, enabled));
            return true;
        }
    }

    [Fact]
    public void Startup_lists_every_source_and_disables_without_deleting()
    {
        var fake = new FakeStartup();
        var entries = StartupManager.ListEntries(fake);

        Assert.Equal(Enum.GetValues<StartupSourceKind>(), entries.Select(e => e.Source));
        foreach (var entry in entries)
            Assert.True(StartupManager.SetEnabled(entry, false, fake));

        Assert.Equal(5, fake.Approved.Count);
        Assert.Equal([(@"\Vendor\Updater", false)], fake.TaskChanges);
        Assert.All(StartupManager.ListEntries(fake).Where(e => e.Source != StartupSourceKind.LogonTask), e => Assert.False(e.Enabled));
        Assert.EndsWith(@"\StartupApproved\Run32", WindowsStartupSources.ApprovedSubKey(StartupSourceKind.MachineRun32));
        Assert.EndsWith(@"\StartupApproved\StartupFolder", WindowsStartupSources.ApprovedSubKey(StartupSourceKind.CommonFolder));
    }

    [Fact]
    public void Startup_folders_and_non_Microsoft_logon_tasks_are_read_from_disk()
    {
        var user = Dir("user-startup");
        var file = Write(user, "tool.cmd");
        Write(user, "desktop.ini");
        const string logon = """
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger /></Triggers>
              <Settings><Enabled>false</Enabled></Settings>
              <Actions><Exec><Command>C:\v\u.exe</Command><Arguments>/q</Arguments></Exec></Actions>
            </Task>
            """;
        Write(Dir("Tasks", "Vendor"), "Updater", logon);
        Write(Dir("Tasks", "Microsoft"), "System", logon);
        Write(Dir("Tasks"), "Daily", logon.Replace("LogonTrigger", "CalendarTrigger"));
        var sources = new WindowsStartupSources(user, Dir("common-startup"), Dir("Tasks"));

        Assert.Equal([("tool.cmd", file)], sources.ReadFolderItems(StartupSourceKind.UserFolder));
        var task = Assert.Single(sources.ReadLogonTasks());
        Assert.Equal(@"\Vendor\Updater", task.FullName);
        Assert.Equal("/q", task.Arguments);
        Assert.False(task.Enabled);
    }

    [Fact]
    public void Full_repair_does_not_call_an_unrepaired_sfc_run_a_success_and_3010_means_restart()
    {
        var sfc = WindowsUpdateAndHealthRepairService.JudgeStep("3/4 SFC", "sfc /scannow", isSfc: true, 0,
            ["Verification 100% complete.", "Windows Resource Protection found corrupt files but was unable to fix some of them."]);
        var dism = WindowsUpdateAndHealthRepairService.JudgeStep("2/4 DISM", "dism", isSfc: false, 3010, []);
        Assert.False(sfc.Success);
        Assert.True(dism.Success);
        Assert.True(dism.RestartNeeded);

        var result = WindowsUpdateAndHealthRepairService.SummarizePipeline([dism, sfc], ["2/4 DISM", "3/4 SFC", "4/4 CHKDSK"], cancelled: true);
        Assert.False(result.Success);
        Assert.Contains("unable to fix", result.SummaryMessage);
        Assert.Contains("4/4 CHKDSK", result.SummaryMessage);
    }

    [Fact]
    public async Task Full_repair_cancel_keeps_the_finished_steps_and_runs_no_more()
    {
        using var cts = new CancellationTokenSource();
        var ran = 0;
        var result = await new WindowsUpdateAndHealthRepairService().RunFullHealthRepairAsync(ct: cts.Token, stepRunner: (name, _, _, _, _) =>
        {
            ran++;
            cts.Cancel(); // the runner is a fake: nothing is started on this machine
            return Task.FromResult(new HealthRepairStepResult(name, "fake", true, 0, "ok"));
        });

        Assert.Equal(1, ran);
        Assert.False(result.Success);
        Assert.Single(result.Steps);
    }

}
