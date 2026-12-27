using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Fosheptic.Scanner.SystemTools;
using Microsoft.Win32;

namespace Fosheptic.Tests;

public sealed class UpdaterAndRestoreTests : IDisposable
{
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private readonly string _root = Directory.CreateTempSubdirectory("fosheptic-restore-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string InRoot(string name) => Path.Combine(_root, name);

    // ---- Updater source --------------------------------------------------------------------------

    [Theory]
    [InlineData("https://github.com/casiwav/Pc-Manager/releases/download/v2.0.0/Fosheptic-Setup-2.0.0.exe", true)]
    [InlineData("https://github.com/casicxn/fosheptic/releases/download/v2.0.0/Fosheptic-Setup-2.0.0.exe", false)]
    [InlineData("https://github.com/someone/Pc-Manager/releases/download/v2.0.0/Fosheptic-Setup-2.0.0.exe", false)]
    [InlineData("https://github.com/casiwav/Pc-Manager/releases/download/../../../../evil/x/Fosheptic-Setup-2.0.0.exe", false)]
    [InlineData("https://github.com/casiwav/Pc-Manager/releases/download/%2e%2e/%2e%2e/%2e%2e/%2e%2e/evil/x.exe", false)]
    [InlineData("http://github.com/casiwav/Pc-Manager/releases/download/v2.0.0/Fosheptic-Setup-2.0.0.exe", false)]
    [InlineData("https://objects.githubusercontent.com/casiwav/Pc-Manager/releases/download/a.exe", false)]
    public void IsOfficialReleaseAssetUrl_accepts_only_this_repositorys_releases(string url, bool expected)
    {
        Assert.Equal(expected, AppUpdateService.IsOfficialReleaseAssetUrl(url));
    }

    [Fact]
    public void ParseReleaseJson_ignores_assets_from_another_repository()
    {
        const string json = """
            { "tag_name": "v2.0.0", "assets": [
              { "name": "Fosheptic-Setup-2.0.0.exe", "browser_download_url": "https://github.com/someone/else/releases/download/v2.0.0/Fosheptic-Setup-2.0.0.exe" },
              { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/casiwav/Pc-Manager/releases/download/v2.0.0/SHA256SUMS.txt" } ] }
            """;

        Assert.Null(AppUpdateService.ParseReleaseJson(json, out var error));
        Assert.NotNull(error);
    }

    // ---- Verified launch -------------------------------------------------------------------------

    private (string Path, string Hash) WriteInstaller(byte[] payload)
    {
        var path = InRoot("Fosheptic-Setup-9.9.9.exe");
        File.WriteAllBytes(path, payload);
        return (path, Convert.ToHexStringLower(SHA256.HashData(payload)));
    }

    [Fact]
    public void LaunchVerifiedInstaller_keeps_the_file_locked_until_the_process_is_started()
    {
        var (path, hash) = WriteInstaller(Encoding.ASCII.GetBytes("verified payload"));
        var started = false;

        var ok = AppUpdateService.LaunchVerifiedInstaller(path, hash, _ =>
        {
            Assert.Throws<IOException>(() => File.WriteAllText(path, "swapped"));
            Assert.Throws<IOException>(() => File.Delete(path));
            Assert.Throws<IOException>(() => File.Move(path, path + ".old"));
            started = true;
            return true;
        }, out var error);

        Assert.True(ok, error);
        Assert.True(started);
        Assert.Equal("verified payload", File.ReadAllText(path));
    }

    [Fact]
    public void LaunchVerifiedInstaller_deletes_a_mismatching_file_without_starting_it()
    {
        var (path, _) = WriteInstaller(Encoding.ASCII.GetBytes("tampered"));

        var ok = AppUpdateService.LaunchVerifiedInstaller(path, new string('a', 64), _ => throw new InvalidOperationException("must not start"), out var error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void LaunchVerifiedInstaller_can_really_start_an_executable_while_holding_the_lock()
    {
        // where.exe rejects the installer switches and exits; it only proves CreateProcess works.
        var (path, hash) = WriteInstaller(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "where.exe")));
        Process? process = null;
        try
        {
            var ok = AppUpdateService.LaunchVerifiedInstaller(path, hash, startInfo =>
            {
                startInfo.CreateNoWindow = true;
                startInfo.RedirectStandardOutput = true;
                startInfo.RedirectStandardError = true;
                process = Process.Start(startInfo);
                return process is not null;
            }, out var error);

            Assert.True(ok, error);
            Assert.True(process!.WaitForExit(10_000));
        }
        finally
        {
            process?.Dispose();
        }
    }

    // ---- Firewall --------------------------------------------------------------------------------

    [Fact]
    public async Task Firewall_rules_are_mapped_from_numeric_values_and_filtered_by_prefix()
    {
        var service = new FirewallAndNetworkGuardService(() =>
        [
            new("Fosheptic-Block-game", 2, 0, @"C:\Games\game.exe", true),
            new("Fosheptic-Block-other", 1, 1, null, false),
            new("Unrelated rule", 2, 0, @"C:\x.exe", true),
            new(null, 2, 0, null, true)
        ]);

        var rules = await service.ListFoshepticFirewallRulesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                new FirewallRuleEntry("Fosheptic-Block-game", "Out", "Block", @"C:\Games\game.exe", true),
                new FirewallRuleEntry("Fosheptic-Block-other", "In", "Allow", string.Empty, false)
            ],
            rules);
    }

    [Fact]
    public async Task Firewall_rule_list_is_empty_when_the_firewall_api_fails()
    {
        var service = new FirewallAndNetworkGuardService(() => throw new COMException("service stopped"));

        Assert.Empty(await service.ListFoshepticFirewallRulesAsync(TestContext.Current.CancellationToken));
    }

    // ---- Winget ----------------------------------------------------------------------------------

    private static string Table(params string[] lines) => string.Join("\r\n", lines);

    [Fact]
    public void Winget_table_with_Turkish_headers_and_spinner_is_parsed()
    {
        var output = "\r   - \r   \\ \r" + Table(
            "Ad                    Kimlik           Sürüm  Kullanılabilir Kaynak",
            "--------------------------------------------------------------------",
            "Örnek Uygulama        Ornek.Uygulama   1.0    2.0            winget",
            "Kesilmiş uzun bir ad… Ornek.Uzun       < 3.1  3.2            winget",
            "2 yükseltme kullanılabilir.");

        var entries = FileUnlockerAndWingetService.ParseWingetUpgradeOutput(output);

        Assert.Equal(
            [
                new WingetUpgradeEntry("Örnek Uygulama", "Ornek.Uygulama", "1.0", "2.0", "winget"),
                new WingetUpgradeEntry("Kesilmiş uzun bir ad…", "Ornek.Uzun", "< 3.1", "3.2", "winget")
            ],
            entries);
    }

    [Fact]
    public void Winget_columns_are_measured_in_console_cells_and_a_long_footer_ends_the_table()
    {
        var output = Table(
            "Name       Id          Version Available Source",
            "-----------------------------------------------",
            "網易雲音樂 NetEase.App 1.0     1.1       winget", // five double-width characters = ten cells
            "Plain app  Plain.App   2.0     2.1       winget",
            "3 package(s) have version numbers that cannot be determined. Use --include-unknown to see all.",
            "Name Id Version Available Source",
            "--------------------------------",
            "Pin  P  1       2         winget");

        var entries = FileUnlockerAndWingetService.ParseWingetUpgradeOutput(output);

        // The second table (programs updated only by name) is read as well.
        Assert.Equal(["NetEase.App", "Plain.App", "P"], entries.Select(e => e.Id));
        Assert.Equal("網易雲音樂", entries[0].Name);
    }

    [Fact]
    public void Winget_output_without_a_table_yields_nothing()
    {
        Assert.Empty(FileUnlockerAndWingetService.ParseWingetUpgradeOutput("Yüklü paket güncel.\r\n"));
        Assert.Empty(FileUnlockerAndWingetService.ParseWingetUpgradeOutput("   - \r\n"));
    }

    // ---- HOSTS -----------------------------------------------------------------------------------

    private const string Hosts =
        "# Telif\r\n\r\n   127.0.0.1    localhost\r\n::1 localhost # döngü\r\nbu satır anlaşılmıyor\r\n" +
        "0.0.0.0 ads.example  tracker.example\r\n# 10.0.0.1 paused.example";

    private (string Path, PrivacyAndHostsManager Manager) WriteHosts(byte[] content)
    {
        var path = InRoot("hosts");
        File.WriteAllBytes(path, content);
        return (path, new PrivacyAndHostsManager(
            new PerformanceOptimizer(InRoot("perf.json")), hostsPath: path, backupDir: InRoot("backups")));
    }

    private static byte[] Bom(string text) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)];

    [Fact]
    public void Saving_unchanged_HOSTS_keeps_every_byte()
    {
        foreach (var original in new[]
        {
            Bom(Hosts),
            Encoding.UTF8.GetBytes("127.0.0.1 a\n# not\r\n\n10.0.0.1 b\r"),
            Encoding.Latin1.GetBytes("# caf\u00e9 ANSI\r\n127.0.0.1 a # \u00fc\r\n"),
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("127.0.0.1 a\r\n")]
        })
        {
            var (path, manager) = WriteHosts(original);

            var result = manager.SaveHostsWithBackup(manager.ReadHostsEntries());

            Assert.True(result.Success, result.Message);
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal(original, File.ReadAllBytes(result.BackupPath!));
        }
    }

    [Fact]
    public void Saving_HOSTS_rewrites_only_the_changed_lines()
    {
        var (path, manager) = WriteHosts(Bom(Hosts));
        var entries = manager.ReadHostsEntries();
        entries[entries.FindIndex(e => e.Hostname == "tracker.example")] =
            entries.Single(e => e.Hostname == "tracker.example") with { IsEnabled = false };
        entries.RemoveAll(e => e.Hostname == "paused.example");
        entries.Add(new HostsEntry(0, "0.0.0.0", "new.example", null, true, ""));

        var result = manager.SaveHostsWithBackup(entries);

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            Bom("# Telif\r\n\r\n   127.0.0.1    localhost\r\n::1 localhost # döngü\r\nbu satır anlaşılmıyor\r\n" +
                "0.0.0.0\tads.example\r\n# 0.0.0.0\ttracker.example\r\n0.0.0.0\tnew.example\r\n"),
            File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Saving_HOSTS_is_refused_when_the_file_changed_after_it_was_read()
    {
        var (path, manager) = WriteHosts(Encoding.UTF8.GetBytes("127.0.0.1 a\r\n"));
        var entries = manager.ReadHostsEntries();
        File.AppendAllText(path, "10.0.0.1 added-by-someone-else\r\n");

        var result = manager.SaveHostsWithBackup(entries);

        Assert.False(result.Success);
        Assert.Contains("added-by-someone-else", File.ReadAllText(path));
    }

    // ---- Game Mode -------------------------------------------------------------------------------

    private sealed class FakePower
    {
        public Guid Active { get; set; } = Balanced;
        public bool Fail { get; set; }

        public PowerOperationResult Activate(Guid plan)
        {
            if (Fail) return new(false, "denied");
            Active = plan;
            return new(true, "ok");
        }
    }

    private GameModeAndPowerService GameMode(FakePower power)
    {
        var service = new GameModeAndPowerService(InRoot("rules.json"), InRoot("game-backup.json"), () => power.Active, power.Activate);
        service.SaveConfig(new GameModeConfig(["game"], PowerPlanPreset.HighPerformance, ThrottleBackgroundApps: false, ProcessRules: []));
        return service;
    }

    private static readonly (int, string)[] GameRunning = [(123456, "game.exe")];

    [Fact]
    public void Game_exit_restores_the_plan_and_deletes_the_backup()
    {
        var power = new FakePower();
        using var service = GameMode(power);

        service.EvaluateProcesses(GameRunning);
        Assert.Equal(HighPerformance, power.Active);
        Assert.True(File.Exists(service.BackupPath));

        var exit = service.EvaluateProcesses([]);

        Assert.True(exit.RestoredPreviousState);
        Assert.Equal(Balanced, power.Active);
        Assert.False(File.Exists(service.BackupPath));
    }

    [Fact]
    public void Game_mode_says_when_the_plan_could_not_be_switched_or_restored_and_reports_each_change_once()
    {
        var power = new FakePower { Fail = true };
        using var service = GameMode(power);
        var changes = new List<GameModeEvaluationResult>();
        service.StateChanged += changes.Add;

        var entry = service.EvaluateProcesses(GameRunning);
        service.EvaluateProcesses(GameRunning);
        Assert.Contains("denied", entry.StatusMessage);

        var exit = service.EvaluateProcesses([]);
        Assert.False(exit.RestoredPreviousState);
        Assert.Contains("denied", exit.StatusMessage);
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void Switching_the_watcher_off_during_a_game_restores_the_plan_at_once()
    {
        var power = new FakePower();
        using var service = GameMode(power);
        service.EvaluateProcesses(GameRunning);

        var restore = service.StopWatcherAndRestore();

        Assert.True(restore?.Success);
        Assert.Equal(Balanced, power.Active);
        Assert.False(service.IsGameModeActive);
        Assert.False(File.Exists(service.BackupPath));
        Assert.Null(service.StopWatcherAndRestore());
    }

    [Fact]
    public void Closing_the_app_during_a_game_restores_the_plan()
    {
        var power = new FakePower();
        var service = GameMode(power);
        service.EvaluateProcesses(GameRunning);

        service.Dispose();

        Assert.Equal(Balanced, power.Active);
        Assert.False(File.Exists(service.BackupPath));
        service.EvaluateProcesses(GameRunning);
        Assert.Equal(Balanced, power.Active);
    }

    [Fact]
    public void A_leftover_backup_is_never_overwritten_and_is_recovered_on_next_launch()
    {
        var power = new FakePower();
        var crashed = GameMode(power);
        crashed.EvaluateProcesses(GameRunning); // never disposed: simulates a crash

        using var next = GameMode(power);
        next.EvaluateProcesses(GameRunning); // the active plan is now the game plan
        Assert.Equal(Balanced.ToString("D"), next.ReadBackup()!.PreviousPowerPlanGuid);

        using var later = GameMode(power);
        power.Fail = true;
        Assert.False(later.RecoverUnrestoredBackup()!.Success);
        Assert.True(File.Exists(later.BackupPath));

        power.Fail = false;
        Assert.True(later.RecoverUnrestoredBackup()!.Success);
        Assert.Equal(Balanced, power.Active);
        Assert.False(File.Exists(later.BackupPath));
        Assert.Null(later.RecoverUnrestoredBackup());
    }

    // ---- Deep tweaks: power plan of the backup ---------------------------------------------------

    private sealed class FakePlans : IDeepTweakEnvironment
    {
        private readonly Dictionary<Guid, int> _values = new() { [Balanced] = 10, [HighPerformance] = 50 };
        public Guid Active { get; set; } = Balanced;
        public void ApplyVisualEffectsLive(bool animateWindows) { }
        public IServiceControl Services => throw new NotSupportedException();
        public int Value(Guid scheme) => _values[scheme];

        public ulong TotalPhysicalMemoryBytes => 32UL << 30;
        public Guid? GetActivePowerScheme() => Active;
        public int? ReadPowerAcIndex(Guid subgroupGuid, Guid settingGuid) => _values[Active];
        public (bool Success, string Detail) WritePowerAcIndex(Guid subgroupGuid, Guid settingGuid, int value) =>
            WritePowerAcIndex(Active, subgroupGuid, settingGuid, value);

        public (bool Success, string Detail) WritePowerAcIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, int value)
        {
            _values[schemeGuid] = value;
            return (true, "ok");
        }

        public (bool Exists, object? Value, RegistryValueKind Kind) ReadRegistry(bool localMachine, string subKey, string valueName) =>
            (false, null, RegistryValueKind.Unknown);
        public bool TryWriteRegistry(bool localMachine, string subKey, string valueName, object value, RegistryValueKind kind, out string? error)
        {
            error = null;
            return true;
        }
        public bool TryDeleteRegistryValue(bool localMachine, string subKey, string valueName, out string? error)
        {
            error = null;
            return true;
        }
        public IReadOnlyList<string> GetActiveTcpIpInterfaceSubKeys() => [];
        public bool ApplyMouseAccelerationLive(int threshold1, int threshold2, int speed) => true;
        public (bool Success, string StdOut, string StdErr) RunSystemExe(string exeName, IReadOnlyList<string> args, int timeoutMs = 6000) =>
            (false, string.Empty, "not expected");
    }

    [Fact]
    public void Power_tweak_revert_writes_back_to_every_plan_it_changed()
    {
        var env = new FakePlans();
        var engine = new DeepTweakEngine(InRoot("deep.json"), env);
        Assert.True(engine.ApplyTweak("cpu-core-parking").Success);
        env.Active = HighPerformance;
        Assert.True(engine.ApplyTweak("cpu-core-parking").Success);

        Assert.True(engine.RevertTweak("cpu-core-parking").Success);

        Assert.Equal(10, env.Value(Balanced));
        Assert.Equal(50, env.Value(HighPerformance));
    }

    [Fact]
    public void Power_tweak_backup_without_a_plan_still_reverts_the_active_plan()
    {
        var backupPath = InRoot("deep-old.json");
        File.WriteAllText(backupPath, """
            { "updatedAt": "2026-01-01T00:00:00Z", "items": { "cpu-core-parking": {
              "tweakId": "cpu-core-parking", "savedAt": "2026-01-01T00:00:00Z", "registryValues": [],
              "commandStates": [ { "kind": "powercfg-ac",
                "key": "54533251-82be-4824-96c1-47b60b740d00|0cc5b647-c1df-4637-891a-dec35c318583",
                "previousValue": "25" } ] } } }
            """);
        var env = new FakePlans { Active = HighPerformance };

        Assert.True(new DeepTweakEngine(backupPath, env).RevertTweak("cpu-core-parking").Success);

        Assert.Equal(25, env.Value(HighPerformance));
        Assert.Equal(10, env.Value(Balanced));
    }

    // ---- Performance restore ---------------------------------------------------------------------

    private sealed class FakeRegistry : IPrivacyRegistryStore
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
    public void Performance_restore_deletes_values_that_did_not_exist_before()
    {
        var registry = new FakeRegistry { Values = { ["AutoGameModeEnabled"] = 1, ["HwSchMode"] = 2 } };
        var optimizer = new PerformanceOptimizer(InRoot("perf-restore.json"), registryStore: registry);

        // No power plan in the backup, so nothing outside the fake is touched.
        optimizer.WriteBackup(new PerfBackupState(DateTimeOffset.UtcNow, null, PreviousAutoGameMode: 0, PreviousHwSchMode: null));

        Assert.True(optimizer.RestoreBackup().Success);
        Assert.Equal(0, registry.Values["AutoGameModeEnabled"]);
        Assert.False(registry.Values.ContainsKey("HwSchMode"));
    }
}
