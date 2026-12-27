using System.Text;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class LeftoverTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "FoshepticLeftover-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    private sealed class FakeSystem : ILeftoverSystem
    {
        public Dictionary<string, string[]> Keys { get; } = [];
        public List<RunValueReference> Run { get; } = [];
        public List<SystemReference> TaskList { get; } = [];
        public List<SystemReference> ServiceList { get; } = [];
        public List<SystemReference> Rules { get; } = [];
        public List<LeftoverItemEntry> Removed { get; } = [];
        public string? Refuse { get; set; }

        public IReadOnlyList<string> KeyNames(string key) => Keys.GetValueOrDefault(key) ?? [];
        public IReadOnlyList<RunValueReference> RunValues() => Run;
        public IReadOnlyList<SystemReference> Tasks() => TaskList;
        public IReadOnlyList<SystemReference> Services() => ServiceList;
        public IReadOnlyList<SystemReference> FirewallRules() => Rules;

        public string? Remove(LeftoverItemEntry item, string backupFolder)
        {
            if (item.Data == Refuse) return $"{item.Name}: refused";
            Removed.Add(item);
            return null;
        }
    }

    private AppUninstallerAndLeftoverService Service(FakeSystem system, params InstalledProgramEntry[] installed) => new(
        roots: new LeftoverRoots(Dir("Roaming"), Dir("Local"), Dir("LocalLow"), Dir("ProgramData"),
            [Dir("Program Files")], [Dir("StartMenu")], [Dir("Documents")]),
        system: system,
        installedProgramsOverride: () => installed,
        recycleMoverOverride: p => new FindingCleanResult(true, "Moved", p),
        store: new RemovedProgramStore(Path.Combine(_root, "removed.json")),
        backupRootOverride: Path.Combine(_root, "backups"));

    private static InstalledProgramEntry Program(string name, string location = "", string publisher = "", string mainExe = "") =>
        new(name, publisher, "1.0", location, "uninstall.exe", 0) { MainExe = mainExe };

    private void Link(string name, string target) => File.WriteAllBytes(
        Path.Combine(Dir("StartMenu"), name),
        [0x4C, 0, 0, 0, .. new byte[72], .. Encoding.ASCII.GetBytes(target), 0, 0]);

    [Fact]
    public void Everything_pointing_at_the_removed_program_is_listed()
    {
        var install = Path.Combine(_root, "Program Files", "OBS Studio Portable Edition", "obs-studio");
        var data = Dir("Roaming", "obs-studio");
        var low = Dir("LocalLow", "OBS Studio");
        Link("OBS.lnk", Path.Combine(install, "bin", "obs.exe"));
        Link("Other.lnk", @"C:\Tools\other.exe");
        var system = new FakeSystem();
        system.Keys[@"HKCU\Software"] = ["OBS Studio", "Unrelated"];
        system.Run.Add(new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "OBS", $"\"{install}\\obs.exe\" --tray"));
        system.Run.Add(new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "Keep", @"C:\Tools\other.exe"));
        system.TaskList.Add(new(@"\OBS Update", Path.Combine(install, "update.exe")));
        system.ServiceList.Add(new("obsservice", $@"\??\{install}\service.sys"));
        system.Rules.Add(new("OBS rule", Path.Combine(install, "obs.exe")));

        var found = Service(system).ScanProgramLeftovers(Program("OBS Studio 31.0", install));

        Assert.Equal(
            new[] { data, low }.Order(),
            found.Where(l => l.Kind == LeftoverKind.Folder).Select(l => l.Path).Order());
        Assert.Equal("OBS.lnk", Assert.Single(found, l => l.Kind == LeftoverKind.Shortcut).Name);
        Assert.Equal(@"HKCU\Software\OBS Studio", Assert.Single(found, l => l.Kind == LeftoverKind.RegistryKey).Path);
        Assert.Equal("OBS", Assert.Single(found, l => l.Kind == LeftoverKind.RunValue).Data);
        Assert.Equal(@"\OBS Update", Assert.Single(found, l => l.Kind == LeftoverKind.Task).Data);
        Assert.Equal("obsservice", Assert.Single(found, l => l.Kind == LeftoverKind.Service).Data);
        Assert.Equal("OBS rule", Assert.Single(found, l => l.Kind == LeftoverKind.FirewallRule).Data);
    }

    [Fact]
    public void The_program_exe_name_and_the_publisher_folder_are_followed()
    {
        var code = Dir("Roaming", "Code");
        var product = Dir("Local", "Acme", "Painter");
        Dir("Local", "Acme", "Licensing");

        var service = Service(new FakeSystem(), Program("Acme Viewer", publisher: "Acme Inc."));
        Assert.Equal(code, Assert.Single(service.ScanProgramLeftovers(
            Program("Microsoft Visual Studio Code", mainExe: @"C:\gone\Code.exe"))).Path);
        Assert.Equal(product, Assert.Single(service.ScanProgramLeftovers(Program("Acme Painter", publisher: "Acme Inc."))).Path);
    }

    [Fact]
    public void Folders_of_installed_programs_and_shared_folders_are_never_listed()
    {
        var shared = Dir("Program Files", "Acme Player");
        Dir("Local", "Acme Player");
        var system = new FakeSystem();
        system.Run.Add(new(@"HKCU\…\Run", "Host", Path.Combine(shared, "host.exe")));
        var other = Program("Acme Host") with { Folders = [shared] };

        var found = Service(system, other).ScanProgramLeftovers(Program("Acme Player", shared));
        Assert.Equal([Path.Combine(_root, "Local", "Acme Player")], found.Select(l => l.Path));

        // An install folder that is a whole data or personal folder says nothing about what is in it.
        foreach (var folder in new[] { Dir("Program Files"), Dir("Documents", "Acme Player"), _root })
        {
            system.Run[0] = new(@"HKCU\…\Run", "Host", Path.Combine(folder, "host.exe"));
            Assert.DoesNotContain(Service(system).ScanProgramLeftovers(Program("Acme Player", folder)), l => l.Kind == LeftoverKind.RunValue || l.Path == folder);
        }
    }

    [Fact]
    public void A_program_that_disappears_from_the_list_is_remembered_after_a_restart()
    {
        var store = Path.Combine(_root, "removed.json");
        var painter = Program("Acme Painter 2.0", @"C:\Program Files\Acme Painter");
        var viewer = Program("Acme Viewer");

        Assert.Empty(new RemovedProgramStore(store).Update([painter, viewer]));
        Assert.Equal("Acme Painter 2.0", Assert.Single(new RemovedProgramStore(store).Update([viewer])).Program.DisplayName);
        Assert.Single(new RemovedProgramStore(store).Removed());
        // A failed read of the registry is not a mass removal, and a reinstalled program is no longer "removed".
        Assert.Single(new RemovedProgramStore(store).Update([]));
        Assert.Empty(new RemovedProgramStore(store).Update([viewer, Program("Acme Painter 2.1")]));
    }

    [Fact]
    public async Task Waiting_ends_when_the_uninstall_entry_disappears()
    {
        var installed = new List<InstalledProgramEntry> { Program("Acme Painter") };
        var reads = 0;
        var service = new AppUninstallerAndLeftoverService(
            roamingAppDataOverride: _root,
            installedProgramsOverride: () => { if (++reads == 3) installed.Clear(); return installed; });
        var ct = TestContext.Current.CancellationToken;

        Assert.True(await service.WaitUntilRemovedAsync(Program("Acme Painter"), TimeSpan.FromMilliseconds(5), TimeSpan.FromSeconds(10), ct));
        Assert.Equal(3, reads);
    }

    [Fact]
    public void Cleaning_removes_each_kind_and_says_what_failed()
    {
        var folder = Dir("Roaming", "Acme Painter");
        var system = new FakeSystem { Refuse = "svc" };
        var service = Service(system);
        LeftoverItemEntry[] items =
        [
            new(folder, "Acme Painter", "AppData", 0),
            new(@"HKCU\Software\Acme Painter", "Acme Painter", "Registry", 0) { Kind = LeftoverKind.RegistryKey },
            new(@"C:\gone\svc.exe", "svc", "Service", 0) { Kind = LeftoverKind.Service, Data = "svc" }
        ];

        var result = service.CleanLeftovers(items, "Acme Painter");

        Assert.Equal((2, 1), (result.MovedCount, result.FailedCount));
        Assert.Contains("svc: refused", result.Errors);
        Assert.Contains(AppUninstallerAndLeftoverService.Identity(items[1]), result.MovedPaths);
        Assert.StartsWith(Path.Combine(_root, "backups"), result.BackupFolder, StringComparison.Ordinal);
    }

    private string Filled(params string[] parts)
    {
        var dir = Dir(parts);
        File.WriteAllText(Path.Combine(dir, "a.dat"), "x");
        return dir;
    }

    private OrphanedAppScanner Orphans(string[] installed, string[]? removed = null, int days = 0) =>
        new([("Local", Path.Combine(_root, "Local"))], installed, TimeSpan.FromDays(days), removed);

    [Fact]
    public void A_word_in_the_middle_of_an_installed_name_hides_nothing()
    {
        var obs = Filled("Local", "obs-studio");
        var discord = Filled("Local", "Discord");
        var sender = Filled("Local", "LocalSend");
        Filled("Local", "Zoom");
        Filled("Local", "NordVPN Service");
        Filled("Local", "VisualStudio");

        var found = Orphans(["Visual Studio", "Zoom Workplace", "NordVPN", "Local Files"]).ScanOrphans();

        Assert.Equal(new[] { discord, obs, sender }.Order(), found.Select(o => o.Path).Order());
    }

    [Fact]
    public void A_maker_folder_is_looked_into_but_never_offered_whole()
    {
        var chrome = Filled("Local", "Google", "Chrome");
        Filled("Local", "Google", "Drive");
        Filled("Local", "Google", "CrashReports");
        var scanner = Orphans(["Google Drive"]);

        Assert.Equal(chrome, Assert.Single(scanner.ScanOrphans()).Path);
        // Only what the scan listed can be removed from inside a maker's folder.
        Assert.False(scanner.SafeDeleteOrphan(Path.Combine(_root, "Local", "Elsewhere", "x")).Success);
    }

    [Fact]
    public void Folders_of_a_removed_program_do_not_have_to_be_old()
    {
        var removed = Filled("Local", "Acme Painter");
        Filled("Local", "Something New");

        Assert.Equal(removed, Assert.Single(Orphans([], ["Acme Painter"], days: 90).ScanOrphans()).Path);
    }

    [Fact]
    public void A_folder_is_searched_for_locks_through_its_files()
    {
        var folder = Dir("locked");
        var file = Path.Combine(Dir("locked", "sub"), "a.bin");
        using var held = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

        var found = new FileUnlockerAndWingetService().FindLocks(folder);

        Assert.Null(found.Problem);
        Assert.Contains(found.Processes, p => p.Pid == Environment.ProcessId);
        Assert.NotNull(new FileUnlockerAndWingetService().FindLocks(Dir("empty")).Problem);
    }

    [Fact]
    public void A_placeholder_driver_date_is_not_an_age() =>
        Assert.Equal(("Unknown", 0, false), DriverAndWindowsUpdateService.ParseWmiDriverDate("19680718000000.000000-000"));

    [Theory]
    [InlineData("/I{0F1A2B3C-0000-0000-0000-000000000000}", "/X{0F1A2B3C-0000-0000-0000-000000000000}")]
    [InlineData("/i {GUID} /qb", "/X {GUID} /qb")]
    [InlineData("/X{GUID}", "/X{GUID}")]
    public void Msi_entries_uninstall_instead_of_opening_repair(string registered, string run) =>
        Assert.Equal(run, AppUninstallerAndLeftoverService.RemoveInsteadOfRepair(registered));

    [Fact]
    public void Firewall_rules_are_read_from_their_registry_text()
    {
        Assert.Equal(new SystemReference("Acme", @"C:\a\acme.exe"),
            WindowsLeftoverSystem.ParseFirewallRule(@"v2.30|Action=Allow|App=C:\a\acme.exe|Name=Acme|"));
        Assert.Null(WindowsLeftoverSystem.ParseFirewallRule(@"v2.30|App=C:\a\b.exe|Name=@app.dll,-1|"));
        Assert.Null(WindowsLeftoverSystem.ParseFirewallRule("v2.30|Name=Ports|"));
    }
}
