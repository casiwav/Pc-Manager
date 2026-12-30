using System.IO;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record OrphanCandidate(
    string Path,
    long SizeBytes,
    DateTimeOffset LastModified,
    string Reason)
{
    public string FolderName { get; init; } = string.Empty;
    public string RootCategory { get; init; } = string.Empty;
}

internal sealed record OrphanDeleteResult(bool Success, string Message);

internal sealed class OrphanedAppScanner
{

    internal static readonly HashSet<string> ProtectedFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft",
        "Windows",
        "Packages",
        "Fosheptic",
        "Temp",
        "Programs",
        "NVIDIA",
        "NVIDIA Corporation",
        "AMD",
        "Intel",
        "Steam",
        "Common Files",
        "WindowsApps",
        "D3DSCache",
        "CrashDumps",
        "ConnectedDevicesPlatform",
        "PeerDistRepub",
        "Comms",
        "Diagnostics",
        "Publishers",
        "ElevatedDiagnostics",
        "History",
        "INetCache",
        "INetCookies",
        "Application Data",
        "NuGet",
        "pip",
        "npm-cache",
        "npm",
        "dotnet",
        "Package Cache",
        "USOShared",
        "USOPrivate",
        "SoftwareDistribution",
        "Identities",
        "VirtualStore",
        "System32",
        "SysWOW64",
        "WinSxS",
        "Program Files",
        "Program Files (x86)",
        "Users",
        "Desktop",
        "Documents",
        "Downloads",
        "AppData",
        "Local",
        "Roaming",
        "Low",
        "Cache",
        "Logs",
        "Drivers",
        "ssh"
    };

    /// <summary>Folders a maker shares between its programs: looked into one level deep, never offered whole.</summary>
    private static readonly HashSet<string> VendorFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Google", "Mozilla", "BraveSoftware", "Adobe", "JetBrains", "Electronic Arts", "EA", "Ubisoft", "Autodesk",
        "Apple", "Apple Computer", "Valve"
    };

    /// <summary>Inside a maker's folder these serve several programs.</summary>
    private static readonly HashSet<string> SharedChildNames = new(StringComparer.Ordinal)
    {
        "common", "commonfiles", "shared", "cache", "caches", "logs", "log", "crashreports", "crashpad", "crashes", "update",
        "updates", "updater", "data", "userdata", "profiles", "settings", "config", "temp", "licensing", "license", "backup"
    };

    private readonly IReadOnlyCollection<string>? _removedOverride;
    private readonly HashSet<string> _vendorDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<(string RootCategory, string RootPath)>? _rootsOverride;
    private readonly IReadOnlyCollection<string>? _installedTokensOverride;
    private readonly TimeSpan _unusedFor;

    /// <summary>
    /// A folder that changed more recently than this belongs to something that is still used, whether or not Windows
    /// lists it: games from Steam, portable programs and command line tools never appear among the installed apps.
    /// </summary>
    internal static readonly TimeSpan DefaultUnusedFor = TimeSpan.FromDays(90);

    internal OrphanedAppScanner(
        IReadOnlyList<(string RootCategory, string RootPath)>? rootsOverride = null,
        IReadOnlyCollection<string>? installedTokensOverride = null,
        TimeSpan? unusedFor = null,
        IReadOnlyCollection<string>? removedProgramsOverride = null)
    {
        _removedOverride = removedProgramsOverride;
        _unusedFor = unusedFor ?? DefaultUnusedFor;
        _rootsOverride = rootsOverride;
        _installedTokensOverride = installedTokensOverride;
    }

    internal List<OrphanCandidate> ScanOrphans()
    {
        var roots = _rootsOverride ?? GetDefaultRoots();
        var installed = _installedTokensOverride is not null
            ? BuildInstalledNames(_installedTokensOverride)
            : ReadInstalledNames();
        // A program that was removed is known to be gone; its folders need not be old.
        var removed = _removedOverride ?? (_rootsOverride is null ? ReadRemovedNames() : []);

        var results = ScanRoots(roots, installed, _unusedFor, removed);
        _vendorDirs.Clear();
        _vendorDirs.UnionWith(results.Select(r => Path.GetDirectoryName(r.Path)!)
            .Where(parent => !roots.Any(r => parent.Equals(r.RootPath, StringComparison.OrdinalIgnoreCase))));
        return results;
    }

    internal static List<OrphanCandidate> ScanRoots(
        IEnumerable<(string RootCategory, string RootPath)> roots,
        InstalledNames installed,
        TimeSpan unusedFor,
        IReadOnlyCollection<string> removedPrograms)
    {
        var usedSince = DateTimeOffset.UtcNow - unusedFor;
        var removed = removedPrograms.Select(AppUninstallerAndLeftoverService.NameKey).Where(k => k.Length >= 3).ToHashSet(StringComparer.Ordinal);
        var results = new List<OrphanCandidate>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (category, rootPath) in roots)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                continue;

            foreach (var dir in Folders(rootPath))
            {
                var name = Path.GetFileName(dir);
                if (!seenPaths.Add(dir) || IsProtectedFolderName(name))
                    continue;

                var isVendor = VendorFolders.Contains(name);
                if (!isVendor && installed.HasProduct(name))
                    continue;

                if (isVendor || installed.HasMaker(name))
                {
                    foreach (var child in Folders(dir))
                    {
                        var childName = Path.GetFileName(child);
                        var both = $"{name} {childName}";
                        if (IsProtectedFolderName(childName) ||
                            SharedChildNames.Contains(AppUninstallerAndLeftoverService.NameKey(childName)) ||
                            installed.HasProduct(childName) || installed.HasProduct(both))
                            continue;
                        Consider(child, childName, category, removed.Contains(AppUninstallerAndLeftoverService.NameKey(both)),
                            UiText.Pick($"'{name}' üretici klasörünün içinde; aynı üreticinin kurulu programı bunu da kullanıyor olabilir", $"Inside the maker folder '{name}'; an installed program of the same maker may use it"));
                    }
                    continue;
                }

                Consider(dir, name, category, removed.Contains(AppUninstallerAndLeftoverService.NameKey(name)), note: null);
            }
        }

        return results
            .OrderByDescending(o => o.SizeBytes)
            .ThenBy(o => o.FolderName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        void Consider(string dir, string folderName, string category, bool wasRemoved, string? note)
        {
            try
            {
                var info = new DirectoryInfo(dir);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    return;

                var (sizeBytes, fileCount, latestWriteUtc) = MeasureDirectoryStats(dir);
                var written = fileCount > 0 && latestWriteUtc > DateTime.MinValue ? latestWriteUtc : info.LastWriteTimeUtc;
                var modified = written > DateTime.MinValue
                    ? new DateTimeOffset(DateTime.SpecifyKind(written, DateTimeKind.Utc))
                    : DateTimeOffset.UtcNow;
                if (!wasRemoved && modified > usedSince)
                    return;

                var reason = wasRemoved
                    ? UiText.Pick("Kaldırdığınız bir programın adını taşıyor", "Carries the name of a program you removed")
                    : note ?? (fileCount == 0 && sizeBytes == 0
                        ? UiText.Pick($"{category} içinde boş klasör, kurulu bir programla eşleşmiyor", $"Empty folder in {category} with no matching installed application in Uninstall registry")
                        : UiText.Pick($"Kurulu bir programla eşleşmiyor ve uzun süredir değişmedi ({category})", $"Matches no installed program and has not changed for a long time ({category}, Uninstall keys)"));
                results.Add(new OrphanCandidate(dir, sizeBytes, modified, reason) { FolderName = folderName, RootCategory = category });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip inaccessible directories.
            }
        }
    }

    private static IReadOnlyList<string> Folders(string path)
    {
        try
        {
            return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0
                ? Directory.GetDirectories(path)
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static List<string> ReadRemovedNames() =>
        new RemovedProgramStore().Removed()
            .SelectMany(r => new[]
            {
                AppUninstallerAndLeftoverService.StripVersionSuffix(r.Program.DisplayName),
                Path.GetFileName(r.Program.InstallLocation.TrimEnd('\\'))
            })
            .ToList();

    internal OrphanDeleteResult SafeDeleteOrphan(string path)
    {
        var allowedRoots = (_rootsOverride ?? GetDefaultRoots())
            .Select(r => r.RootPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            // Items inside a maker's folder, as the last scan listed them.
            .Concat(_vendorDirs)
            .ToList();

        return SafeDeleteOrphan(path, allowedRoots);
    }

    internal static OrphanDeleteResult SafeDeleteOrphan(string path, IEnumerable<string>? allowedRoots)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new(false, UiText.Pick("Klasör yolu boş.", "Target path is empty."));

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim()).TrimEnd('\\', '/');
        }
        catch (Exception ex)
        {
            return new(false, UiText.Pick($"Geçersiz yol: {ex.Message}", $"Invalid path: {ex.Message}"));
        }

        if (IsProtectedOrDisallowedPath(fullPath, allowedRoots))
            return new(false, UiText.Pick("Bu klasör korunuyor, silinemez.", "Protected or out-of-scope directory cannot be deleted."));

        if (!Directory.Exists(fullPath))
            return new(false, UiText.Pick("Klasör bulunamadı.", "Directory does not exist."));

        try
        {
            var attrs = File.GetAttributes(fullPath);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                return new(false, UiText.Pick("Güvenlik için bağlantılar atlanır.", "Symbolic links and junctions are skipped for safety."));
        }
        catch (Exception ex)
        {
            return new(false, UiText.Pick($"Klasör bilgileri okunamadı: {ex.Message}", $"Cannot inspect directory attributes: {ex.Message}"));
        }

        if (!OperatingSystem.IsWindows())
            return new(false, "Recycle Bin deletion via SHFileOperationW is supported on Windows only.");

        var outcome = SafeRecycleBin.Move(fullPath);
        var name = Path.GetFileName(fullPath);
        return outcome.Success
            ? new(true, UiText.Pick($"'{name}' Geri Dönüşüm Kutusu'na taşındı.", $"Moved '{name}' to Recycle Bin."))
            : new(false, UiText.Pick($"Geri Dönüşüm Kutusu'na taşınamadı: {outcome.Error}", $"Recycle Bin move failed: {outcome.Error}"));
    }

    internal static bool IsProtectedFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return true;

        var trimmed = name.Trim();
        if (trimmed.StartsWith('.') || trimmed.StartsWith('{') || trimmed.StartsWith('$'))
            return true;

        if (ProtectedFolderNames.Contains(trimmed))
            return true;

        if (trimmed.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Windows", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Fosheptic", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    internal static bool IsProtectedOrDisallowedPath(string fullPath, IEnumerable<string>? allowedRoots)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.Length <= 3)
            return true;

        var norm = fullPath.Replace('/', '\\').TrimEnd('\\');
        var folderName = Path.GetFileName(norm);
        if (IsProtectedFolderName(folderName))
            return true;

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir) &&
            (norm.Equals(winDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
             norm.StartsWith(winDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            return true;

        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(progFiles) &&
            (norm.Equals(progFiles.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
             norm.StartsWith(progFiles.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            return true;

        var progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(progFilesX86) &&
            (norm.Equals(progFilesX86.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
             norm.StartsWith(progFilesX86.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            return true;

        var roots = (allowedRoots ?? GetDefaultRoots().Select(r => r.RootPath))
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.GetFullPath(r).TrimEnd('\\'))
            .ToList();

        if (roots.Count == 0)
            return true;

        // Path must be an immediate child directory of one of the allowed roots.
        var parent = Path.GetDirectoryName(norm)?.TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(parent))
            return true;

        return !roots.Any(r => string.Equals(r, parent, StringComparison.OrdinalIgnoreCase));
    }

    internal static string NormalizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        Span<char> buf = stackalloc char[Math.Min(raw.Length, 128)];
        var len = 0;
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch))
            {
                buf[len++] = char.ToLowerInvariant(ch);
                if (len == buf.Length) break;
            }
        }
        return new string(buf[..len]);
    }

    /// <summary>
    /// Whole names of what is installed. A folder also counts as installed when it is the first words of such a name
    /// ("Zoom" for "Zoom Workplace") or the other way round. Parts in the middle of a name never count.
    /// </summary>
    internal sealed class InstalledNames
    {
        private readonly Names _products = new();
        private readonly Names _makers = new();

        internal void AddProduct(string? raw) => _products.Add(raw);
        internal void AddMaker(string? raw) => _makers.Add(raw);
        internal bool HasProduct(string folder) => _products.Has(folder);
        internal bool HasMaker(string folder) => _makers.Has(folder);

        private sealed class Names
        {
            private readonly HashSet<string> _whole = new(StringComparer.Ordinal);
            private readonly HashSet<string> _starts = new(StringComparer.Ordinal);

            internal void Add(string? raw)
            {
                var keys = Keys(raw);
                if (keys.Count == 0) return;
                _whole.Add(keys[^1]);
                _starts.UnionWith(keys);
            }

            internal bool Has(string folder)
            {
                var keys = Keys(folder);
                // Too short to tell anything apart: treated as in use.
                return keys.Count == 0 || _starts.Contains(keys[^1]) || keys.Any(_whole.Contains);
            }

            /// <summary>"Zoom Workplace" → "zoom", "zoomworkplace"; the last one is the whole name.</summary>
            private static List<string> Keys(string? raw)
            {
                var keys = new List<string>();
                var joined = string.Empty;
                foreach (var word in (raw ?? string.Empty).Split([' ', '-', '_', '.', '(', ')', '[', ']', ','], StringSplitOptions.RemoveEmptyEntries))
                {
                    var key = AppUninstallerAndLeftoverService.NameKey(word);
                    if (key.Length == 0) continue;
                    joined += key;
                    if (joined.Length >= 3) keys.Add(joined);
                }
                return keys;
            }
        }
    }

    internal static InstalledNames BuildInstalledNames(IEnumerable<string> products)
    {
        var names = new InstalledNames();
        foreach (var product in products)
            names.AddProduct(product);
        return names;
    }

    private static IReadOnlyList<(string RootCategory, string RootPath)> GetDefaultRoots()
    {
        var list = new List<(string, string)>();
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        if (!string.IsNullOrWhiteSpace(localApp)) list.Add(("LocalAppData", localApp));
        if (!string.IsNullOrWhiteSpace(roamingApp)) list.Add(("RoamingAppData", roamingApp));
        if (!string.IsNullOrWhiteSpace(programData)) list.Add(("ProgramData", programData));
        return list;
    }

    private static InstalledNames ReadInstalledNames()
    {
        var names = new InstalledNames();
        if (!OperatingSystem.IsWindows())
            return names;

        const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        const string wowUninstallPath = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

        ReadUninstallHive(Registry.LocalMachine, uninstallPath, names);
        ReadUninstallHive(Registry.LocalMachine, wowUninstallPath, names);
        ReadUninstallHive(Registry.CurrentUser, uninstallPath, names);
        AddStoreApps(names);
        AddGames(names);
        AddShortcutTargets(names);

        return names;
    }

    /// <summary>Store and MSIX apps, such as Spotify or WhatsApp, are not in the uninstall list.</summary>
    private static void AddStoreApps(InstalledNames names)
    {
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            foreach (var fullName in packages?.GetSubKeyNames() ?? [])
            {
                // "SpotifyAB.SpotifyMusic" is maker and program.
                var parts = StoreAppName(fullName).Split('.');
                names.AddProduct(StoreAppName(fullName));
                names.AddProduct(parts[^1]);
                if (parts.Length > 1) names.AddMaker(parts[0]);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            // The list only gets longer without these names; nothing is deleted by itself.
        }
    }

    /// <summary>"Example_1.2.0.0_x64__8wekyb3d8bbwe" is the app "Example".</summary>
    internal static string StoreAppName(string packageFullName) => packageFullName.Split('_')[0];

    private static void AddGames(InstalledNames names)
    {
        foreach (var (_, folder) in CheatRemnantCleaner.DiscoverGameFolders())
        {
            try
            {
                names.AddProduct(Path.GetFileName(folder));
                foreach (var game in Directory.EnumerateDirectories(folder))
                    names.AddProduct(Path.GetFileName(game));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A library on a drive that is not connected.
            }
        }
    }

    /// <summary>Portable programs are only known by their shortcuts.</summary>
    private static void AddShortcutTargets(InstalledNames names)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var root in LeftoverRoots.Windows().Shortcuts.Where(Directory.Exists))
        {
            foreach (var link in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                try
                {
                    var target = LnkTargetParser.Parse(File.ReadAllBytes(link)).TargetPath;
                    if (target is null || !File.Exists(target)) continue;
                    names.AddProduct(Path.GetFileNameWithoutExtension(link));
                    AddProgramPath(target, names);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An unreadable shortcut.
                }
            }
        }
    }

    private static void ReadUninstallHive(RegistryKey hive, string subKeyPath, InstalledNames names)
    {
        try
        {
            using var root = hive.OpenSubKey(subKeyPath);
            if (root is null) return;

            foreach (var subName in root.GetSubKeyNames())
            {
                names.AddProduct(subName);
                try
                {
                    using var appKey = root.OpenSubKey(subName);
                    if (appKey is null) continue;

                    var displayName = WindowsFacts.RegistryText(appKey.GetValue("DisplayName"));
                    if (displayName is not null)
                        names.AddProduct(AppUninstallerAndLeftoverService.StripVersionSuffix(displayName));
                    var publisher = WindowsFacts.RegistryText(appKey.GetValue("Publisher"));
                    names.AddMaker(publisher);
                    names.AddMaker(AppUninstallerAndLeftoverService.PublisherKey(publisher));

                    var location = WindowsFacts.RegistryText(appKey.GetValue("InstallLocation"))?.Trim('"').TrimEnd('\\');
                    if (!string.IsNullOrEmpty(location))
                    {
                        names.AddProduct(Path.GetFileName(location));
                        names.AddMaker(Path.GetFileName(Path.GetDirectoryName(location)));
                    }
                    foreach (var value in new[] { "UninstallString", "DisplayIcon" })
                    {
                        var command = WindowsFacts.RegistryText(appKey.GetValue(value));
                        if (command is not null)
                            AddProgramPath(AppUninstallerAndLeftoverService.SplitCommandLine(command).FileName, names);
                    }
                }
                catch
                {
                    // Skip unreadable uninstall subkey.
                }
            }
        }
        catch
        {
            // Skip inaccessible registry hive.
        }
    }

    private static void AddProgramPath(string path, InstalledNames names)
    {
        var comma = path.LastIndexOf(',');
        var clean = (comma > 0 ? path[..comma] : path).Trim().Trim('"');
        if (clean.Length == 0 || clean.Any(char.IsControl)) return;
        names.AddProduct(Path.GetFileNameWithoutExtension(clean));
        names.AddProduct(Path.GetFileName(Path.GetDirectoryName(clean)));
    }

    private static (long Bytes, int FileCount, DateTime LatestWriteUtc) MeasureDirectoryStats(string dir)
    {
        try
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                return (0, 0, DateTime.MinValue);
        }
        catch
        {
            return (0, 0, DateTime.MinValue);
        }

        long total = 0;
        var count = 0;
        var latest = DateTime.MinValue;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", opts))
            {
                try
                {
                    var fi = new FileInfo(file);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    total += fi.Length;
                    count++;
                    if (fi.LastWriteTimeUtc > latest)
                        latest = fi.LastWriteTimeUtc;
                }
                catch
                {
                    // Skip unreadable file.
                }
            }
        }
        catch
        {
            // Ignore enumeration failure.
        }
        return (total, count, latest);
    }
}
