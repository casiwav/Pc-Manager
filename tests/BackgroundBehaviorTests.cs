using Fosheptic.Scanner;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class BackgroundBehaviorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FoshepticBackground-" + Guid.NewGuid().ToString("N"));

    public BackgroundBehaviorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    [Fact]
    public void Defender_status_is_decided_from_policy_then_service_then_the_normal_key()
    {
        static bool? Resolve(DefenderSignals s) => SystemHealthMonitor.ResolveDefenderRealTime(s);
        var running = new DefenderSignals(ServiceStartType: 2, ServiceRunning: true);

        Assert.True(Resolve(running));
        Assert.True(Resolve(new DefenderSignals(DisableRealtime: 0)));
        Assert.False(Resolve(running with { PolicyDisableAntiSpyware = 1 }));
        Assert.False(Resolve(running with { PolicyDisableAntiVirus = 1 }));
        Assert.False(Resolve(running with { PolicyDisableRealtime = 1 }));
        Assert.False(Resolve(running with { DisableRealtime = 1 }));
        Assert.False(Resolve(new DefenderSignals(ServiceStartType: 4, DisableRealtime: 0)));
        Assert.False(Resolve(new DefenderSignals(ServiceRunning: false, DisableRealtime: 0)));
        Assert.Null(Resolve(new DefenderSignals()));
        Assert.Null(Resolve(new DefenderSignals(ServiceStartType: 2)));
    }

    [Fact]
    public void Other_antivirus_and_tpm_are_only_reported_when_proven()
    {
        Assert.Null(SystemHealthMonitor.PickOtherAntivirus(["Windows Defender", "Microsoft Defender Antivirus", " ", null]));
        Assert.Equal("Contoso AV", SystemHealthMonitor.PickOtherAntivirus(["Windows Defender", "Contoso AV"]));

        Assert.Equal(new TpmReading(true, "2.0"), WindowsFacts.ResolveTpm(0, 2));
        Assert.Equal(new TpmReading(true, "1.2"), WindowsFacts.ResolveTpm(0, 1));
        Assert.Equal(new TpmReading(false, null), WindowsFacts.ResolveTpm(0x8028400F, 0));
        Assert.Equal(new TpmReading(null, null), WindowsFacts.ResolveTpm(0x80284001, 0));
    }

    [Fact]
    public void Autostart_plan_follows_settings_and_repairs_only_wrong_tasks()
    {
        const string exe = @"C:\Program Files\Fosheptic\FOSHEPTIC.exe";
        const string other = @"D:\Portable\FOSHEPTIC.exe";
        var good = new AutoStartTaskState(true, CommandPath: exe, Arguments: "--tray");
        var missing = new AutoStartTaskState(false);
        static AutoStartPlan Plan(bool setting, bool recorded, AutoStartTaskState task, params string[] files) =>
            WindowsAutoStartService.Plan(setting, recorded, task, exe, files.Contains);

        Assert.Equal(new(false, AutoStartAction.None), Plan(false, false, missing));
        Assert.Equal(new(true, AutoStartAction.Register, exe), Plan(true, true, missing));
        // Upgrade from 1.2.0: the task exists and the setting was never recorded.
        Assert.Equal(new(true, AutoStartAction.None), Plan(false, false, good, exe));
        // The user turned it off: the setting wins over a stray task.
        Assert.Equal(new(false, AutoStartAction.Remove), Plan(false, true, good, exe));
        // schtasks defaults: stops on battery and after 72 hours.
        var schtasks = good with { DisallowStartOnBattery = true, StopOnBattery = true, ExecutionTimeLimit = "PT72H" };
        Assert.Equal(new(true, AutoStartAction.Register, exe), Plan(true, true, schtasks, exe));
        // A working copy elsewhere keeps its path; a missing target is replaced.
        Assert.Equal(new(true, AutoStartAction.None), Plan(true, true, good with { CommandPath = other }, other));
        Assert.Equal(new(true, AutoStartAction.Register, exe), Plan(true, true, good with { CommandPath = other }));
        // Disabled by the user in Task Scheduler: not re-enabled.
        Assert.Equal(new(true, AutoStartAction.None), Plan(true, true, schtasks with { Enabled = false }, exe));
    }

    [Fact]
    public void Register_autostart_switch_saves_the_choice_even_when_the_task_fails()
    {
        var store = new AppSettings(SettingsPath);

        Assert.Equal(3, Entry.RegisterAutoStart(store, () => false));

        var saved = store.Load();
        Assert.True(saved.StartWithWindowsInTray);
        Assert.True(saved.AutoStartChoiceRecorded);
        Assert.False(saved.MiniHudHotkeyEnabled);
        Assert.True(Entry.HasSwitch(["--Register-AutoStart"], Entry.RegisterAutoStartSwitch));
    }

    [Fact]
    public void Hotkey_is_off_for_new_installs_and_stays_on_for_older_settings_files()
    {
        var store = new AppSettings(SettingsPath);
        Assert.False(store.Load().MiniHudHotkeyEnabled);
        Assert.True(store.Load().ThermalAlertEnabled);

        File.WriteAllText(SettingsPath, """{"language":"tr"}""");
        Assert.True(store.Load().MiniHudHotkeyEnabled);

        var saved = store.Save(store.Load() with
        {
            MiniHudHotkeyEnabled = false,
            ThermalAlertEnabled = false,
            GameWatcherEnabled = true,
            ShowMiniHud = true
        });
        Assert.Equal(saved, new AppSettings(SettingsPath).Load());
    }

    [Fact]
    public void Corrupt_settings_are_kept_as_a_copy()
    {
        var log = new List<string>();
        var store = new AppSettings(SettingsPath, log: (source, _) => log.Add(source));
        File.WriteAllText(SettingsPath, "{ not json");

        Assert.Equal(new AppSettingsData(), store.Load());

        var copy = Assert.Single(Directory.GetFiles(_dir, "settings.json.bad-*"));
        Assert.Equal("{ not json", File.ReadAllText(copy));
        Assert.Single(log);
    }

    [Fact]
    public void Settings_are_not_overwritten_after_a_read_error()
    {
        var locked = true;
        File.WriteAllText(SettingsPath, """{"language":"tr"}""");
        var store = new AppSettings(
            SettingsPath,
            readBytes: path => locked ? throw new IOException("locked") : File.ReadAllBytes(path),
            log: (_, _) => { });

        store.Update(s => s with { MinimizeToTray = false });
        Assert.Equal("""{"language":"tr"}""", File.ReadAllText(SettingsPath));

        locked = false;
        store.Update(s => s with { MinimizeToTray = false });
        Assert.Equal("tr", store.Load().Language);
        Assert.False(store.Load().MinimizeToTray);
    }

    [Fact]
    public void Crash_log_rotates_and_names_the_app_and_windows_version()
    {
        var path = Path.Combine(_dir, "crash.log");
        File.WriteAllText(path, new string('x', 200));

        Entry.AppendCrashLog(path, "Test", new InvalidOperationException("boom"), maxBytes: 100);

        var text = File.ReadAllText(path);
        Assert.Contains("boom", text, StringComparison.Ordinal);
        Assert.Contains("Fosheptic ", text, StringComparison.Ordinal);
        Assert.Contains(Environment.OSVersion.VersionString, text, StringComparison.Ordinal);
        Assert.DoesNotContain("xxx", text, StringComparison.Ordinal);
        Assert.Equal(200, new FileInfo(path + ".old").Length);
    }

    [Fact]
    public async Task Exit_request_reaches_the_running_instance_and_waits_for_it_to_leave()
    {
        if (!OperatingSystem.IsWindows()) return;
        var id = Guid.NewGuid().ToString("N");
        var mutex = $@"Local\Fosheptic_ExitMutex_{id}";
        var activation = $@"Local\Fosheptic_ExitActivate_{id}";

        Assert.True(SingleInstanceGuard.RequestRunningInstanceExit(TimeSpan.FromSeconds(1), mutex, activation));

        // The guard's mutex must be taken and released on one thread, as in the app's Main.
        using var exitAsked = new ManualResetEventSlim();
        using var ready = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            using var primary = new SingleInstanceGuard(mutex, activation);
            primary.StartListeningForActivation(() => { }, exitAsked.Set);
            ready.Set();
            exitAsked.Wait(TimeSpan.FromSeconds(10));
        });
        owner.Start();
        ready.Wait(TestContext.Current.CancellationToken);

        var exited = await Task.Run(
            () => SingleInstanceGuard.RequestRunningInstanceExit(TimeSpan.FromSeconds(10), mutex, activation),
            TestContext.Current.CancellationToken);

        Assert.True(exited);
        Assert.True(exitAsked.IsSet);
        owner.Join();
    }
}
