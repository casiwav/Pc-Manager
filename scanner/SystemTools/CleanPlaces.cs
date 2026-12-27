using System.IO;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>The folders everything else is found in. Tests point them at a temp folder.</summary>
internal sealed record CleanRoots(
    string Local,
    string LocalLow,
    string Roaming,
    string ProgramData,
    string Windows,
    string SystemDrive,
    string Profile,
    IReadOnlyList<string> Temp,
    string? Steam = null,
    string? FiveM = null)
{
    internal static CleanRoots Current()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        // TEMP can be moved to another drive; the usual folder still fills up then.
        var temp = new[] { System.IO.Path.GetTempPath(), System.IO.Path.Combine(local, "Temp") };
        return new CleanRoots(
            local,
            System.IO.Path.Combine(profile, "AppData", "LocalLow"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            windows,
            System.IO.Path.GetPathRoot(windows) ?? @"C:\",
            profile,
            temp,
            ReadUserValue(@"Software\Valve\Steam", "SteamPath"),
            ReadUserValue(@"Software\CitizenFX\FiveM", "Last Run Location") ?? System.IO.Path.Combine(local, "FiveM", "FiveM.app"));
    }

    private static string? ReadUserValue(string key, string name)
    {
        try
        {
            using var opened = Registry.CurrentUser.OpenSubKey(key);
            return opened?.GetValue(name) as string is { Length: > 3 } value ? value.Replace('/', '\\') : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}

/// <summary>
/// Every place the app may clean, in one list: "Clean my PC", the cache page, Smart Care and the boost all read it.
/// Known folders are written down; the caches of browsers and of apps built like one (Discord, Spotify, Steam, launchers…)
/// are recognised by their folder layout, so a program nobody listed here is found as well.
/// Not here on purpose: anything with sign-ins, history, saved games or offline data of websites, the "Package Cache"
/// (needed to repair or remove programs) and packages that projects use directly (.nuget\packages).
/// </summary>
internal static class CleanPlaces
{
    /// <summary>Installers and running programs keep working files in temp folders, so a day of grace is kept.</summary>
    internal static readonly TimeSpan TempGrace = TimeSpan.FromHours(24);

    /// <summary>
    /// An update may still be downloading or being unpacked. One that waits for a restart is not touched at all,
    /// whatever its age: see <see cref="GuidedCleanService"/>.
    /// </summary>
    internal static readonly TimeSpan UpdateGrace = TimeSpan.FromDays(2);

    /// <summary>Logs of the last days are what somebody reads when something has just gone wrong.</summary>
    internal static readonly TimeSpan LogGrace = TimeSpan.FromDays(2);

    // What a Chromium profile rebuilds by itself. "Service Worker" and "Shared Dictionary" stay out: sites keep offline data there.
    private static readonly string[] ChromiumCaches =
    [
        "Cache", "Code Cache", "GPUCache", "GPUPersistentCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
        "GrShaderCache", "GraphiteDawnCache", "ShaderCache", "Media Cache", "Application Cache",
        "component_crx_cache", "extensions_crx_cache", @"Crashpad\reports"
    ];

    // Two of these next to each other are only found in a Chromium profile.
    private static readonly string[] ChromiumMarks =
        ["Code Cache", "GPUCache", "Local Storage", "Session Storage", "Network", "Preferences", "Local State", "blob_storage"];

    private static readonly (string Path, string Name)[] Browsers =
    [
        (@"\Google\Chrome\User Data", "Google Chrome"),
        (@"\Google\Chrome Beta\User Data", "Google Chrome Beta"),
        (@"\Google\Chrome SxS\User Data", "Google Chrome Canary"),
        (@"\Microsoft\Edge\User Data", "Microsoft Edge"),
        (@"\Microsoft\Edge Beta\User Data", "Microsoft Edge Beta"),
        (@"\BraveSoftware\Brave-Browser\User Data", "Brave"),
        (@"\BraveSoftware\Brave-Browser-Nightly\User Data", "Brave Nightly"),
        (@"\Opera Software\Opera GX Stable", "Opera GX"),
        (@"\Opera Software\Opera Stable", "Opera"),
        (@"\Vivaldi\User Data", "Vivaldi"),
        (@"\Yandex\YandexBrowser\User Data", "Yandex Browser"),
        (@"\Chromium\User Data", "Chromium"),
        (@"\Arc\User Data", "Arc")
    ];

    private static readonly (string Folder, string Name, string Process)[] FirefoxFamily =
    [
        (@"Mozilla\Firefox\Profiles", "Firefox", "firefox"),
        (@"librewolf\Profiles", "LibreWolf", "librewolf"),
        (@"Waterfox\Profiles", "Waterfox", "waterfox"),
        (@"Floorp\Profiles", "Floorp", "floorp"),
        (@"zen\Profiles", "Zen Browser", "zen"),
        (@"Thunderbird\Profiles", "Thunderbird", "thunderbird")
    ];

    private static readonly Dictionary<string, string> AppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["discord"] = "Discord",
        ["discordptb"] = "Discord PTB",
        ["discordcanary"] = "Discord Canary",
        ["Code"] = "VS Code",
        ["Code - Insiders"] = "VS Code Insiders",
        ["SpotifyMusic"] = "Spotify",
        ["MSTeams"] = "Microsoft Teams",
        ["EpicGamesLauncher"] = "Epic Games",
        ["com.epicgames.eglv2"] = "Epic Games",
        ["Social Club"] = "Rockstar Games",
        ["Claude-Data"] = "Claude",
        ["RobloxStudio"] = "Roblox Studio"
    };

    // Folder names that say nothing about whose cache it is.
    private static readonly HashSet<string> NamelessFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "User Data", "EBWebView", "WebView2", "WebView", "Default", "Browser", "BrowserCache", "CefCache", "cef", "cefcache",
        "htmlcache", "webcache", "Launcher", "Renderer", "Saved", "Cache", "Data", "app", "LocalCache", "LocalState",
        "Local", "Roaming", "LocalLow", "AC", "Partitions", "Storage"
    };

    // Big trees that hold programs, or that are listed one by one below.
    private static readonly HashSet<string> NotSearched = new(StringComparer.OrdinalIgnoreCase)
    {
        "Temp", "Packages", "Programs", "node_modules", "WindowsApps", "Package Cache", "Extensions", "Service Worker",
        "IndexedDB", "Local Storage", "INetCache", "D3DSCache", "DXCache", "pip", "npm-cache", "NuGet"
    };

    private static readonly string[] NeverInside =
    [
        "Cookies", "Login Data", "History", "Bookmarks", "Web Data", "places.sqlite", "logins.json", "key4.db",
        "Local Storage", "Session Storage", "IndexedDB", "Sync Data", "Extension Cookies", "Saved Games", "Service Worker",
        "System32", "SysWOW64", "WinSxS", "Package Cache", "winevt", "Prefetch"
    ];

    internal static IReadOnlyList<CleanSource> Discover(CleanRoots? roots = null)
    {
        var at = roots ?? CleanRoots.Current();
        var list = new List<CleanSource>();
        AddTemporary(list, at);
        AddWindows(list, at);
        AddReports(list, at);
        AddBrowsersAndApps(list, at);
        AddDeveloper(list, at);
        AddShaders(list, at);
        AddGames(list, at);
        AddSetupLeftovers(list, at);
        return list.Where(s => IsSafe(s, at)).ToList();
    }

    /// <summary>The last check before a folder is listed at all: never a personal folder, a drive or a place with sign-ins.</summary>
    internal static bool IsSafe(CleanSource source, CleanRoots at)
    {
        string path;
        try { path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }

        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        // "C:\AMD" and "D:\Temp" are as short as it gets, and only for folders that are named in the list below.
        var mayBeShort = source.WholeFolder || source.Files is not null ||
                         (source.Group == CleanGroupKind.TemporaryFiles && parts[^1].Equals("Temp", StringComparison.OrdinalIgnoreCase));
        if (parts.Length < (mayBeShort ? 2 : 3)) return false;
        if (parts.Any(p => NeverInside.Contains(p, StringComparer.OrdinalIgnoreCase))) return false;

        foreach (var root in new[] { at.Local, at.LocalLow, at.Roaming, at.ProgramData, at.Windows, at.Profile })
        {
            // Single named files (MEMORY.DMP) may lie directly in such a folder; nothing else in it is touched.
            if (string.IsNullOrEmpty(root) || source.Files is not null) continue;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            // Neither the folder itself nor anything above it.
            if (full.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return !new[] { "Documents", "Downloads", "Desktop", "Pictures", "Videos", "Music", "OneDrive" }
            .Any(name => InFolder(path, Path.Combine(at.Profile, name)));
    }

    private static bool InFolder(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    private static void AddTemporary(List<CleanSource> list, CleanRoots at)
    {
        foreach (var temp in at.Temp)
            list.Add(new("user-temp", CleanGroupKind.TemporaryFiles, "User temp folder", temp, TempGrace));
        list.Add(new("windows-temp", CleanGroupKind.TemporaryFiles, "Windows temp folder", Path.Combine(at.Windows, "Temp"), TempGrace));
        list.Add(new("inet-cache", CleanGroupKind.TemporaryFiles, "Temporary internet files",
            Path.Combine(at.Local, "Microsoft", "Windows", "INetCache"), TempGrace));
        foreach (var package in Folders(Path.Combine(at.Local, "Packages")))
        {
            foreach (var part in new[] { "TempState", @"AC\Temp", @"AC\INetCache" })
            {
                var path = Path.Combine(package, part);
                if (Directory.Exists(path))
                    list.Add(new("store-temp", CleanGroupKind.TemporaryFiles, "Store app temp files", path, TempGrace));
            }
        }
    }

    private static void AddWindows(List<CleanSource> list, CleanRoots at)
    {
        list.Add(new("win-update-download", CleanGroupKind.WindowsUpdate, "Windows Update downloads",
            Path.Combine(at.Windows, "SoftwareDistribution", "Download"), UpdateGrace));
        foreach (var path in new[]
                 {
                     Path.Combine(at.Windows, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
                     Path.Combine(at.Windows, "SoftwareDistribution", "DeliveryOptimization", "Cache"),
                     Path.Combine(at.ProgramData, "Microsoft", "Windows", "DeliveryOptimization", "Cache")
                 })
            list.Add(new("win-delivery-opt", CleanGroupKind.WindowsUpdate, "Delivery Optimization cache", path, UpdateGrace));

        // Explorer keeps these open, so most of them can only go at the next restart.
        list.Add(new("win-thumbnails", CleanGroupKind.WindowsCache, "Thumbnails and icons",
            Path.Combine(at.Local, "Microsoft", "Windows", "Explorer"), TimeSpan.Zero)
        {
            Files = ["thumbcache_*.db", "iconcache_*.db"]
        });
        list.Add(new("win-remote-desktop", CleanGroupKind.WindowsCache, "Remote Desktop pictures",
            Path.Combine(at.Local, "Microsoft", "Terminal Server Client", "Cache"), TimeSpan.Zero, "mstsc"));

        foreach (var name in new[] { "CBS", "DISM", "MoSetup", "NetSetup", "SIH", "waasmedic", "WindowsUpdate", "WinREAgent" })
            list.Add(new("win-logs", CleanGroupKind.Logs, "Windows logs", Path.Combine(at.Windows, "Logs", name), LogGrace));
        list.Add(new("win-logs", CleanGroupKind.Logs, "Windows logs", Path.Combine(at.ProgramData, "USOShared", "Logs"), LogGrace));
        list.Add(new("onedrive-logs", CleanGroupKind.Logs, "OneDrive", Path.Combine(at.Local, "Microsoft", "OneDrive", "logs"), LogGrace));
        list.Add(new("discord-logs", CleanGroupKind.Logs, "Discord", Path.Combine(at.Local, "Discord", "phoenix", "logs"), LogGrace));
        list.Add(new("discord-logs", CleanGroupKind.Logs, "Discord", Path.Combine(at.Roaming, "discord", "logs"), LogGrace));
        list.Add(new("vscode-logs", CleanGroupKind.Logs, "VS Code", Path.Combine(at.Roaming, "Code", "logs"), LogGrace));
        list.Add(new("roblox-logs", CleanGroupKind.Logs, "Roblox", Path.Combine(at.Local, "Roblox", "logs"), LogGrace));
        list.Add(new("epic-logs", CleanGroupKind.Logs, "Epic Games", Path.Combine(at.Local, "EpicGamesLauncher", "Saved", "Logs"), LogGrace));
        if (at.Steam is not null)
            list.Add(new("steam-logs", CleanGroupKind.Logs, "Steam", Path.Combine(at.Steam, "logs"), LogGrace));
        if (at.FiveM is not null)
            list.Add(new("fivem-logs", CleanGroupKind.Logs, "FiveM", Path.Combine(at.FiveM, "logs"), LogGrace));
    }

    private static void AddReports(List<CleanSource> list, CleanRoots at)
    {
        list.Add(new("crash-dumps", CleanGroupKind.CrashReports, "App crash dumps", Path.Combine(at.Local, "CrashDumps"), TimeSpan.Zero));
        list.Add(new("win-minidumps", CleanGroupKind.CrashReports, "Blue screen dumps", Path.Combine(at.Windows, "Minidump"), TimeSpan.Zero));
        list.Add(new("win-minidumps", CleanGroupKind.CrashReports, "Blue screen dumps", at.Windows, TimeSpan.Zero) { Files = ["MEMORY.DMP"] });
        list.Add(new("win-kernel-reports", CleanGroupKind.CrashReports, "Windows kernel reports", Path.Combine(at.Windows, "LiveKernelReports"), TimeSpan.Zero));
        foreach (var root in new[] { at.Local, at.ProgramData })
        foreach (var part in new[] { "ReportArchive", "ReportQueue", "Temp" })
            list.Add(new("wer", CleanGroupKind.CrashReports, "Windows error reports",
                Path.Combine(root, "Microsoft", "Windows", "WER", part), TimeSpan.Zero));
        if (at.Steam is not null)
            list.Add(new("steam-dumps", CleanGroupKind.CrashReports, "Steam", Path.Combine(at.Steam, "dumps"), TimeSpan.Zero));
        if (at.FiveM is not null)
            list.Add(new("fivem-crashes", CleanGroupKind.CrashReports, "FiveM", Path.Combine(at.FiveM, "crashes"), TimeSpan.Zero));
    }

    private static void AddBrowsersAndApps(List<CleanSource> list, CleanRoots at)
    {
        foreach (var (folder, name, process) in FirefoxFamily)
        foreach (var profile in Folders(Path.Combine(at.Local, folder)))
        foreach (var cache in new[] { "cache2", "startupCache", "OfflineCache", "thumbnails", "jumpListCache" })
        {
            var path = Path.Combine(profile, cache);
            if (Directory.Exists(path))
                list.Add(new("firefox-family", process == "thunderbird" ? CleanGroupKind.AppCache : CleanGroupKind.BrowserCache,
                    name, path, TimeSpan.Zero, process));
        }

        foreach (var (root, depth) in new[] { (at.Local, 6), (at.Roaming, 5), (at.LocalLow, 5), (at.ProgramData, 4) })
            FindChromium(list, root, root, depth, null);
        foreach (var package in Folders(Path.Combine(at.Local, "Packages")))
        {
            FindChromium(list, package, Path.Combine(package, "LocalCache"), 5, PackageName(package));
            FindChromium(list, package, Path.Combine(package, "LocalState"), 4, PackageName(package));
        }

        list.Add(new("vscode", CleanGroupKind.AppCache, "VS Code", Path.Combine(at.Roaming, "Code", "CachedData"), TimeSpan.Zero, "Code"));
        list.Add(new("vscode", CleanGroupKind.AppCache, "VS Code", Path.Combine(at.Roaming, "Code", "CachedExtensionVSIXs"), TimeSpan.Zero, "Code"));
        list.Add(new("blender", CleanGroupKind.AppCache, "Blender", Path.Combine(at.Local, "Blender Foundation", "Blender", "Cache"), TimeSpan.Zero, "blender"));
        list.Add(new("adobe-media", CleanGroupKind.AppCache, "Adobe media cache", Path.Combine(at.Roaming, "Adobe", "Common", "Media Cache Files"), TimeSpan.FromDays(1)));
        list.Add(new("battlenet", CleanGroupKind.AppCache, "Battle.net", Path.Combine(at.ProgramData, "Blizzard Entertainment", "Battle.net", "Cache"), TimeSpan.Zero, "Battle.net"));
        if (at.Steam is not null)
            list.Add(new("steam-http", CleanGroupKind.AppCache, "Steam", Path.Combine(at.Steam, "appcache", "httpcache"), TimeSpan.Zero, "steam"));
    }

    private static void AddDeveloper(List<CleanSource> list, CleanRoots at)
    {
        // Programs from the Store get their own copy of AppData\Local, package caches included.
        var locals = Folders(Path.Combine(at.Local, "Packages")).Select(p => Path.Combine(p, "LocalCache", "Local")).Where(Directory.Exists).Prepend(at.Local);
        foreach (var local in locals)
        {
            foreach (var (name, path) in new[]
                     {
                         ("npm", "npm-cache"), ("NuGet", @"NuGet\http-cache"), ("NuGet", @"NuGet\v3-cache"), ("NuGet", @"NuGet\plugins-cache"),
                         ("pip", @"pip\cache"), ("uv", @"uv\cache"), ("Yarn", @"Yarn\Cache"), ("pnpm", "pnpm-cache"), ("Go", "go-build"),
                         ("Electron", @"electron\Cache"), ("Electron", @"electron-builder\Cache"), ("node-gyp", @"node-gyp\Cache")
                     })
            {
                var full = Path.Combine(local, path);
                if (Directory.Exists(full)) list.Add(new("dev", CleanGroupKind.DeveloperCache, name, full, TimeSpan.Zero));
            }
        }
        list.Add(new("dev", CleanGroupKind.DeveloperCache, "npm", Path.Combine(at.Roaming, "npm-cache"), TimeSpan.Zero));
        list.Add(new("dev", CleanGroupKind.DeveloperCache, "Gradle", Path.Combine(at.Profile, ".gradle", "caches"), TimeSpan.Zero));
        list.Add(new("dev", CleanGroupKind.DeveloperCache, "Cargo", Path.Combine(at.Profile, ".cargo", "registry", "cache"), TimeSpan.Zero));
    }

    private static void AddShaders(List<CleanSource> list, CleanRoots at)
    {
        void Add(string name, string path) => list.Add(new("shader", CleanGroupKind.ShaderCache, name, path, TimeSpan.Zero));
        Add("DirectX", Path.Combine(at.Local, "D3DSCache"));
        foreach (var root in new[] { at.Local, at.LocalLow })
        {
            Add("NVIDIA", Path.Combine(root, "NVIDIA", "DXCache"));
            Add("NVIDIA", Path.Combine(root, "NVIDIA", "GLCache"));
            Add("NVIDIA", Path.Combine(root, "NVIDIA", "PerDriverVersion"));
            Add("Intel", Path.Combine(root, "Intel", "ShaderCache"));
        }
        foreach (var root in new[] { at.Local, at.ProgramData }) Add("NVIDIA", Path.Combine(root, "NVIDIA Corporation", "NV_Cache"));
        foreach (var name in new[] { "DxCache", "DxcCache", "GLCache", "VkCache" }) Add("AMD", Path.Combine(at.Local, "AMD", name));
        if (at.Steam is not null) Add("Steam", Path.Combine(at.Steam, "steamapps", "shadercache"));
    }

    private static void AddGames(List<CleanSource> list, CleanRoots at)
    {
        if (at.FiveM is null) return;
        foreach (var name in new[] { "server-cache", "server-cache-priv" })
            list.Add(new("fivem-servers", CleanGroupKind.GameDownloads, "FiveM", Path.Combine(at.FiveM, "data", name), TimeSpan.Zero, "FiveM"));
    }

    private static void AddSetupLeftovers(List<CleanSource> list, CleanRoots at)
    {
        void Add(string id, string name, string path, TimeSpan age) =>
            list.Add(new(id, CleanGroupKind.SetupLeftovers, name, path, age) { WholeFolder = true });
        Add("win-old", "Previous Windows (Windows.old)", Path.Combine(at.SystemDrive, "Windows.old"), TimeSpan.Zero);
        foreach (var name in new[] { "$WINDOWS.~BT", "$WINDOWS.~WS", "$GetCurrent", "$WinREAgent" })
            Add("win-setup", $"Windows setup files ({name})", Path.Combine(at.SystemDrive, name), UpdateGrace);
        Add("driver-setup", "AMD driver installers", Path.Combine(at.SystemDrive, "AMD"), TempGrace);
        Add("driver-setup", "NVIDIA driver installers", Path.Combine(at.SystemDrive, "NVIDIA", "DisplayDriver"), TempGrace);
        Add("driver-setup", "NVIDIA driver installers", Path.Combine(at.ProgramData, "NVIDIA Corporation", "Downloader"), TempGrace);
    }

    private static void FindChromium(List<CleanSource> list, string root, string folder, int depth, string? packageName)
    {
        List<string> names;
        try
        {
            var info = new DirectoryInfo(folder);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            names = info.EnumerateFileSystemInfos("*", Shallow).Select(e => (e.Attributes & FileAttributes.Directory) != 0 ? e.Name + "\\" : e.Name).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        var plain = names.Select(n => n.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasState = plain.Contains("Local State");
        var isProfile = (plain.Contains("Code Cache") || plain.Contains("GPUCache")) && ChromiumMarks.Count(plain.Contains) >= 2;
        if (hasState || isProfile)
        {
            var (group, name) = Describe(root, folder, packageName);
            var lockFile = LockFileAbove(folder, root);
            foreach (var cache in ChromiumCaches)
            {
                var path = Path.Combine(folder, cache);
                if (Directory.Exists(path))
                    list.Add(new("chromium", group, name, path, TimeSpan.Zero, name == "VS Code" ? "Code" : null) { LockFile = lockFile });
            }
        }

        if (depth == 0 || (isProfile && !hasState)) return;
        foreach (var name in names.Where(n => n.EndsWith('\\')).Select(n => n[..^1]))
        {
            if (NotSearched.Contains(name) || ChromiumCaches.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            // Firefox profiles are in the list above.
            if (name.Equals("Profiles", StringComparison.OrdinalIgnoreCase)) continue;
            FindChromium(list, root, Path.Combine(folder, name), depth - 1, packageName);
        }
    }

    // A running Chromium keeps "lockfile" in its data folder open. That names the program without a list of programs.
    private static string? LockFileAbove(string folder, string root)
    {
        for (var at = folder; at.Length > root.Length; at = Path.GetDirectoryName(at)!)
        {
            var file = Path.Combine(at, "lockfile");
            if (File.Exists(file)) return file;
        }
        return null;
    }

    private static (CleanGroupKind Group, string Name) Describe(string root, string folder, string? packageName)
    {
        foreach (var (path, browser) in Browsers)
            if (folder.Contains(path, StringComparison.OrdinalIgnoreCase)) return (CleanGroupKind.BrowserCache, browser);
        if (packageName is not null)
            return (packageName == "Arc" ? CleanGroupKind.BrowserCache : CleanGroupKind.AppCache, packageName);

        var parts = Path.GetRelativePath(root, folder).Split('\\');
        foreach (var part in parts)
            if (AppNames.TryGetValue(part, out var known)) return (CleanGroupKind.AppCache, known);
        var name = parts.LastOrDefault(p => !NamelessFolders.Contains(p) && !p.StartsWith("Profile", StringComparison.OrdinalIgnoreCase) &&
                                            !p.StartsWith("WV2Profile", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("webcache", StringComparison.OrdinalIgnoreCase));
        return (CleanGroupKind.AppCache, name ?? parts[0]);
    }

    // "SpotifyAB.SpotifyMusic_zpdnekdrzrea0" → "SpotifyMusic" → "Spotify"
    private static string PackageName(string folder)
    {
        var family = Path.GetFileName(folder).Split('_')[0];
        var name = family[(family.LastIndexOf('.') + 1)..];
        return AppNames.GetValueOrDefault(name, name);
    }

    private static readonly EnumerationOptions Shallow = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    private static IEnumerable<string> Folders(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder, "*", Shallow) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
