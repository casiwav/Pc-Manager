using System.IO;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

/// <summary>What is found, on a made-up PC in a temp folder.</summary>
public sealed class CleanPlacesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fosheptic-places-").FullName;
    private readonly CleanRoots _at;

    public CleanPlacesTests()
    {
        string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;
        _at = new CleanRoots(
            Dir("Users", "x", "AppData", "Local"), Dir("Users", "x", "AppData", "LocalLow"), Dir("Users", "x", "AppData", "Roaming"),
            Dir("ProgramData"), Dir("Windows"), _root, Dir("Users", "x"), [Dir("Users", "x", "AppData", "Local", "Temp")],
            Dir("Steam"), Dir("FiveM.app"));
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string Add(string root, params string[] parts)
    {
        var file = Path.Combine([root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[100]);
        return file;
    }

    private void AddProfile(string root, params string[] folder)
    {
        foreach (var name in new[] { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache" }) Add(root, [.. folder, name, "f"]);
        foreach (var name in new[] { "Cookies", "History", "Login Data", "Bookmarks", "Preferences", "Web Data" }) Add(root, [.. folder, name]);
        foreach (var name in new[] { "Local Storage", "IndexedDB", "Session Storage", "Service Worker" }) Add(root, [.. folder, name, "f"]);
    }

    private IReadOnlyList<CleanSource> Found() => CleanPlaces.Discover(_at);
    private bool Covers(string file) => Found().Any(s => file.StartsWith(s.Path + "\\", StringComparison.OrdinalIgnoreCase) && s.Files is null);

    [Theory]
    [InlineData(@"Google\Chrome\User Data", "Google Chrome")]
    [InlineData(@"BraveSoftware\Brave-Browser\User Data", "Brave")]
    [InlineData(@"Microsoft\Edge\User Data", "Microsoft Edge")]
    [InlineData(@"Vivaldi\User Data", "Vivaldi")]
    public void Every_profile_of_a_browser_is_found_and_nothing_personal_in_it(string data, string name)
    {
        Add(_at.Local, data, "Local State");
        Add(_at.Local, data, "lockfile");
        Add(_at.Local, data, "component_crx_cache", "f");
        AddProfile(_at.Local, data, "Default");
        AddProfile(_at.Local, data, "Profile 3");

        var found = Found().Where(s => s.Group == CleanGroupKind.BrowserCache).ToList();
        Assert.Equal(9, found.Count); // four per profile and the one next to them
        Assert.All(found, s => Assert.Equal(name, s.Name));
        Assert.All(found, s => Assert.EndsWith(@"User Data\lockfile", s.LockFile));
        foreach (var personal in new[] { "Cookies", "History", "Login Data", "Bookmarks", "Web Data", @"Local Storage\f", @"IndexedDB\f", @"Service Worker\f" })
            Assert.False(Covers(Path.Combine(_at.Local, data, "Default", personal)), personal);
    }

    [Fact]
    public void Apps_built_like_a_browser_are_found_without_being_listed_anywhere()
    {
        AddProfile(_at.Roaming, "discord");
        Add(_at.Roaming, "discord", "Local State");
        AddProfile(_at.Local, "Some Vendor", "Unknown App", "EBWebView", "Default");
        AddProfile(_at.Local, "Packages", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0", "LocalCache", "Spotify", "Browser");

        var names = Found().Where(s => s.Group == CleanGroupKind.AppCache && Directory.Exists(s.Path)).Select(s => s.Name).Distinct().Order().ToList();
        Assert.Equal(["Discord", "Spotify", "Unknown App"], names);
    }

    [Fact]
    public void A_folder_that_only_happens_to_be_called_Cache_is_left_alone()
    {
        var file = Add(_at.Roaming, "My Notes", "Cache", "notes.db");
        Assert.False(Covers(file));
    }

    [Fact]
    public void What_programs_leave_in_known_places_is_covered()
    {
        string[] files =
        [
            Add(_at.Temp[0], "a.tmp"),
            Add(_at.Windows, "Temp", "a.tmp"),
            Add(_at.Windows, "SoftwareDistribution", "Download", "a.cab"),
            Add(_at.Windows, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache", "a"),
            Add(_at.Windows, "Logs", "CBS", "CbsPersist.cab"),
            Add(_at.Windows, "LiveKernelReports", "a.dmp"),
            Add(_at.ProgramData, "USOShared", "Logs", "a.etl"),
            Add(_at.Local, "Mozilla", "Firefox", "Profiles", "abc.default", "cache2", "a"),
            Add(_at.Local, "NVIDIA", "DXCache", "a"),
            Add(_at.LocalLow, "NVIDIA", "DXCache", "a"),
            Add(_at.Local, "pip", "cache", "a"),
            Add(_at.Local, "Packages", "Python_1", "LocalCache", "Local", "pip", "cache", "a"),
            Add(_at.Local, "Microsoft", "Terminal Server Client", "Cache", "a"),
            Add(_at.Local, "Packages", "App_1", "TempState", "a"),
            Add(_at.Steam!, "appcache", "httpcache", "a"),
            Add(_at.FiveM!, "data", "server-cache-priv", "a"),
            Add(_root, "Windows.old", "a"),
            Add(_root, "$WinREAgent", "a"),
            Add(_root, "AMD", "a")
        ];
        Assert.All(files, f => Assert.True(Covers(f), f));
    }

    [Fact]
    public void What_must_stay_is_never_covered()
    {
        string[] files =
        [
            Add(_at.ProgramData, "Package Cache", "{1}", "setup.msi"),
            Add(_at.Local, "Package Cache", "{1}", "setup.msi"),
            Add(_at.Profile, ".nuget", "packages", "a"),
            Add(_at.Profile, ".cache", "models", "a"),
            Add(_at.Profile, "Documents", "a.docx"),
            Add(_at.Profile, "Downloads", "a.zip"),
            Add(_at.Profile, "Saved Games", "a.sav"),
            Add(_at.FiveM!, "data", "nui-storage", "login"),
            Add(_at.FiveM!, "data", "game-storage", "x"),
            Add(_at.Local, "Mozilla", "Firefox", "Profiles", "abc.default", "places.sqlite"),
            Add(_at.Windows, "System32", "a.dll"),
            Add(_at.Windows, "notepad.exe"),
            Add(_at.Windows, "Prefetch", "a.pf")
        ];
        Assert.All(files, f => Assert.False(Covers(f), f));
    }

    [Fact]
    public void The_last_check_refuses_drives_personal_folders_and_the_roots_themselves()
    {
        CleanSource At(string path, bool whole = false) => new("x", CleanGroupKind.AppCache, "x", path, TimeSpan.Zero) { WholeFolder = whole };
        foreach (var path in new[]
                 {
                     @"C:\", @"C:\Users", _at.Profile, _at.Local, _at.Windows, _at.ProgramData, Path.Combine(_at.Profile, "Documents", "x"),
                     Path.Combine(_at.Windows, "System32", "x"), Path.Combine(_at.Local, "Google", "Chrome", "User Data", "Default", "Cookies")
                 })
            Assert.False(CleanPlaces.IsSafe(At(path, whole: true), _at), path);
        Assert.True(CleanPlaces.IsSafe(At(Path.Combine(_at.Local, "pip", "cache")), _at));
        Assert.False(CleanPlaces.IsSafe(At(@"D:\Games"), _at));
        Assert.True(CleanPlaces.IsSafe(new("t", CleanGroupKind.TemporaryFiles, "t", @"D:\Temp", TimeSpan.Zero), _at));
    }
}
