using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class GuidedCleanTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fosheptic-guided-").FullName;
    private readonly FakeBin _bin = new();
    private readonly FakeApps _apps = new();
    private bool _updateWaits;

    public void Dispose() => Directory.Delete(_root, true);

    private sealed class FakeBin : IRecycleBin
    {
        internal long Bytes;
        internal int Items;
        internal int Emptied;
        public (long Bytes, int Items) Query() => (Bytes, Items);
        public bool Empty() { Emptied++; Bytes = 0; Items = 0; return true; }
    }

    private sealed class FakeApps : IOpenApps
    {
        internal readonly HashSet<string> Running = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, string> Holders = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> Closed = [];
        internal bool Refuses;

        public bool IsRunning(string process) => Running.Contains(process);
        public string? HolderOf(string file, string app) => Holders.TryGetValue(file, out var p) && Running.Contains(p) ? p : null;
        public bool CanClose(string process) => process != "helper";
        public bool Close(string process)
        {
            Closed.Add(process);
            if (!Refuses) Running.Remove(process);
            return !Refuses;
        }
    }

    private string AddFile(string folder, string name, int size, TimeSpan age)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, folder)).FullName;
        var path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        File.SetCreationTimeUtc(path, DateTime.UtcNow - age);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
        return path;
    }

    private CleanSource Source(string id, CleanGroupKind group, string folder, TimeSpan? age = null, string? owner = null) =>
        new(id, group, id, Path.Combine(_root, folder), age ?? TimeSpan.Zero, owner);

    private GuidedCleanService Service(params CleanSource[] sources) => new(() => sources, _bin, _apps, updateWaits: () => _updateWaits);

    private static IReadOnlyList<CleanGroupPreview> Preview(GuidedCleanService service, string[]? exclusions = null) =>
        service.Preview(false, exclusions, TestContext.Current.CancellationToken);

    private static GuidedCleanResult Clean(GuidedCleanService service, CleanGroupKind[] groups) =>
        service.Clean(groups, token: TestContext.Current.CancellationToken);

    [Fact]
    public void Preview_counts_exactly_what_the_clean_deletes_and_keeps_recent_files()
    {
        var old = AddFile("temp", @"a\old.tmp", 300, TimeSpan.FromDays(3));
        var fresh = AddFile("temp", @"a\fresh.tmp", 500, TimeSpan.FromHours(1));
        // Unpacked today from an archive: old write time, new creation time.
        var unpacked = AddFile("temp", "unpacked.dll", 700, TimeSpan.FromDays(3));
        File.SetCreationTimeUtc(unpacked, DateTime.UtcNow);
        var service = Service(Source("t", CleanGroupKind.TemporaryFiles, "temp", TimeSpan.FromHours(24)));

        var group = Assert.Single(Preview(service));
        Assert.Equal((300L, 1), (group.Bytes, group.Files));
        Assert.Equal(2, group.Sources[0].KeptRecent);

        var result = Clean(service, [CleanGroupKind.TemporaryFiles]);
        Assert.Equal((300L, 1), (result.FreedBytes, result.DeletedFiles));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(unpacked));
    }

    [Fact]
    public void Clean_touches_only_the_ticked_groups()
    {
        var temp = AddFile("temp", "x", 10, TimeSpan.FromDays(9));
        var shader = AddFile("shader", "y", 10, TimeSpan.FromDays(9));
        _bin.Items = 4;
        _bin.Bytes = 900;
        var service = Service(
            Source("t", CleanGroupKind.TemporaryFiles, "temp"),
            Source("s", CleanGroupKind.ShaderCache, "shader"));

        Clean(service, [CleanGroupKind.TemporaryFiles]);

        Assert.False(File.Exists(temp));
        Assert.True(File.Exists(shader));
        Assert.Equal(0, _bin.Emptied);
    }

    [Fact]
    public void A_folder_known_to_two_cleaners_is_counted_once()
    {
        AddFile("dx", "a", 100, TimeSpan.FromDays(1));
        var service = Service(
            Source("one", CleanGroupKind.ShaderCache, "dx"),
            Source("two", CleanGroupKind.ShaderCache, @"DX\"));

        Assert.Equal(100, Assert.Single(Preview(service)).Bytes);
    }

    [Fact]
    public void Running_apps_are_skipped_in_preview_and_again_in_the_clean()
    {
        var file = AddFile("chrome", "a", 100, TimeSpan.FromDays(1));
        _apps.Running.Add("chrome");
        var service = Service(Source("Chrome", CleanGroupKind.BrowserCache, "chrome", owner: "chrome"));

        var group = Assert.Single(Preview(service));
        Assert.Equal((0, false), (group.Files, group.SelectedByDefault));
        Assert.Equal(new CleanOpenApp("Chrome", 100, 1, true), Assert.Single(group.OpenApps));

        _apps.Running.Clear();
        Assert.Equal(1, Assert.Single(Preview(service)).Files);

        _apps.Running.Add("chrome"); // opened between preview and clean
        var result = Clean(service, [CleanGroupKind.BrowserCache]);
        Assert.Equal(["Chrome"], result.SkippedRunningApps);
        Assert.Empty(_apps.Closed); // nothing is closed unless the user asked for it
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void An_open_program_the_user_ticks_is_closed_and_its_cache_goes_as_well()
    {
        var chrome = AddFile("chrome", "a", 100, TimeSpan.FromDays(1));
        var discord = AddFile("discord", "b", 50, TimeSpan.FromDays(1));
        _apps.Running.UnionWith(["chrome", "Discord", "helper"]);
        _apps.Holders["lock"] = "Discord";
        var service = Service(
            Source("Chrome", CleanGroupKind.BrowserCache, "chrome", owner: "chrome"),
            Source("Discord", CleanGroupKind.AppCache, "discord") with { LockFile = "lock" },
            Source("Steam", CleanGroupKind.AppCache, "chrome2", owner: "helper"));
        AddFile("chrome2", "c", 10, TimeSpan.FromDays(1));

        var preview = Preview(service);
        Assert.False(preview.SelectMany(g => g.OpenApps).Single(a => a.Name == "Steam").CanClose);

        // Discord is ticked, its group is not: the tick on the program is enough.
        var result = service.Clean([], closeApps: ["Discord", "Steam"], token: TestContext.Current.CancellationToken);
        Assert.Equal(["Discord"], _apps.Closed);
        Assert.False(File.Exists(discord));
        Assert.True(File.Exists(chrome));
        Assert.Equal(50, result.FreedBytes);
        Assert.Equal(["Steam"], result.SkippedRunningApps);
    }

    [Fact]
    public void A_program_that_refuses_to_close_keeps_its_cache_and_is_named()
    {
        var file = AddFile("code", "a", 100, TimeSpan.FromDays(1));
        _apps.Running.Add("Code");
        _apps.Refuses = true;
        var service = Service(Source("VS Code", CleanGroupKind.AppCache, "code", owner: "Code"));
        var result = service.Clean([CleanGroupKind.AppCache], closeApps: ["VS Code"], token: TestContext.Current.CancellationToken);
        Assert.Equal(["VS Code"], result.SkippedRunningApps);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task A_file_that_is_free_again_a_moment_later_is_deleted_after_all()
    {
        var file = AddFile("temp", "busy", 100, TimeSpan.FromDays(9));
        var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(250, TestContext.Current.CancellationToken); hold.Dispose(); }, TestContext.Current.CancellationToken);
        var result = Clean(Service(Source("t", CleanGroupKind.TemporaryFiles, "temp")), [CleanGroupKind.TemporaryFiles]);
        await release;
        Assert.Equal((100L, 1, 0), (result.FreedBytes, result.DeletedFiles, result.SkippedFiles));
    }

    [Fact]
    public void The_file_system_names_the_process_that_holds_a_file()
    {
        var file = AddFile("app", "lockfile", 1, TimeSpan.Zero);
        var apps = new WindowsOpenApps();
        Assert.Null(apps.HolderOf(file, "x"));
        Assert.Null(apps.HolderOf(file + "-missing", "x"));

        using var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
            $"-NoProfile -Command \"$f=[IO.File]::Open('{file}','Open','Read','None'); [Console]::Out.WriteLine('ok'); [void][Console]::In.ReadLine()\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true })!;
        try
        {
            Assert.Equal("ok", other.StandardOutput.ReadLine());
            Assert.Equal([other.Id], WindowsOpenApps.ProcessesUsing(file));
            Assert.Equal("powershell", apps.HolderOf(file, "x"), ignoreCase: true);
        }
        finally
        {
            other.StandardInput.WriteLine();
            other.WaitForExit(5000);
        }
    }

    [Fact]
    public void Update_files_stay_while_Windows_waits_for_a_restart()
    {
        var file = AddFile("Download", "a.cab", 100, TimeSpan.FromDays(9));
        var service = Service(Source("win-update-download", CleanGroupKind.WindowsUpdate, "Download"));
        _updateWaits = true;
        var group = Assert.Single(Preview(service));
        Assert.Equal((0, 100L), (group.Files, group.WaitingBytes));
        Assert.True(Clean(service, [CleanGroupKind.WindowsUpdate]).WaitsForRestart);
        Assert.True(File.Exists(file));

        _updateWaits = false;
        Clean(service, [CleanGroupKind.WindowsUpdate]);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Protected_shader_caches_are_shown_with_their_size_and_only_an_own_tick_deletes_them()
    {
        var file = AddFile("DXCache", "a", 100, TimeSpan.FromDays(9));
        var service = Service(Source("shader", CleanGroupKind.ShaderCache, "DXCache"));
        var group = Assert.Single(service.Preview(true, token: TestContext.Current.CancellationToken));
        Assert.Equal((100L, true, false), (group.Bytes, group.Protected, group.SelectedByDefault));

        service.Clean([CleanGroupKind.ShaderCache], protectGameShaderCaches: true, token: TestContext.Current.CancellationToken);
        Assert.True(File.Exists(file));
        Clean(service, [CleanGroupKind.ShaderCache]);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Named_files_go_and_everything_else_in_that_folder_stays()
    {
        var thumbs = AddFile("Explorer", "thumbcache_96.db", 100, TimeSpan.Zero);
        var other = AddFile("Explorer", "settings.dat", 100, TimeSpan.FromDays(9));
        var deeper = AddFile(@"Explorer\sub", "thumbcache_1.db", 100, TimeSpan.FromDays(9));
        var service = Service(Source("thumbs", CleanGroupKind.WindowsCache, "Explorer") with { Files = ["thumbcache_*.db"] });
        Assert.Equal(1, Assert.Single(Preview(service)).Files);
        Clean(service, [CleanGroupKind.WindowsCache]);
        Assert.False(File.Exists(thumbs));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(deeper));
    }

    [Fact]
    public void An_old_Windows_goes_with_its_folder_and_links_but_never_what_they_point_to()
    {
        var outside = AddFile("Users", "photo.jpg", 50, TimeSpan.FromDays(9));
        var old = AddFile(@"Windows.old\Windows", "x.dll", 100, TimeSpan.FromDays(9));
        File.SetAttributes(old, FileAttributes.ReadOnly | FileAttributes.Hidden);
        var root = Path.Combine(_root, "Windows.old");
        var link = Path.Combine(root, "Documents and Settings");
        using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                   $"/c mklink /J \"{link}\" \"{Path.GetDirectoryName(outside)}\"") { CreateNoWindow = true, UseShellExecute = false })!)
            mk.WaitForExit();
        Assert.True(Directory.Exists(link));

        Clean(Service(Source("win-old", CleanGroupKind.SetupLeftovers, "Windows.old") with { WholeFolder = true }), [CleanGroupKind.SetupLeftovers]);

        Assert.False(Directory.Exists(root));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Files_Windows_owns_are_deleted_with_the_backup_right()
    {
        if (!Environment.IsPrivilegedProcess) return; // the build server runs as administrator, a developer usually does not
        var file = AddFile("Windows.old", "owned.dll", 100, TimeSpan.FromDays(9));
        var security = new FileInfo(file).GetAccessControl();
        security.SetAccessRuleProtection(true, false);
        security.SetAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
            System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        new FileInfo(file).SetAccessControl(security);
        var folder = new DirectoryInfo(Path.GetDirectoryName(file)!);
        var folderSecurity = folder.GetAccessControl();
        folderSecurity.SetAccessRuleProtection(true, false);
        folderSecurity.SetAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
            System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        folder.SetAccessControl(folderSecurity);

        var result = Clean(Service(Source("win-old", CleanGroupKind.SetupLeftovers, "Windows.old") with { WholeFolder = true }), [CleanGroupKind.SetupLeftovers]);
        Assert.Equal(1, result.DeletedFiles);
        Assert.False(Directory.Exists(folder.FullName));
    }

    [Fact]
    public void Only_the_chosen_folders_are_cleaned_on_the_cache_page()
    {
        var a = AddFile("a", "x", 10, TimeSpan.FromDays(9));
        var b = AddFile("b", "x", 10, TimeSpan.FromDays(9));
        var service = Service(Source("a", CleanGroupKind.AppCache, "a"), Source("b", CleanGroupKind.AppCache, "b"));
        service.Clean([CleanGroupKind.AppCache], token: TestContext.Current.CancellationToken,
            onlyPaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(_root, "a") });
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b));
    }

    [Fact]
    public void Files_in_use_are_reported_as_skipped_and_not_as_freed()
    {
        var file = AddFile("temp", "locked", 100, TimeSpan.FromDays(9));
        using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var result = Clean(Service(Source("t", CleanGroupKind.TemporaryFiles, "temp")), [CleanGroupKind.TemporaryFiles]);
        Assert.Equal((0L, 0, 1), (result.FreedBytes, result.DeletedFiles, result.SkippedFiles));
        Assert.Equal([file], result.InUse);
        Assert.Equal(100, result.InUseBytes);
    }

    [Fact]
    public void Folder_links_are_never_followed()
    {
        var outside = AddFile("outside", "keep.txt", 50, TimeSpan.FromDays(9));
        Directory.CreateDirectory(Path.Combine(_root, "temp"));
        var link = Path.Combine(_root, "temp", "link");
        using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                   $"/c mklink /J \"{link}\" \"{Path.GetDirectoryName(outside)}\"") { CreateNoWindow = true, UseShellExecute = false })!)
            mk.WaitForExit();
        Assert.True(Directory.Exists(link));

        var service = Service(
            Source("t", CleanGroupKind.TemporaryFiles, "temp"),
            Source("l", CleanGroupKind.AppCache, @"temp\link"));
        Assert.Empty(Preview(service));
        Clean(service, [CleanGroupKind.TemporaryFiles, CleanGroupKind.AppCache]);
        Assert.True(File.Exists(outside));
        Directory.Delete(link);
    }

    [Fact]
    public void Exclusions_and_cancel_are_respected()
    {
        var kept = AddFile("temp", @"Discord\a", 10, TimeSpan.FromDays(9));
        var service = Service(Source("t", CleanGroupKind.TemporaryFiles, "temp"));
        Assert.Empty(Preview(service, ["Discord"]));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = service.Clean([CleanGroupKind.TemporaryFiles, CleanGroupKind.RecycleBin], token: cts.Token);
        Assert.True(result.Cancelled);
        Assert.Equal(0, _bin.Emptied);
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void Costly_groups_start_unticked()
    {
        Assert.False(GuidedCleanService.IsSelectedByDefault(CleanGroupKind.ShaderCache));
        Assert.False(GuidedCleanService.IsSelectedByDefault(CleanGroupKind.DeveloperCache));
        Assert.False(GuidedCleanService.IsSelectedByDefault(CleanGroupKind.RecycleBin));
        Assert.False(GuidedCleanService.IsSelectedByDefault(CleanGroupKind.SetupLeftovers));
        Assert.False(GuidedCleanService.IsSelectedByDefault(CleanGroupKind.GameDownloads));
        Assert.True(GuidedCleanService.IsSelectedByDefault(CleanGroupKind.TemporaryFiles));
    }

    [Fact]
    public void Real_targets_stay_inside_cache_temp_and_report_folders()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var source in CleanPlaces.Discover())
        {
            var path = source.Path;
            Assert.DoesNotContain(@"\Documents", path, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"\Downloads", path, StringComparison.OrdinalIgnoreCase);
            Assert.False(path.Equals(profile, StringComparison.OrdinalIgnoreCase));
            if (source.Group == CleanGroupKind.TemporaryFiles) Assert.Equal(CleanPlaces.TempGrace, source.MinimumAge);
            if (source.Group == CleanGroupKind.WindowsUpdate) Assert.Equal(CleanPlaces.UpdateGrace, source.MinimumAge);
        }
    }

    [Fact]
    public void History_keeps_the_newest_and_survives_a_damaged_file()
    {
        var path = Path.Combine(_root, "history.json");
        var store = new CleanHistoryStore(path);
        Assert.Empty(store.Load());
        for (var i = 0; i < CleanHistoryStore.MaxEntries + 5; i++)
            store.Add(new(DateTimeOffset.UnixEpoch.AddDays(i), i, 1));
        Assert.Equal(CleanHistoryStore.MaxEntries, store.Load().Count);
        Assert.Equal(CleanHistoryStore.MaxEntries + 4, store.Load()[0].FreedBytes);
        File.WriteAllText(path, "{ broken");
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Panel_asks_before_the_recycle_bin_and_shows_the_real_result()
    {
        AddFile("temp", "x", 2048, TimeSpan.FromDays(9));
        _bin.Items = 2;
        _bin.Bytes = 1024;
        WpfHost.Run(() =>
        {
            UiText.IsTurkish = false;
            var service = Service(Source("t", CleanGroupKind.TemporaryFiles, "temp"));
            var panel = new GuidedCleanPanel(service, new CleanHistoryStore(Path.Combine(_root, "h.json")));
            var main = (Button)panel.FindName("MainButton")!;
            var amount = (TextBlock)panel.FindName("AmountText")!;
            Assert.Equal(GuidedCleanState.Idle, panel.State);

            panel.ShowPreview(Preview(service));
            Assert.Equal("2.0 KB", amount.Text); // the bin is listed but not ticked
            Assert.Equal(2, panel.Groups.Count);

            panel.Groups[0].IsSelected = false;
            Assert.False(main.IsEnabled);
            panel.Groups[1].IsSelected = true;
            main.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(GuidedCleanState.ConfirmBin, panel.State);
            Assert.Equal(0, _bin.Emptied);

            // A language change keeps the ticks.
            UiText.IsTurkish = true;
            panel.ApplyLanguage();
            Assert.Equal("Geri Dönüşüm Kutusu", panel.Groups[1].Title);
            Assert.False(panel.Groups[0].IsSelected);
            Assert.True(panel.Groups[1].IsSelected);
            UiText.IsTurkish = false;

            panel.ShowResult(Clean(service, [CleanGroupKind.TemporaryFiles]));
            Assert.Equal("2.0 KB", amount.Text);
        });
    }

    [Fact]
    public void Panel_offers_open_programs_and_the_restart_for_what_is_in_use()
    {
        AddFile("chrome", "a", 1024, TimeSpan.FromDays(1));
        var locked = AddFile("temp", "locked", 2048, TimeSpan.FromDays(9));
        _apps.Running.Add("chrome");
        WpfHost.Run(() =>
        {
            UiText.IsTurkish = false;
            var service = Service(
                Source("Chrome", CleanGroupKind.BrowserCache, "chrome", owner: "chrome"),
                Source("t", CleanGroupKind.TemporaryFiles, "temp"));
            var panel = new GuidedCleanPanel(service, new CleanHistoryStore(Path.Combine(_root, "h.json")));
            var amount = (TextBlock)panel.FindName("AmountText")!;
            var card = (FrameworkElement)panel.FindName("OpenAppCard")!;
            panel.ShowPreview(Preview(service));

            Assert.Equal(Visibility.Visible, card.Visibility);
            Assert.False(panel.OpenApps[0].IsSelected); // closing somebody's program is never the default
            Assert.Equal("2.0 KB", amount.Text);
            panel.OpenApps[0].IsSelected = true;
            Assert.Equal("3.0 KB", amount.Text);

            using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
            panel.ShowResult(Clean(service, [CleanGroupKind.TemporaryFiles]));
            Assert.Equal(Visibility.Collapsed, card.Visibility);
            var second = (Button)panel.FindName("SecondButton")!;
            Assert.Equal(Visibility.Visible, second.Visibility);
            Assert.Equal("Delete the rest at restart", second.Content);
            Assert.Contains("in use", ((TextBlock)panel.FindName("NoteText")!).Text);
        });
    }
}
