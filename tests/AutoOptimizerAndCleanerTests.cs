using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

public sealed class AutoOptimizerAndCleanerTests
{
    private static string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void AppSettings_persists_new_optimizer_fields_clamps_ranges_and_preserves_legacy_defaults()
    {
        var tempRoot = CreateTempDir("FoshepticAppSettingsAdv");
        try
        {
            var path = Path.Combine(tempRoot, "settings.json");
            var store = new AppSettings(path);

            // Default values when file does not exist
            var defaults = store.Load();
            Assert.Equal("en", defaults.Language);
            Assert.True(defaults.MinimizeToTray);
            Assert.False(defaults.AutoRamCleanEnabled);
            Assert.Equal(75, defaults.AutoRamThresholdPercent);
            Assert.Equal(15, defaults.AutoRamIntervalMinutes);
            Assert.False(defaults.AutoTempCleanOnStartup);
            Assert.False(defaults.AutoTrimIdleProcesses);
            Assert.False(defaults.SimpleView);
            Assert.False(defaults.StartWithWindowsInTray);

            // Save custom values including out-of-range numbers to verify clamping
            var saved = store.Save(new AppSettingsData
            {
                Language = "tr",
                MinimizeToTray = false,
                AutoRamCleanEnabled = true,
                AutoRamThresholdPercent = 99,
                AutoRamIntervalMinutes = 2,
                AutoTempCleanOnStartup = true,
                AutoTrimIdleProcesses = true,
                SimpleView = true,
                StartWithWindowsInTray = true
            });

            Assert.Equal("tr", saved.Language);
            Assert.False(saved.MinimizeToTray);
            Assert.True(saved.AutoRamCleanEnabled);
            Assert.Equal(95, saved.AutoRamThresholdPercent);
            Assert.Equal(5, saved.AutoRamIntervalMinutes);
            Assert.True(saved.AutoTempCleanOnStartup);
            Assert.True(saved.AutoTrimIdleProcesses);
            Assert.True(saved.SimpleView);
            Assert.True(saved.StartWithWindowsInTray);

            var reloaded = new AppSettings(path).Load();
            Assert.Equal(saved, reloaded);

            // Legacy JSON containing only {"language":"tr"} must preserve non-zero/true defaults
            File.WriteAllText(path, """{"language":"tr"}""");
            var migrated = new AppSettings(path).Load();
            Assert.Equal("tr", migrated.Language);
            Assert.True(migrated.MinimizeToTray);
            Assert.Equal(75, migrated.AutoRamThresholdPercent);
            Assert.Equal(15, migrated.AutoRamIntervalMinutes);
            Assert.False(migrated.SimpleView);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void WindowsAutoStartService_builds_quoted_command_and_parses_tray_args()
    {
        Assert.Equal(
            "\"C:\\Program Files\\FOSHEPTIC\\FOSHEPTIC.exe\" --tray",
            WindowsAutoStartService.BuildStartupCommand(@"C:\Program Files\FOSHEPTIC\FOSHEPTIC.exe"));
        Assert.Equal(
            "\"C:\\FOSHEPTIC.exe\" --tray",
            WindowsAutoStartService.BuildStartupCommand("\"C:\\FOSHEPTIC.exe\""));

        Assert.True(WindowsAutoStartService.HasTrayArgument(["--tray"]));
        Assert.True(WindowsAutoStartService.HasTrayArgument(["--TRAY"]));
        Assert.False(WindowsAutoStartService.HasTrayArgument(null));
        Assert.False(WindowsAutoStartService.HasTrayArgument([]));
        Assert.False(WindowsAutoStartService.HasTrayArgument(["--scan"]));
        Assert.False(WindowsAutoStartService.HasTrayArgument(["--tray", "--scan"]));
        Assert.False(WindowsAutoStartService.HasTrayArgument(["--tray", "--help"]));

        // Task Scheduler UTF-16 XML validation, HighestAvailable, battery/instance flags, quoting & escaping
        var xml = WindowsAutoStartService.BuildTaskXml(@"C:\Program Files\Fosheptic & Tools\FOSHEPTIC.exe", @"TESTPC\Alice");
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", xml, StringComparison.Ordinal);

        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.NotNull(doc.Root);
        Assert.NotNull(doc.Descendants(ns + "LogonTrigger").FirstOrDefault());
        Assert.Equal("HighestAvailable", doc.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("InteractiveToken", doc.Descendants(ns + "LogonType").Single().Value);
        Assert.Equal("IgnoreNew", doc.Descendants(ns + "MultipleInstancesPolicy").Single().Value);
        Assert.Equal("false", doc.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Equal("false", doc.Descendants(ns + "StopIfGoingOnBatteries").Single().Value);
        Assert.Equal("PT0S", doc.Descendants(ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("PT5S", doc.Descendants(ns + "Delay").Single().Value);
        Assert.Equal(@"C:\Program Files\Fosheptic & Tools\FOSHEPTIC.exe", doc.Descendants(ns + "Command").Single().Value);
        Assert.Equal("--tray", doc.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal(@"C:\Program Files\Fosheptic & Tools", doc.Descendants(ns + "WorkingDirectory").Single().Value);
        Assert.Contains(doc.Descendants(ns + "UserId"), x => x.Value == @"TESTPC\Alice");

        Assert.Throws<ArgumentException>(() => WindowsAutoStartService.BuildTaskXml(""));
        Assert.Throws<ArgumentException>(() => WindowsAutoStartService.BuildTaskXml("C:\\bad\npath.exe"));

        if (OperatingSystem.IsWindows())
        {
            var enabled = WindowsAutoStartService.IsEnabled();
            var comQueried = WindowsAutoStartService.TryQueryTaskViaCom(out var comExists, out _);
            Assert.True(comQueried);
            Assert.Equal(enabled, comExists);

            var statusTr = WindowsAutoStartService.GetStatusSummary(turkish: true);
            var statusEn = WindowsAutoStartService.GetStatusSummary(turkish: false);
            Assert.False(string.IsNullOrWhiteSpace(statusTr));
            Assert.False(string.IsNullOrWhiteSpace(statusEn));
            Assert.Contains("Task Scheduler", statusTr, StringComparison.Ordinal);
            Assert.Contains("Task Scheduler", statusEn, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FindingCleaner_blocks_windows_os_roots_and_ntfs_junctions_and_recycles_temp_file()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Protected Windows paths & invalid inputs
        Assert.False(FindingCleaner.CanSafelyClean(null));
        Assert.False(FindingCleaner.CanSafelyClean(""));
        Assert.False(FindingCleaner.CanSafelyClean("relative\\file.exe"));
        Assert.False(FindingCleaner.CanSafelyClean(@"C:\"));
        Assert.False(FindingCleaner.CanSafelyClean(@"C:\Windows"));
        Assert.False(FindingCleaner.CanSafelyClean(@"C:\Windows\System32\notepad.exe"));
        Assert.False(FindingCleaner.CanSafelyClean(@"C:\Windows\explorer.exe"));
        Assert.False(FindingCleaner.CanSafelyClean(@"C:\Program Files\Windows Defender"));
        Assert.False(FindingCleaner.MoveFindingToRecycleBin(@"C:\Windows\System32\notepad.exe").Success);

        var tempRoot = CreateTempDir("FoshepticCleanerTest");
        string? junctionDir = null;
        try
        {
            // Protected target behind NTFS junction
            var targetDir = Path.Combine(tempRoot, "ProtectedTarget");
            Directory.CreateDirectory(targetDir);
            var targetFile = Path.Combine(targetDir, "keep-safe.txt");
            File.WriteAllText(targetFile, "protected-content");

            junctionDir = Path.Combine(tempRoot, "EvilJunction");
            Assert.True(TryCreateNtfsJunction(junctionDir, targetDir));

            var fileThroughJunction = Path.Combine(junctionDir, "keep-safe.txt");
            Assert.False(FindingCleaner.CanSafelyClean(junctionDir));
            Assert.False(FindingCleaner.CanSafelyClean(fileThroughJunction));
            Assert.False(FindingCleaner.MoveFindingToRecycleBin(junctionDir).Success);
            Assert.False(FindingCleaner.MoveFindingToRecycleBin(fileThroughJunction).Success);
            Assert.True(File.Exists(targetFile));

            // Safe temp file move to Recycle Bin
            var safeTempFile = Path.Combine(tempRoot, "safe-finding-sample.tmp");
            File.WriteAllText(safeTempFile, "sample-content");
            Assert.True(FindingCleaner.CanSafelyClean(safeTempFile));

            var cleanRes = FindingCleaner.MoveFindingToRecycleBin(safeTempFile);
            Assert.True(cleanRes.Success);
            Assert.Equal(Path.GetFullPath(safeTempFile), cleanRes.NormalizedPath);
            Assert.False(File.Exists(safeTempFile));

            // Already-removed file cannot be cleaned again
            Assert.False(FindingCleaner.CanSafelyClean(safeTempFile));
        }
        finally
        {
            if (junctionDir is not null && Directory.Exists(junctionDir))
            {
                try { Directory.Delete(junctionDir, recursive: false); } catch { }
            }
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AutoOptimizerService_clean_ram_and_scheduler_lifecycle_use_injected_system_calls()
    {
        if (!OperatingSystem.IsWindows()) return;

        var tempRoot = CreateTempDir("FoshepticAutoOptTest");
        try
        {
            var settingsStore = new AppSettings(Path.Combine(tempRoot, "settings.json"));
            settingsStore.Save(new AppSettingsData
            {
                AutoRamCleanEnabled = false,
                AutoTrimIdleProcesses = false,
                AutoTempCleanOnStartup = false
            });

            var opt = new PerformanceOptimizer(
                backupPath: Path.Combine(tempRoot, "perf-backup.json"),
                cacheTargetsOverride: []);

            // Fakes only: a test must never purge the standby list or trim processes on the real machine.
            var available = 1_000UL * 1024 * 1024;
            var purges = 0;
            var trims = 0;
            using var svc = new AutoOptimizerService(
                settingsStore.Load(),
                opt,
                memoryReader: () => (50, 16_000UL * 1024 * 1024, available),
                purgeStandby: () => { purges++; available += 300UL * 1024 * 1024; return true; },
                trimIdle: _ => { trims++; return 3; },
                fullScreenActive: () => false);
            svc.UpdateSettings(settingsStore);
            svc.StartBackgroundLoop();

            var result = await svc.CleanRamNowAsync(trimIdleProcesses: false, token: TestContext.Current.CancellationToken);
            Assert.Equal(300L * 1024 * 1024, result.FreedBytes);
            Assert.Equal(1, purges);
            Assert.Equal(0, trims);
            Assert.False(string.IsNullOrWhiteSpace(result.Summary));

            // Trimming alone reports only the change in available memory.
            var trimmed = await svc.CleanRamNowAsync(trimIdleProcesses: true, token: TestContext.Current.CancellationToken);
            Assert.Equal(3, trimmed.TrimmedProcesses);
            Assert.Equal(1, trims);
            Assert.Equal(300L * 1024 * 1024, trimmed.FreedBytes);

            svc.StopBackgroundLoop();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void New_system_tools_pinvokes_restrict_dll_search_to_system32()
    {
        var types = new[] { typeof(AutoOptimizerService), typeof(FindingCleaner), typeof(AppFootprintOptimizer) };
        var pinvokeMethods = types
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(m => (m.Attributes & MethodAttributes.PinvokeImpl) != 0)
            .ToList();

        Assert.NotEmpty(pinvokeMethods);
        foreach (var method in pinvokeMethods)
        {
            var attr = method.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();
            Assert.NotNull(attr);
            Assert.Equal(DllImportSearchPath.System32, attr!.Paths);
        }
    }

    [Fact]
    public void AppFootprintOptimizer_toggles_ecoqos_and_trims_memory_safely()
    {
        if (!OperatingSystem.IsWindows()) return;

        AppFootprintOptimizer.SetEcoQosMode(true);
        AppFootprintOptimizer.TrimSelfMemory(fullGc: false);
        AppFootprintOptimizer.SetEcoQosMode(false);
    }

    [Fact]
    public async Task AutoOptimizerService_first_crossing_cleans_at_once_then_waits_for_a_clear_drop_or_the_interval()
    {
        var now = DateTimeOffset.UtcNow;
        var ram = 65.0;
        var freed = 512L * 1024 * 1024;
        var cleanCalls = 0;
        var fullScreen = false;

        using var svc = new AutoOptimizerService(
            new AppSettingsData { AutoRamCleanEnabled = true, AutoRamThresholdPercent = 75, AutoRamIntervalMinutes = 15 },
            fullScreenActive: () => fullScreen);

        Task<RamCleanResult> FakeClean(bool trimIdle, CancellationToken ct)
        {
            cleanCalls++;
            return Task.FromResult(new RamCleanResult(true, freed, ram, 60.0, 2, "Mock RAM cleaned"));
        }

        async Task<bool> Tick(double usedPercent, int minutesLater)
        {
            ram = usedPercent;
            now = now.AddMinutes(minutesLater);
            return await svc.EvaluateThresholdTickAsync(() => ram, () => now, FakeClean, TestContext.Current.CancellationToken) is not null;
        }

        Assert.False(await Tick(65, 0));
        Assert.True(await Tick(81, 0));   // first crossing: at once
        Assert.False(await Tick(86, 6));  // still high, interval not passed
        Assert.True(await Tick(86, 9));   // 15 minutes passed

        Assert.False(await Tick(72, 1));  // below the threshold, but not clearly
        Assert.False(await Tick(81, 5));
        Assert.False(await Tick(60, 1));  // clear drop re-arms
        Assert.True(await Tick(81, 0));

        Assert.False(await Tick(60, 1));
        Assert.False(await Tick(81, 1));  // never more often than the minimum gap
        Assert.Equal(3, cleanCalls);

        // A run that frees little doubles the wait and ignores drops.
        freed = 1024;
        Assert.True(await Tick(81, 30));
        Assert.False(await Tick(60, 6));
        Assert.False(await Tick(81, 1));
        Assert.False(await Tick(81, 22)); // 29 of 30 minutes
        Assert.True(await Tick(81, 1));
        Assert.Equal(5, cleanCalls);

        // Nothing runs while a full-screen app is in front.
        fullScreen = true;
        Assert.False(await Tick(90, 180));
        fullScreen = false;
        Assert.True(await Tick(90, 0));
    }

    [Fact]
    public void AutoOptimizerService_balloon_is_hourly_and_silent_when_little_was_freed()
    {
        var now = DateTimeOffset.UtcNow;
        var lot = 512L * 1024 * 1024;

        Assert.True(AutoOptimizerService.ShouldShowBalloon(lot, now, DateTimeOffset.MinValue));
        Assert.False(AutoOptimizerService.ShouldShowBalloon(1024, now, DateTimeOffset.MinValue));
        Assert.False(AutoOptimizerService.ShouldShowBalloon(lot, now, now.AddMinutes(-59)));
        Assert.True(AutoOptimizerService.ShouldShowBalloon(lot, now, now.AddMinutes(-60)));
    }

    [Fact]
    public void AutoOptimizerService_never_trims_the_foreground_program_or_system_processes()
    {
        static bool Trim(int pid, string name, int session = 1) =>
            AutoOptimizerService.ShouldTrim(pid, name, session, currentPid: 100, currentSession: 1, foregroundPid: 200, foregroundName: "game");

        Assert.True(Trim(300, "notepad"));
        Assert.False(Trim(100, "FOSHEPTIC"));
        Assert.False(Trim(200, "game"));
        Assert.False(Trim(201, "Game"));
        Assert.False(Trim(300, "dwm"));
        Assert.False(Trim(4, "System"));
        Assert.False(Trim(300, "notepad", session: 0));
    }

    [Fact]
    public void Idle_means_no_processor_time_and_never_the_front_program_or_a_game()
    {
        static ProcessSample P(int pid, string name, int? cpu = 10, string? path = null) =>
            new(pid, name, 1, cpu is { } ms ? TimeSpan.FromMilliseconds(ms) : null, path);

        ProcessSample[] first =
        [
            P(300, "notepad"), P(301, "browser"), P(302, "browser"), P(303, "front"), P(304, "front"),
            P(305, "shooter", path: @"D:\SteamLibrary\steamapps\common\x\shooter.exe"), P(306, "mygame"), P(307, "locked", cpu: null)
        ];
        var second = first.Where(p => p.CpuTime is not null).ToDictionary(p => p.Pid, p => p.CpuTime!.Value);
        second[302] += TimeSpan.FromMilliseconds(16); // one tab works, so the whole browser is busy

        var idle = AutoOptimizerService.SelectIdle(first, second, currentPid: 100, currentSession: 1, foregroundPid: 303, foregroundName: "front",
            watchedGames: new HashSet<string> { "mygame" });

        Assert.Equal([300], idle);
    }

    [Fact]
    public void Ram_results_report_the_change_in_available_memory_and_a_standby_purge_claims_nothing()
    {
        var available = 1_000UL * 1024 * 1024;
        var trimmed = PerformanceOptimizer.TrimWorkingSets(
            () => (50, 16_000UL * 1024 * 1024, available),
            () => { available += 200UL * 1024 * 1024; return 7; });
        Assert.Equal(200L * 1024 * 1024, trimmed.AvailableGainBytes);

        var standbyOnly = AutoOptimizerService.Describe(standbyPurged: true, trimTried: false, trimmed: 0, gainBytes: 0, 80, 80);
        Assert.DoesNotContain("MB", standbyOnly);
    }

    [Fact]
    public void FindingCleaner_CleanTraceOrLog_cleans_matching_prefetch_recent_and_records_cleaned_traces_while_blocking_windows_os()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Safety blocks on WindowsOS, System32, and protected system binaries
        Assert.False(FindingCleaner.CanCleanTrace(@"C:\Apps\anything.exe", "anything.exe", "user-files", FileClassification.WindowsOS));
        Assert.False(FindingCleaner.CanCleanTrace(@"C:\Windows\System32\notepad.exe", "notepad.exe", "windows-prefetch", FileClassification.UnsignedSoftware));
        Assert.False(FindingCleaner.CanCleanTrace(null, "svchost.exe", "windows-prefetch", FileClassification.UnsignedSoftware));
        Assert.True(FindingCleaner.CanCleanTrace(@"C:\MissingFolder\SampleTool.exe", "SampleTool.exe", "windows-prefetch", FileClassification.UnsignedSoftware));

        var tempRoot = CreateTempDir("FoshepticTraceCleanTest");
        try
        {
            var prefetchDir = Path.Combine(tempRoot, "Prefetch");
            var recentDir = Path.Combine(tempRoot, "Recent");
            var tracesJson = Path.Combine(tempRoot, "cleaned-traces.json");
            Directory.CreateDirectory(prefetchDir);
            Directory.CreateDirectory(recentDir);

            var matchingPf = Path.Combine(prefetchDir, "SAMPLETOOL.EXE-1A2B3C4D.pf");
            var unrelatedPf = Path.Combine(prefetchDir, "SAMPLETOOLBOX.EXE-99887766.pf");
            var matchingLnk = Path.Combine(recentDir, "SampleTool.exe.lnk");
            var unrelatedLnk = Path.Combine(recentDir, "OtherDocument.lnk");

            File.WriteAllBytes(matchingPf, [1, 2, 3, 4]);
            File.WriteAllBytes(unrelatedPf, [5, 6, 7, 8]);
            File.WriteAllBytes(matchingLnk, [9, 10]);
            File.WriteAllBytes(unrelatedLnk, [11, 12]);

            var missingExePath = Path.Combine(tempRoot, "DeletedFolder", "SampleTool.exe");
            var res = FindingCleaner.CleanTraceOrLog(
                missingExePath,
                "SampleTool.exe",
                "windows-prefetch",
                tracesJson,
                prefetchDir,
                recentDir);

            Assert.True(res.Success);
            Assert.False(File.Exists(matchingPf));
            Assert.False(File.Exists(matchingLnk));
            Assert.True(File.Exists(unrelatedPf));
            Assert.True(File.Exists(unrelatedLnk));
            Assert.True(File.Exists(tracesJson));
            Assert.True(FindingCleaner.IsTraceCleaned(missingExePath, "SampleTool.exe", "windows-prefetch", tracesJson));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void FindingCleaner_CleanFindingTracesBatch_cleans_multiple_targets_and_blocks_protected_entries()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Invalid drive letter rejected safely without running fsutil
        Assert.False(FindingCleaner.TryResetNtfsUsnJournal("C:\\Windows\\System32", out _));
        Assert.False(FindingCleaner.TryResetNtfsUsnJournal("1:", out _));

        var tempRoot = CreateTempDir("FoshepticBatchTraceTest");
        try
        {
            var prefetchDir = Path.Combine(tempRoot, "Prefetch");
            var recentDir = Path.Combine(tempRoot, "Recent");
            var tracesJson = Path.Combine(tempRoot, "cleaned-traces.json");
            Directory.CreateDirectory(prefetchDir);
            Directory.CreateDirectory(recentDir);

            var pfA = Path.Combine(prefetchDir, "ALPHATOOL.EXE-11112222.pf");
            var pfB = Path.Combine(prefetchDir, "BETATOOL.EXE-33334444.pf");
            var lnkA = Path.Combine(recentDir, "AlphaTool.exe.lnk");
            var keepPf = Path.Combine(prefetchDir, "KEEPAPP.EXE-55556666.pf");

            File.WriteAllBytes(pfA, [1, 2, 3]);
            File.WriteAllBytes(pfB, [4, 5, 6]);
            File.WriteAllBytes(lnkA, [7, 8]);
            File.WriteAllBytes(keepPf, [9, 10]);

            var targets = new[]
            {
                new FindingTraceTarget(@"C:\Temp\AlphaTool.exe", "AlphaTool.exe", "windows-prefetch"),
                new FindingTraceTarget(@"C:\Downloads\BetaTool.exe", "BetaTool.exe", "windows-usn"),
                new FindingTraceTarget(@"C:\Windows\System32\svchost.exe", "svchost.exe", "windows-prefetch")
            };

            var result = FindingCleaner.CleanFindingTracesBatch(
                targets,
                resetUsnJournalIfAdmin: false,
                cleanedTracesPathOverride: tracesJson,
                prefetchDirOverride: prefetchDir,
                recentDirOverride: recentDir,
                skipRegistryAndUsn: true);

            Assert.Equal(2, result.CleanedItemsCount);
            Assert.Equal(2, result.DeletedPrefetchCount);
            Assert.Equal(1, result.DeletedRecentCount);
            Assert.False(result.UsnJournalReset);
            Assert.NotEmpty(result.Errors); // svchost.exe blocked
            Assert.Contains(result.ClearedKeys, k => k.Contains("AlphaTool.exe", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(result.ClearedKeys, k => k.Contains("BetaTool.exe", StringComparison.OrdinalIgnoreCase));
            Assert.False(File.Exists(pfA));
            Assert.False(File.Exists(pfB));
            Assert.False(File.Exists(lnkA));
            Assert.True(File.Exists(keepPf));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LocalScanStore_RemoveItemsFromAllStoredScans_removes_cleared_entries_across_saved_scans()
    {
        var tempRoot = CreateTempDir("FoshepticScanLogRemoveTest");
        try
        {
            var store = new LocalScanStore(Path.Combine(tempRoot, "scans"));
            var now = DateTimeOffset.UtcNow;

            var keepItem = new Evidence("windows-processes", "collected", "process")
            {
                Name = "explorer.exe",
                FullPath = @"C:\Windows\explorer.exe",
                Signature = "trusted-offline"
            };
            var clearItem1 = new Evidence("user-files", "collected", "executable")
            {
                Name = "RogueTool.exe",
                FullPath = @"C:\Temp\RogueTool.exe",
                Signature = "digest-mismatch"
            };
            var clearItem2 = new Evidence("windows-prefetch", "collected", "execution-summary")
            {
                Name = "OtherTool.exe",
                FullPath = @"C:\Downloads\OtherTool.exe",
                Signature = "unsigned"
            };

            var rep1 = new ScanReport(2, Scope.Version, now.AddMinutes(-10), now.AddMinutes(-9), [keepItem, clearItem1])
            {
                Findings = [],
                Collectors = []
            };
            var rep2 = new ScanReport(2, Scope.Version, now.AddMinutes(-5), now.AddMinutes(-4), [keepItem, clearItem2])
            {
                Findings = [],
                Collectors = []
            };
            var rep3 = new ScanReport(2, Scope.Version, now.AddMinutes(-2), now.AddMinutes(-1), [keepItem])
            {
                Findings = [],
                Collectors = []
            };

            var saved1 = store.Save(rep1, EvidenceAnalysis.Create(rep1), 500);
            var saved2 = store.Save(rep2, EvidenceAnalysis.Create(rep2), 400);
            var saved3 = store.Save(rep3, EvidenceAnalysis.Create(rep3), 300);

            var clearedKeys = new[]
            {
                LocalScanStore.BuildClearedLogKey("user-files", "RogueTool.exe", @"C:\Temp\RogueTool.exe"),
                @"C:\Downloads\OtherTool.exe"
            };

            var updatedFiles = store.RemoveItemsFromAllStoredScans(clearedKeys);
            Assert.Equal(2, updatedFiles);

            var reloaded1 = store.Load(saved1.Id);
            var reloaded2 = store.Load(saved2.Id);
            var reloaded3 = store.Load(saved3.Id);

            Assert.NotNull(reloaded1);
            Assert.NotNull(reloaded2);
            Assert.NotNull(reloaded3);

            Assert.Single(reloaded1!.Report.Evidence);
            Assert.Equal("explorer.exe", reloaded1.Report.Evidence[0].Name);
            Assert.Equal(1, reloaded1.EvidenceCount);
            Assert.Equal(0, reloaded1.RiskScore);

            Assert.Single(reloaded2!.Report.Evidence);
            Assert.Equal("explorer.exe", reloaded2.Report.Evidence[0].Name);
            Assert.Equal(1, reloaded2.EvidenceCount);

            Assert.Single(reloaded3!.Report.Evidence);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static bool TryCreateNtfsJunction(string junctionPath, string targetPath)
    {
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var psi = new ProcessStartInfo(cmdPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(junctionPath);
        psi.ArgumentList.Add(targetPath);

        using var proc = Process.Start(psi);
        if (proc is null) return false;
        proc.WaitForExit(5000);
        return proc.ExitCode == 0 &&
               Directory.Exists(junctionPath) &&
               (File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0;
    }
}
