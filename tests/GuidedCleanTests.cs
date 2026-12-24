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

    public void Dispose() => Directory.Delete(_root, true);

    private sealed class FakeBin : IRecycleBin
    {
        internal long Bytes;
        internal int Items;
        internal int Emptied;
        public (long Bytes, int Items) Query() => (Bytes, Items);
        public bool Empty() { Emptied++; Bytes = 0; Items = 0; return true; }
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

    private GuidedCleanService Service(params CleanSource[] sources) => new(() => sources, _bin, _ => false);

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
        var open = true;
        var service = new GuidedCleanService(
            () => [Source("Chrome", CleanGroupKind.BrowserCache, "chrome", owner: "chrome")], _bin, _ => open);

        var group = Assert.Single(Preview(service));
        Assert.Equal((0, false), (group.Files, group.SelectedByDefault));
        Assert.Equal(["Chrome"], group.SkippedRunningApps);

        open = false;
        Assert.Equal(1, Assert.Single(Preview(service)).Files);

        open = true; // opened between preview and clean
        var result = Clean(service, [CleanGroupKind.BrowserCache]);
        Assert.Equal(["Chrome"], result.SkippedRunningApps);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Files_in_use_are_reported_as_skipped_and_not_as_freed()
    {
        var file = AddFile("temp", "locked", 100, TimeSpan.FromDays(9));
        using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var result = Clean(Service(Source("t", CleanGroupKind.TemporaryFiles, "temp")), [CleanGroupKind.TemporaryFiles]);
        Assert.Equal((0L, 0, 1), (result.FreedBytes, result.DeletedFiles, result.SkippedFiles));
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
        Assert.True(GuidedCleanService.IsSelectedByDefault(CleanGroupKind.TemporaryFiles));
    }

    [Fact]
    public void Real_targets_stay_inside_cache_temp_and_report_folders()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var source in GuidedCleanService.DiscoverSources())
        {
            var path = source.Path;
            Assert.DoesNotContain(@"\Documents", path, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"\Downloads", path, StringComparison.OrdinalIgnoreCase);
            Assert.False(path.Equals(profile, StringComparison.OrdinalIgnoreCase));
            if (source.Group == CleanGroupKind.TemporaryFiles) Assert.Equal(GuidedCleanService.TempGrace, source.MinimumAge);
            if (source.Group == CleanGroupKind.WindowsUpdate) Assert.Equal(GuidedCleanService.UpdateGrace, source.MinimumAge);
            if (source.Group == CleanGroupKind.BrowserCache) Assert.NotNull(source.OwnerProcess);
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
}
