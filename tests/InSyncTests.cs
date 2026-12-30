using System.Management;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Tests;

/// <summary>What the app shows has to be what Windows has.</summary>
public sealed class InSyncTests
{
    [Theory]
    [InlineData(null, true, true, true, false, true)]    // never touched: the driver turned it on
    [InlineData(null, true, false, false, false, false)]
    [InlineData(2, true, true, true, false, false)]
    [InlineData(2, true, false, true, true, false)]      // set, waits for a restart
    [InlineData(1, true, true, false, true, false)]
    [InlineData(2, false, false, false, false, false)]   // the card cannot do it, whatever the registry says
    public void Gpu_scheduling_is_what_the_driver_runs(int? registry, bool supported, bool running, bool enabled, bool restart, bool byWindows) =>
        Assert.Equal(new HagsState(enabled, supported, restart, byWindows), HagsState.Resolve(registry, new(supported, running)));

    [Fact]
    public void Without_an_answer_from_the_driver_the_registry_decides()
    {
        Assert.Equal(new HagsState(null, null, false, false), HagsState.Resolve(null, null));
        Assert.Equal(new HagsState(true, null, false, false), HagsState.Resolve(2, null));
    }

    [Fact]
    public void A_setting_windows_made_itself_is_not_the_apps_to_undo()
    {
        var folder = Directory.CreateTempSubdirectory("fosh-sync-").FullName;
        try
        {
            var env = new Settings { Parking = 100, Scheduling = new(true, true) };
            var engine = new DeepTweakEngine(Path.Combine(folder, "backup.json"), env);
            foreach (var id in new[] { "cpu-core-parking", "gpu-hags-on" })
            {
                var state = engine.ReadAllStates().Single(s => s.Definition.Id == id);
                Assert.True(state is { IsApplied: true, ByWindows: true }, id);
                Assert.True(engine.RevertTweak(id).Success, id);
            }
            Assert.Empty(env.Written);

            // Somebody else set it to 100 where Windows uses 10: that can be undone, to 10.
            env.ParkingDefault = 10;
            Assert.False(engine.ReadAllStates().Single(s => s.Definition.Id == "cpu-core-parking").ByWindows);
            Assert.True(engine.RevertTweak("cpu-core-parking").Success);
            Assert.Equal(10, env.Parking);

            env.Scheduling = new(false, false);
            Assert.False(engine.ApplyTweak("gpu-hags-on").Success);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Hibernation_follows_the_setting_and_then_the_default()
    {
        Assert.False(WindowsFacts.ReadHibernationEnabled(n => n == "HibernateEnabled" ? 0 : 1));
        Assert.True(WindowsFacts.ReadHibernationEnabled(n => n == "HibernateEnabled" ? null : 1));
    }

    [Fact]
    public void Registry_text_ends_at_the_first_nul() =>
        Assert.Equal(["App", "App", null], new object?[] { "App\0\0junk", " App ", null }.Select(WindowsFacts.RegistryText));

    [Fact]
    public void Plan_names_may_have_brackets_and_any_language()
    {
        var plans = PerformanceOptimizer.ParsePowerCfgList("""
            Güç Düzeni GUID'si: 381b4222-f694-41f0-9685-ff5bb260df2e  (Dengeli)
            Güç Düzeni GUID'si: 11111111-2222-3333-4444-555555555555  (Oyun (gece)) *
            """);
        Assert.Equal(["Dengeli", "Oyun (gece)"], plans.Select(p => p.Name));
        Assert.True(plans[1].IsActive);

        var copy = Guid.NewGuid();
        Assert.True(PerformanceOptimizer.IsUltimatePlan(copy, "Ultimative Leistung", _ => @"@%SystemRoot%\system32\powrprof.dll,-19,Ultimate Performance"));
        Assert.False(PerformanceOptimizer.IsUltimatePlan(copy, "Ausbalanciert", _ => @"@%SystemRoot%\system32\powrprof.dll,-15,Balanced"));
    }

    [Fact]
    public void Groups_on_the_network_are_not_devices()
    {
        var found = FirewallAndNetworkGuardService.ParseArpOutput("""
              192.168.1.1           aa-bb-cc-dd-ee-ff     dynamic
              230.0.0.1             01-00-5e-00-00-01     static
              239.255.255.250       01-00-5e-7f-ff-fa     static
            """);
        Assert.Equal("192.168.1.1", Assert.Single(found).IpAddress);
    }

    [Fact]
    public void Windows_answers_every_shared_question()
    {
        // None of these may throw, whatever this PC has.
        _ = WindowsFacts.ReadTpm();
        _ = WindowsFacts.ReadGpuScheduling();
        _ = WindowsFacts.ReadDeviceGuard();
        _ = WindowsFacts.ReadDefenderRealTime();
        // A binding has no "Name"; reading it like the other classes used to end the list.
        using var schema = new ManagementClass(@"\\.\root\subscription", "__FilterToConsumerBinding", null);
        Assert.DoesNotContain(schema.Properties.Cast<PropertyData>(), p => p.Name == "Name");
    }

    [Fact]
    public void Speed_test_never_gives_one_disk_the_speed_of_another()
    {
        var used = Path.GetPathRoot(Path.GetTempPath())!;
        var free = Enumerable.Range('A', 26).Select(c => $@"{(char)c}:\").First(r => r != used.ToUpperInvariant() && !Directory.Exists(r));
        Assert.Null(BootAndDiskBenchmarkService.ResolveWritableBenchmarkDirectory(free));

        BenchmarkDrive[] drives = [new(@"C:\", "One", 0), new(@"D:\", "One", 0), new(@"E:\", "Two", 1), new(@"F:\", null, null), new(@"G:\", null, null)];
        Assert.Equal([@"C:\", @"E:\", @"F:\", @"G:\"], BenchmarkDrive.OnePerDisk(drives).Select(d => d.Root));

        var listed = BootAndDiskBenchmarkService.ListBenchmarkDrives();
        Assert.Equal(Path.GetPathRoot(Environment.SystemDirectory), listed[0].Root, ignoreCase: true);
        Assert.Equal(
            DriveInfo.GetDrives().Count(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady),
            listed.Count);
    }

    private sealed class Settings : IDeepTweakEnvironment
    {
        internal int Parking = 100;
        internal int ParkingDefault = 100;
        internal GpuSchedulingReading? Scheduling;
        internal readonly List<string> Written = [];

        public ulong TotalPhysicalMemoryBytes => 16UL << 30;
        public (bool Exists, object? Value, RegistryValueKind Kind) ReadRegistry(bool localMachine, string subKey, string valueName) => (false, null, RegistryValueKind.Unknown);
        public bool TryWriteRegistry(bool localMachine, string subKey, string valueName, object value, RegistryValueKind kind, out string? error) { error = null; Written.Add(valueName); return true; }
        public bool TryDeleteRegistryValue(bool localMachine, string subKey, string valueName, out string? error) { error = null; Written.Add(valueName); return true; }
        public IReadOnlyList<string> GetActiveTcpIpInterfaceSubKeys() => [];
        public int? ReadPowerAcIndex(Guid subgroupGuid, Guid settingGuid) => Parking;
        public int? ReadPowerAcDefault(Guid subgroupGuid, Guid settingGuid) => ParkingDefault;
        public GpuSchedulingReading? ReadGpuScheduling() => Scheduling;
        public (bool Success, string Detail) WritePowerAcIndex(Guid subgroupGuid, Guid settingGuid, int value) { Parking = value; Written.Add("power"); return (true, ""); }
        public (bool Success, string StdOut, string StdErr) RunSystemExe(string exeName, IReadOnlyList<string> args, int timeoutMs = 6000) => (true, "", "");
        public (bool Success, string Detail) WritePowerAcIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, int value) => WritePowerAcIndex(subgroupGuid, settingGuid, value);
        public Guid? GetActivePowerScheme() => PerformanceOptimizer.BalancedPlanGuid;
        public bool ApplyMouseAccelerationLive(int threshold1, int threshold2, int speed) => true;
        public void ApplyVisualEffectsLive(bool animateWindows) { }
        public IServiceControl Services { get; } = new NoServices();

        private sealed class NoServices : IServiceControl
        {
            public int? StartType(string name) => null;
            public bool? IsRunning(string name) => null;
            public (bool Ok, string Error) SetStart(string name, int start, bool? delayed = null) => (false, "none");
            public (bool Ok, string Error) Stop(string name) => (false, "none");
            public (bool Ok, string Error) Start(string name) => (false, "none");
        }
    }
}

[Collection(WpfCollection.Name)]
public sealed class PageSyncTests
{
    private static void WithWindow(Action<ScanWindow> check) => WpfHost.Run(() =>
    {
        var window = new ScanWindow();
        try { check(window); }
        finally { window.Close(); }
    });

    [Fact]
    public void A_privacy_box_follows_windows_until_the_user_changes_it() => WithWindow(window =>
    {
        var telemetry = (CheckBox)window.FindName("ChkPrivTelemetry")!;
        var bing = (CheckBox)window.FindName("ChkPrivBing")!;
        window.ShowPrivacyShield(new(false, false, false, false, false));

        window.ShowPrivacyShield(new(true, false, false, false, false)); // turned off with the switch on the card
        Assert.True(telemetry.IsChecked);

        bing.IsChecked = true; // not applied yet
        window.ShowPrivacyShield(new(false, false, false, false, false));
        Assert.False(telemetry.IsChecked);
        Assert.True(bing.IsChecked);

        window.ShowPrivacyShield(new(false, false, false, false, false), dropEdits: true);
        Assert.False(bing.IsChecked);
    });

    [Fact]
    public void Hosts_rules_that_are_not_saved_are_noticed() => WithWindow(window =>
    {
        window.ShowHosts([new(1, "0.0.0.0", "a.example", null, true, "0.0.0.0 a.example")]);
        Assert.False(window.HostsEdited);
        ((EditableHostsRowVm)((DataGrid)window.FindName("HostsGrid")!).Items[0]!).Hostname = "b.example";
        Assert.True(window.HostsEdited);
    });

    [Fact]
    public void A_new_measurement_reaches_the_window_from_the_measuring_thread() => WithWindow(window =>
        Assert.Null(Record.Exception(() => Task.Run(window.OnLiveSampleUpdated, TestContext.Current.CancellationToken).GetAwaiter().GetResult())));

    [Fact]
    public void A_listener_that_fails_does_not_keep_a_measurement_from_the_others()
    {
        var told = 0;
        var failures = new List<Exception>();
        Action listeners = () => told++;
        listeners += () => throw new InvalidOperationException("window");
        listeners += () => told++;

        SystemHealthMonitor.TellListeners(listeners, failures.Add);
        SystemHealthMonitor.TellListeners(null, failures.Add);

        Assert.Equal(2, told);
        Assert.Equal("window", Assert.Single(failures).Message);
    }

    [Fact]
    public void Graphs_are_drawn_whatever_room_they_have() => WpfHost.Run(() =>
    {
        foreach (var width in new[] { 60, 213, 640 })
        {
            foreach (var count in new[] { 1, 2, 30, 45 })
            {
                var graph = new Sparkline();
                graph.Show(Enumerable.Repeat(53.0, count).Append(double.NaN)); // before it has any size
                graph.Measure(new(width, 32));
                graph.Arrange(new(0, 0, width, 32));
                graph.UpdateLayout();
                var picture = new RenderTargetBitmap(width, 32, 96, 96, PixelFormats.Pbgra32);
                picture.Render(graph);
                var pixels = new int[width * 32];
                picture.CopyPixels(pixels, width * 4, 0);
                Assert.Contains(pixels, p => (p & 0xFF) > 200);
                Assert.Equal(Math.Min(count, Sparkline.Samples), graph.Values.Count);
            }
        }
        var ends = Sparkline.Place([0, 100], new(290, 32));
        Assert.Equal([280, 290], ends.Select(p => Math.Round(p.X, 3)));
        Assert.InRange(ends[0].Y, 30, 32);
        Assert.InRange(ends[1].Y, 0, 2);
    });

    [Fact]
    public void Disk_test_results_follow_the_language_button() => WpfHost.Run(() =>
    {
        var before = UiText.Lang;
        try
        {
            UiText.Lang = "en";
            var lines = new[] { "C", "D" }.Select(d => ScanWindow.DescribeBenchmark(new(d + @":\", "Disk", 0), new(d + @":\", 100, 200, 256, 1, null)));
            var shown = UiText.Join("\n", lines);
            Assert.Contains("Write: 100", shown);

            UiText.Lang = "tr";
            var again = UiText.Again(shown);
            Assert.Equal(2, again.Split("Yazma: 100").Length - 1);
            Assert.DoesNotContain("Write", again);
        }
        finally { UiText.Lang = before; }
    });

    [Fact]
    public void Every_disk_can_be_chosen_for_the_speed_test() => WithWindow(window =>
    {
        var combo = (ComboBox)window.FindName("DiskBenchCombo")!;
        BenchmarkDrive c = new(@"C:\", "One", 0), d = new(@"D:\", "Two", 1);
        window.ShowBenchmarkDrives([c, d]);
        Assert.Equal(3, combo.Items.Count);
        Assert.Equal([c, d], window.ChosenBenchmarkDrives());

        combo.SelectedIndex = 2;
        Assert.Equal([d], window.ChosenBenchmarkDrives());
        window.ShowBenchmarkDrives([c, d, new(@"E:\", "Stick", 2)]); // a USB stick is put in
        Assert.Equal([d], window.ChosenBenchmarkDrives());

        window.ShowBenchmarkDrives([c]);
        Assert.Equal([c], window.ChosenBenchmarkDrives());
        Assert.Single(combo.Items);
    });
}
