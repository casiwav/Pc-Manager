using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record InstalledProgramEntry(
    string DisplayName,
    string Publisher,
    string Version,
    string InstallLocation,
    string UninstallString,
    long EstimatedSizeKb,
    bool PerUser = false);

internal sealed record LeftoverItemEntry(
    string Path,
    string Name,
    string Scope,
    long SizeBytes);

internal sealed record LeftoverCleanResult(
    int MovedCount,
    int FailedCount,
    long FreedBytes,
    IReadOnlyList<string> MovedPaths,
    IReadOnlyList<string> Errors);

internal sealed record UninstallerLaunchResult(
    bool Success,
    string Message);

internal sealed partial class AppUninstallerAndLeftoverService
{
    private static readonly string[] UninstallRegistryPaths =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    ];

    private static readonly HashSet<string> ProtectedLeftoverNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "Microsoft",
        "Fosheptic",
        "System32",
        "Program Files",
        "Program Files (x86)",
        "Packages",
        "Temp",
        "Common Files",
        "WindowsApps"
    };

    // Folders shared by several products of one vendor (or by Windows itself): never a leftover by themselves.
    private static readonly HashSet<string> VendorRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Google", "Microsoft", "Adobe", "Mozilla", "NVIDIA", "NVIDIA Corporation", "AMD", "ATI",
        "Intel", "JetBrains", "EA", "Electronic Arts", "Ubisoft", "Epic", "Epic Games", "Valve",
        "Riot Games", "Autodesk", "Apple", "Apple Computer", "BraveSoftware", "Packages", "Temp",
        "Programs", "Common Files"
    };

    // Vendor roots that hold no vendor\product layout worth looking into.
    private static readonly HashSet<string> UnsearchableRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Packages", "Temp", "Common Files"
    };

    // InstallLocation leaf names that say nothing about which product they belong to.
    private static readonly HashSet<string> GenericLeafNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "application", "apps", "bin", "client", "current", "data", "dist", "install",
        "launcher", "program", "resources", "versions", "x64", "x86", "win32", "win64"
    };

    private readonly Func<IReadOnlyList<InstalledProgramEntry>> _installedPrograms;
    private readonly string? _roamingAppDataOverride;
    private readonly string? _localAppDataOverride;
    private readonly string? _programDataOverride;
    private readonly Func<string, FindingCleanResult> _recycleMover;

    internal AppUninstallerAndLeftoverService(
        string? roamingAppDataOverride = null,
        string? localAppDataOverride = null,
        string? programDataOverride = null,
        Func<string, FindingCleanResult>? recycleMoverOverride = null,
        Func<IReadOnlyList<InstalledProgramEntry>>? installedProgramsOverride = null)
    {
        _installedPrograms = installedProgramsOverride ?? ListInstalledPrograms;
        _roamingAppDataOverride = roamingAppDataOverride;
        _localAppDataOverride = localAppDataOverride;
        _programDataOverride = programDataOverride;
        _recycleMover = recycleMoverOverride ?? FindingCleaner.MoveFindingToRecycleBin;
    }

    internal IReadOnlyList<InstalledProgramEntry> ListInstalledPrograms()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var results = new List<InstalledProgramEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var subPath in UninstallRegistryPaths)
            {
                try
                {
                    using var parent = root.OpenSubKey(subPath);
                    if (parent is null) continue;

                    foreach (var keyName in parent.GetSubKeyNames())
                    {
                        try
                        {
                            using var sub = parent.OpenSubKey(keyName);
                            if (sub is null) continue;

                            var sysComp = sub.GetValue("SystemComponent");
                            if (sysComp is int sc && sc == 1)
                                continue;

                            var displayName = sub.GetValue("DisplayName")?.ToString()?.Trim();
                            var uninstallString = sub.GetValue("UninstallString")?.ToString()?.Trim();
                            if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(uninstallString))
                                continue;

                            var publisher = sub.GetValue("Publisher")?.ToString()?.Trim() ?? string.Empty;
                            var version = sub.GetValue("DisplayVersion")?.ToString()?.Trim() ?? string.Empty;
                            var installLocation = sub.GetValue("InstallLocation")?.ToString()?.Trim() ?? string.Empty;
                            var sizeKb = ParseEstimatedSizeKb(sub.GetValue("EstimatedSize"));

                            var dedupKey = $"{displayName}|{version}|{uninstallString}";
                            if (!seen.Add(dedupKey))
                                continue;

                            results.Add(new InstalledProgramEntry(
                                displayName,
                                publisher,
                                version,
                                installLocation,
                                uninstallString,
                                sizeKb,
                                PerUser: root == Registry.CurrentUser));
                        }
                        catch
                        {
                            // Skip unreadable subkey.
                        }
                    }
                }
                catch
                {
                    // Skip unreadable registry branch.
                }
            }
        }

        return results
            .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The user's own registry branch and folders can be written by any program of the user, so an uninstaller from
    /// there must not get this app's administrator rights.
    /// </summary>
    internal static bool RunsWithUserRights(InstalledProgramEntry entry, string executable)
    {
        if (entry.PerUser) return true;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length > 0 &&
               Path.GetFullPath(executable).StartsWith(profile.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);
    }

    internal static UninstallerLaunchResult LaunchUninstaller(
        InstalledProgramEntry? entry,
        Func<string, string, bool>? openAsUser = null)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.UninstallString))
            return new UninstallerLaunchResult(false, UiText.Pick("Bu programın kayıtlı bir kaldırma komutu yok.", "No uninstall command is registered for this program."));

        if (!OperatingSystem.IsWindows())
            return new UninstallerLaunchResult(false, "Launching uninstallers is supported on Windows only.");

        var (fileName, arguments) = SplitCommandLine(entry.UninstallString, File.Exists);
        if (string.IsNullOrWhiteSpace(fileName))
            return new UninstallerLaunchResult(false, UiText.Pick("Kaldırma programının yolu okunamadı.", "Unable to parse uninstaller executable path."));

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(fileName).Trim().Trim('"');
            if (expanded.Any(char.IsControl) || arguments.Any(char.IsControl))
                return new UninstallerLaunchResult(false, UiText.Pick("Kaldırma komutu geçersiz karakter içeriyor.", "Uninstaller command contains invalid control characters."));

            var resolvedExe = SystemToolName(expanded) is { } tool
                ? Path.Combine(Environment.SystemDirectory, tool)
                : expanded;

            if (!Path.IsPathRooted(resolvedExe) || !File.Exists(resolvedExe))
                return new UninstallerLaunchResult(false, UiText.Pick($"Kaldırma programı bulunamadı: '{resolvedExe}'.", $"Uninstaller executable not found: '{resolvedExe}'."));

            var opened = UiText.Pick($"'{entry.DisplayName}' için kaldırma programı açıldı.", $"Launched uninstaller for '{entry.DisplayName}'.");
            if (RunsWithUserRights(entry, resolvedExe))
            {
                openAsUser ??= static (file, args) => UserLauncher.Open(file, args, Path.GetDirectoryName(file));
                return openAsUser(Path.GetFullPath(resolvedExe), arguments)
                    ? new UninstallerLaunchResult(true, opened)
                    : new UninstallerLaunchResult(false, UiText.Pick(
                        "Bu program yalnızca senin hesabına kurulu ve buradan açılamadı. Windows Ayarları > Uygulamalar bölümünden kaldırabilirsin.",
                        "This program is installed for your account only and could not be opened from here. You can remove it in Windows Settings > Apps."));
            }

            var psi = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(resolvedExe),
                Arguments = arguments,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            return proc is not null
                ? new UninstallerLaunchResult(true, opened)
                : new UninstallerLaunchResult(false, UiText.Pick($"'{entry.DisplayName}' için kaldırma programı başlatılamadı.", $"Failed to start uninstaller for '{entry.DisplayName}'."));
        }
        catch (Exception ex)
        {
            return new UninstallerLaunchResult(false, UiText.Pick($"Kaldırma programı açılamadı: {ex.Message}", $"Could not launch uninstaller: {ex.Message}"));
        }
    }

    internal IReadOnlyList<LeftoverItemEntry> ScanProgramLeftovers(string appName, string? installLocation = null)
    {
        if (string.IsNullOrWhiteSpace(appName) || appName.Trim().Length < 3)
            return [];

        // An installed program's folders are not leftovers.
        if (IsStillInstalled(appName, installLocation))
            return [];

        var names = BuildMatchNames(appName, installLocation);
        if (names.Folders.Count == 0)
            return [];

        var roaming = _roamingAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = _localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programData = _programDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var roots = new (string Scope, string Dir)[]
        {
            ("AppData\\Roaming", roaming),
            ("AppData\\Local", local),
            ("ProgramData", programData)
        };

        var results = new List<LeftoverItemEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var otherInstalls = OtherInstallLocations(appName);

        void Add(string dir, string scope)
        {
            var folderName = Path.GetFileName(dir.TrimEnd('\\'));
            if (!IsSafeLeftoverCandidate(folderName, dir) ||
                IsUsedByOtherProgram(dir, otherInstalls) ||
                !seen.Add(NormalizeDirectory(dir)))
                return;

            results.Add(new LeftoverItemEntry(dir, folderName, scope, MeasureDirectorySize(dir)));
        }

        foreach (var (scope, rootDir) in roots)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
                continue;

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(rootDir))
                {
                    var folderName = Path.GetFileName(dir);
                    if (VendorRootNames.Contains(folderName))
                    {
                        // "Programs" is a per-user install root, not a vendor: the install folder name counts there too.
                        var wanted = folderName.Equals("Programs", StringComparison.OrdinalIgnoreCase) ? names.Folders : names.Products;
                        foreach (var child in FindVendorProducts(dir, folderName, wanted))
                            Add(child, scope);
                    }
                    else if (names.Folders.Contains(folderName))
                    {
                        Add(dir, scope);
                    }
                }
            }
            catch
            {
                // Skip inaccessible root directory.
            }
        }

        var location = NormalizeDirectory(installLocation);
        if (location.Length > 0 && Directory.Exists(location))
            Add(location, "InstallLocation");

        return results
            .OrderByDescending(l => l.SizeBytes)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Reads the uninstall entries again: true while this program (also another version of it, or anything
    /// in the same install folder) is still registered.
    /// </summary>
    internal bool IsStillInstalled(string appName, string? installLocation = null)
    {
        var name = StripVersionSuffix(appName);
        var location = NormalizeDirectory(installLocation);
        return _installedPrograms().Any(p =>
            StripVersionSuffix(p.DisplayName).Equals(name, StringComparison.OrdinalIgnoreCase) ||
            (location.Length > 0 && NormalizeDirectory(p.InstallLocation).Equals(location, StringComparison.OrdinalIgnoreCase)));
    }

    internal static string StillInstalledMessage(string appName) => UiText.Pick(
        $"'{appName}' hâlâ yüklü. Önce kaldırın, sonra artıkları tarayın.",
        $"'{appName}' is still installed. Uninstall it first, then scan for leftovers.");

    internal LeftoverCleanResult CleanLeftoversToRecycleBin(
        IEnumerable<string> paths,
        string? appName = null,
        string? installLocation = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        // Checked again here: the program may have been reinstalled since the scan.
        if (!string.IsNullOrWhiteSpace(appName) && IsStillInstalled(appName, installLocation))
        {
            var count = paths.Count();
            return new LeftoverCleanResult(0, count, 0, [], [StillInstalledMessage(appName)]);
        }

        var moved = 0;
        var failed = 0;
        long freed = 0;
        var movedPaths = new List<string>();
        var errors = new List<string>();

        foreach (var raw in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var norm = Path.GetFullPath(raw.Trim());
            var leaf = Path.GetFileName(norm.TrimEnd('\\'));
            if (!IsSafeLeftoverCandidate(leaf, norm))
            {
                failed++;
                errors.Add(UiText.Pick($"Korunan yol, dokunulmadı: {norm}", $"Blocked protected path: {norm}"));
                continue;
            }

            var size = Directory.Exists(norm)
                ? MeasureDirectorySize(norm)
                : (File.Exists(norm) ? new FileInfo(norm).Length : 0L);

            var res = _recycleMover(norm);
            if (res.Success)
            {
                moved++;
                freed += size;
                movedPaths.Add(norm);
            }
            else
            {
                failed++;
                errors.Add(res.Message);
            }
        }

        return new LeftoverCleanResult(moved, failed, freed, movedPaths, errors);
    }

    internal static bool IsSafeLeftoverCandidate(string? folderName, string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(folderName) || string.IsNullOrWhiteSpace(fullPath))
            return false;

        if (ProtectedLeftoverNames.Contains(folderName.Trim()) || VendorRootNames.Contains(folderName.Trim()))
            return false;

        string norm;
        try
        {
            norm = Path.GetFullPath(fullPath.Trim()).Replace('/', '\\').TrimEnd('\\');
        }
        catch
        {
            return false;
        }

        if (norm.Length <= 3 || norm.EndsWith(':'))
            return false;

        foreach (var blocked in ProtectedLeftoverNames)
        {
            if (norm.Equals($@"C:\{blocked}", StringComparison.OrdinalIgnoreCase) ||
                norm.EndsWith($@"\{blocked}", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Drops trailing version and architecture text: "7-Zip 24.08 (x64)" becomes "7-Zip".</summary>
    internal static string StripVersionSuffix(string displayName)
    {
        var current = displayName.Trim();
        while (true)
        {
            var next = VersionSuffixRegex().Replace(current, string.Empty).TrimEnd(' ', '-');
            if (next.Length == 0 || next.Length == current.Length)
                return current;
            current = next;
        }
    }

    [GeneratedRegex(
        @"(\s*\([^()]*(x86|x64|arm64|\d+[- ]?bit|\d+\.\d+)[^()]*\)|\s+(v|version\s+)?\d+(\.\d+)+[\w.+-]*|\s+(x86|x64|arm64|32-bit|64-bit)|\s*\((user|machine)\))$",
        RegexOptions.IgnoreCase)]
    private static partial Regex VersionSuffixRegex();

    [GeneratedRegex(@"^(app-|v)?\d+(\.\d+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionFolderRegex();

    /// <summary>
    /// Folders: exact folder names accepted directly under a data root.
    /// Products: exact product names accepted one level inside a vendor root.
    /// </summary>
    private static (HashSet<string> Folders, HashSet<string> Products) BuildMatchNames(string appName, string? installLocation)
    {
        var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { appName.Trim(), StripVersionSuffix(appName) })
        {
            if (name.Length >= 3)
                products.Add(name);
        }

        var folders = new HashSet<string>(products, StringComparer.OrdinalIgnoreCase);
        var location = NormalizeDirectory(installLocation);
        if (location.Length > 0)
        {
            var leaf = Path.GetFileName(location);
            if (leaf.Length >= 3 && !GenericLeafNames.Contains(leaf) && !VersionFolderRegex().IsMatch(leaf))
                folders.Add(leaf);
        }

        folders.ExceptWith(VendorRootNames);
        folders.ExceptWith(ProtectedLeftoverNames);
        return (folders, products);
    }

    private static List<string> FindVendorProducts(string vendorDir, string vendor, HashSet<string> products)
    {
        var matches = new List<string>();
        if (UnsearchableRootNames.Contains(vendor))
            return matches;

        try
        {
            var vendorWord = vendor.Split(' ')[0];
            foreach (var child in Directory.EnumerateDirectories(vendorDir))
            {
                var name = Path.GetFileName(child);
                if (VendorRootNames.Contains(name))
                    continue;

                if (products.Contains(name) ||
                    products.Contains($"{vendor} {name}") ||
                    products.Contains($"{vendorWord} {name}"))
                {
                    matches.Add(child);
                }
            }
        }
        catch
        {
            // Skip inaccessible vendor directory.
        }

        return matches;
    }

    private List<string> OtherInstallLocations(string appName) =>
        _installedPrograms()
            .Where(p => !p.DisplayName.Equals(appName.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(p => NormalizeDirectory(p.InstallLocation))
            .Where(p => p.Length > 0)
            .ToList();

    private static bool IsUsedByOtherProgram(string dir, List<string> otherInstalls)
    {
        var candidate = NormalizeDirectory(dir);
        return otherInstalls.Any(other =>
            other.Equals(candidate, StringComparison.OrdinalIgnoreCase) ||
            other.StartsWith(candidate + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            var cleaned = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            return Path.IsPathRooted(cleaned)
                ? Path.GetFullPath(cleaned).TrimEnd('\\')
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Text of the confirmation shown before leftovers are cleaned: every full path that will be moved.</summary>
    internal static string BuildCleanConfirmation(IReadOnlyList<string> paths)
    {
        var list = string.Join(Environment.NewLine, paths);
        return UiText.Pick(
            $"Aşağıdaki klasörler içindeki her şeyle birlikte Geri Dönüşüm Kutusu'na taşınacak:\n\n{list}\n\nBunlar ayarlarınızı ve kayıtlı verilerinizi içerebilir. Devam edilsin mi?",
            $"The following folders, with everything inside, will be moved to the Recycle Bin:\n\n{list}\n\nThey may contain your settings and saved data. Continue?");
    }

    private static long MeasureDirectorySize(string dirPath)
    {
        long total = 0;
        try
        {
            var opts = new System.IO.EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", opts))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    // Ignore unreadable file.
                }
            }
        }
        catch
        {
            // Ignore unreadable directory.
        }
        return total;
    }

    private static long ParseEstimatedSizeKb(object? value)
    {
        if (value is null) return 0;
        try
        {
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Splits a registry uninstall command into program and arguments. For an unquoted path with spaces,
    /// the path grows space by space until it names an existing file.
    /// </summary>
    internal static (string FileName, string Arguments) SplitCommandLine(
        string commandLine,
        Func<string, bool>? fileExists = null)
    {
        var trimmed = commandLine.Trim();
        if (trimmed.Length == 0)
            return (string.Empty, string.Empty);

        if (trimmed[0] == '"')
        {
            var endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
            {
                var file = trimmed[1..endQuote].Trim();
                var args = trimmed[(endQuote + 1)..].Trim();
                return (file, args);
            }
        }

        // "MsiExec.exe /X{GUID}", also written without the space, and bare "RunDll32 x.dll,Entry".
        var toolMatch = SystemToolRegex().Match(trimmed);
        if (toolMatch.Success)
            return (toolMatch.Groups[1].Value, trimmed[toolMatch.Length..].Trim());

        var exists = fileExists ?? File.Exists;
        for (var end = trimmed.IndexOf(' '); ; end = trimmed.IndexOf(' ', end + 1))
        {
            var candidate = (end < 0 ? trimmed : trimmed[..end]).TrimEnd();
            var expanded = Environment.ExpandEnvironmentVariables(candidate);
            if (Path.IsPathRooted(expanded) && Path.HasExtension(expanded) && exists(expanded))
                return (candidate, end < 0 ? string.Empty : trimmed[end..].Trim());
            if (end < 0)
                break;
        }

        var firstSpace = trimmed.IndexOf(' ');
        if (firstSpace < 0)
            return (trimmed, string.Empty);

        return (trimmed[..firstSpace].Trim(), trimmed[(firstSpace + 1)..].Trim());
    }

    /// <summary>The System32 file name for a bare msiexec or rundll32 command, otherwise null.</summary>
    internal static string? SystemToolName(string fileName) => fileName.ToLowerInvariant() switch
    {
        "msiexec" or "msiexec.exe" => "msiexec.exe",
        "rundll32" or "rundll32.exe" => "rundll32.exe",
        _ => null
    };

    [GeneratedRegex(@"^(msiexec(\.exe)?|rundll32(\.exe)?)(?=\s|/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SystemToolRegex();
}
