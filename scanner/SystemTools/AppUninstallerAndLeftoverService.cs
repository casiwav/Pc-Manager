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
    bool PerUser = false)
{
    /// <summary>The program's own .exe, from the icon Windows shows for it.</summary>
    public string MainExe { get; init; } = string.Empty;

    /// <summary>Folders this entry points at; a folder another program points at is never offered.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    public bool Removed { get; init; }

    public string VersionText => Removed ? UiText.Pick("Kaldırıldı", "Removed") : Version;
}

internal sealed record LeftoverItemEntry(
    string Path,
    string Name,
    string Scope,
    long SizeBytes)
{
    public LeftoverKind Kind { get; init; } = LeftoverKind.Folder;

    /// <summary>The value, task, service or rule name; empty for files and keys.</summary>
    public string Data { get; init; } = string.Empty;

    /// <summary>The program a firewall rule names.</summary>
    public string Target { get; init; } = string.Empty;
}

/// <summary>Where leftovers are looked for. Empty entries are skipped.</summary>
internal sealed record LeftoverRoots(
    string Roaming,
    string Local,
    string LocalLow,
    string ProgramData,
    IReadOnlyList<string> ProgramFiles,
    IReadOnlyList<string> Shortcuts,
    IReadOnlyList<string> Personal)
{
    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    internal static LeftoverRoots Windows()
    {
        var profile = Folder(Environment.SpecialFolder.UserProfile);
        return new(
            Folder(Environment.SpecialFolder.ApplicationData),
            Folder(Environment.SpecialFolder.LocalApplicationData),
            profile.Length == 0 ? string.Empty : Path.Combine(profile, "AppData", "LocalLow"),
            Folder(Environment.SpecialFolder.CommonApplicationData),
            [Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86)],
            [
                Folder(Environment.SpecialFolder.Programs), Folder(Environment.SpecialFolder.CommonPrograms),
                Folder(Environment.SpecialFolder.DesktopDirectory), Folder(Environment.SpecialFolder.CommonDesktopDirectory)
            ],
            [
                Folder(Environment.SpecialFolder.MyDocuments), Folder(Environment.SpecialFolder.DesktopDirectory),
                Folder(Environment.SpecialFolder.MyPictures), Folder(Environment.SpecialFolder.MyMusic),
                Folder(Environment.SpecialFolder.MyVideos), profile.Length == 0 ? string.Empty : Path.Combine(profile, "Downloads")
            ]);
    }
}

internal sealed record LeftoverCleanResult(
    int MovedCount,
    int FailedCount,
    long FreedBytes,
    IReadOnlyList<string> MovedPaths,
    IReadOnlyList<string> Errors)
{
    /// <summary>Where copies of removed keys, tasks, services and rules were saved; empty when none were.</summary>
    public string BackupFolder { get; init; } = string.Empty;
}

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
    private readonly LeftoverRoots _roots;
    private readonly ILeftoverSystem _system;
    private readonly RemovedProgramStore _store;
    private readonly Func<string, FindingCleanResult> _recycleMover;
    private readonly string _backupRoot;

    /// <summary>With an overridden folder, nothing else of the real PC is read unless it is passed too.</summary>
    internal AppUninstallerAndLeftoverService(
        string? roamingAppDataOverride = null,
        string? localAppDataOverride = null,
        string? programDataOverride = null,
        Func<string, FindingCleanResult>? recycleMoverOverride = null,
        Func<IReadOnlyList<InstalledProgramEntry>>? installedProgramsOverride = null,
        LeftoverRoots? roots = null,
        ILeftoverSystem? system = null,
        RemovedProgramStore? store = null,
        string? backupRootOverride = null)
    {
        var isolated = roamingAppDataOverride is not null || localAppDataOverride is not null || programDataOverride is not null;
        _installedPrograms = installedProgramsOverride ?? ListInstalledPrograms;
        _roots = roots ?? (isolated
            ? new LeftoverRoots(roamingAppDataOverride ?? string.Empty, localAppDataOverride ?? string.Empty, string.Empty,
                programDataOverride ?? string.Empty, [], [], [])
            : LeftoverRoots.Windows());
        _system = system ?? (isolated ? new NoLeftoverSystem() : new WindowsLeftoverSystem());
        _store = store ?? new RemovedProgramStore();
        _recycleMover = recycleMoverOverride ?? FindingCleaner.MoveFindingToRecycleBin;
        _backupRoot = backupRootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "leftover-backups");
    }

    /// <summary>The installed programs, followed by the ones removed since an earlier look.</summary>
    internal IReadOnlyList<InstalledProgramEntry> ListInstalledAndRemoved()
    {
        var installed = _installedPrograms();
        return
        [
            .. installed,
            .. _store.Update(installed).Select(r => r.Program with { Removed = true })
        ];
    }

    /// <summary>Waits for the uninstall entry to disappear; false when it is still there after the time limit.</summary>
    internal async Task<bool> WaitUntilRemovedAsync(
        InstalledProgramEntry app,
        TimeSpan interval,
        TimeSpan limit,
        CancellationToken cancellationToken)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            if (!await Task.Run(() => IsStillInstalled(app.DisplayName, app.InstallLocation), cancellationToken).ConfigureAwait(false))
                return true;
        }
        return false;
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

                            var displayName = WindowsFacts.RegistryText(sub.GetValue("DisplayName"));
                            var uninstallString = WindowsFacts.RegistryText(sub.GetValue("UninstallString"));
                            if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(uninstallString))
                                continue;

                            var publisher = WindowsFacts.RegistryText(sub.GetValue("Publisher")) ?? string.Empty;
                            var version = WindowsFacts.RegistryText(sub.GetValue("DisplayVersion")) ?? string.Empty;
                            var installLocation = WindowsFacts.RegistryText(sub.GetValue("InstallLocation")) ?? string.Empty;
                            var sizeKb = ParseEstimatedSizeKb(sub.GetValue("EstimatedSize"));

                            var dedupKey = $"{displayName}|{version}|{uninstallString}";
                            if (!seen.Add(dedupKey))
                                continue;

                            results.Add(Describe(
                                new InstalledProgramEntry(
                                    displayName,
                                    publisher,
                                    version,
                                    installLocation,
                                    uninstallString,
                                    sizeKb,
                                    PerUser: root == Registry.CurrentUser),
                                WindowsFacts.RegistryText(sub.GetValue("DisplayIcon"))));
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

            if (Path.GetFileName(resolvedExe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
                arguments = RemoveInsteadOfRepair(arguments);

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

    /// <summary>"/I{GUID}" opens change-or-repair; "/X{GUID}" removes.</summary>
    internal static string RemoveInsteadOfRepair(string arguments) => MsiInstallSwitchRegex().Replace(arguments, "/X", 1);

    [GeneratedRegex(@"(?<![^\s])/I(?=\s*\{)", RegexOptions.IgnoreCase)]
    private static partial Regex MsiInstallSwitchRegex();

    /// <summary>Adds the program's .exe and folders; fills a missing install folder when one is plainly the program's own.</summary>
    internal static InstalledProgramEntry Describe(InstalledProgramEntry entry, string? displayIcon)
    {
        var icon = (displayIcon ?? string.Empty).Trim();
        var comma = icon.LastIndexOf(',');
        if (comma > 0) icon = icon[..comma];
        icon = icon.Trim().Trim('"');
        var exe = icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? icon : string.Empty;

        var uninstaller = SplitCommandLine(entry.UninstallString, File.Exists).FileName.Trim('"');
        var pointed = new[] { exe, uninstaller }
            .Select(p => Path.IsPathRooted(p) ? NormalizeDirectory(Path.GetDirectoryName(p)) : string.Empty)
            .Where(p => p.Length > 0)
            .ToList();

        var location = entry.InstallLocation;
        var product = NameKey(StripVersionSuffix(entry.DisplayName));
        if (NormalizeDirectory(location).Length == 0)
        {
            location = pointed.FirstOrDefault(dir =>
            {
                var leaf = NameKey(Path.GetFileName(dir));
                return leaf.Length >= 4 && !GenericLeafNames.Contains(leaf) && product.Contains(leaf, StringComparison.Ordinal);
            }) ?? location;
        }

        var own = NormalizeDirectory(entry.InstallLocation);
        return entry with
        {
            InstallLocation = location,
            MainExe = exe,
            Folders = own.Length > 0 ? [own, .. pointed] : pointed
        };
    }

    /// <summary>Letters and digits only, so "OBS Studio" and "obs-studio" are the same name.</summary>
    internal static string NameKey(string? name) =>
        string.Concat((name ?? string.Empty).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    internal IReadOnlyList<LeftoverItemEntry> ScanProgramLeftovers(InstalledProgramEntry app) =>
        ScanProgramLeftovers(app.DisplayName, app.InstallLocation, app.Publisher, app.MainExe);

    internal IReadOnlyList<LeftoverItemEntry> ScanProgramLeftovers(
        string appName,
        string? installLocation = null,
        string? publisher = null,
        string? mainExe = null)
    {
        if (string.IsNullOrWhiteSpace(appName) || appName.Trim().Length < 3)
            return [];

        // An installed program's folders are not leftovers.
        if (IsStillInstalled(appName, installLocation))
            return [];

        var names = BuildMatchNames(appName, installLocation, mainExe);
        if (names.Folders.Count == 0)
            return [];

        var others = OtherPrograms(appName);
        var publisherKey = PublisherKey(publisher);
        // A folder named after the maker is shared with the maker's other programs.
        if (publisherKey.Length > 0 && others.Publishers.Contains(publisherKey))
            names.Folders.Remove(publisherKey);
        names.Folders.ExceptWith(others.Names);
        names.Products.ExceptWith(others.Names);

        var results = new List<LeftoverItemEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string dir, string scope)
        {
            var folderName = Path.GetFileName(dir.TrimEnd('\\'));
            if (!IsSafeLeftoverCandidate(folderName, dir) ||
                IsUsedByOtherProgram(dir, others.Folders) ||
                !seen.Add(NormalizeDirectory(dir)))
                return;

            results.Add(new LeftoverItemEntry(dir, folderName, scope, MeasureDirectorySize(dir)));
        }

        var firstWord = appName.Trim().Contains(' ') ? NameKey(appName.Trim().Split(' ')[0]) : string.Empty;
        bool HoldsProducts(string name) =>
            VendorRootNames.Contains(name) ||
            (publisherKey.Length > 0 && NameKey(name) == publisherKey) ||
            (firstWord.Length >= 3 && NameKey(name) == firstWord);

        var roots = new List<(string Scope, string Dir)>
        {
            ("AppData\\Roaming", _roots.Roaming),
            ("AppData\\Local", _roots.Local),
            ("AppData\\LocalLow", _roots.LocalLow),
            ("ProgramData", _roots.ProgramData)
        };
        roots.AddRange(_roots.ProgramFiles.Select(dir => ("Program Files", dir)));

        foreach (var (scope, rootDir) in roots)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
                continue;

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(rootDir))
                {
                    var folderName = Path.GetFileName(dir);
                    if (!VendorRootNames.Contains(folderName) && names.Folders.Contains(NameKey(folderName)))
                    {
                        Add(dir, scope);
                    }
                    else if (HoldsProducts(folderName))
                    {
                        // "Programs" is a per-user install root, not a vendor: the install folder name counts there too.
                        var wanted = folderName.Equals("Programs", StringComparison.OrdinalIgnoreCase) ? names.Folders : names.Products;
                        foreach (var child in FindVendorProducts(dir, folderName, wanted))
                            Add(child, scope);
                    }
                }
            }
            catch
            {
                // Skip inaccessible root directory.
            }
        }

        var location = NormalizeDirectory(installLocation);
        var ownFolder = IsOwnInstallFolder(location, names.Folders) && !IsUsedByOtherProgram(location, others.Folders);
        if (ownFolder && Directory.Exists(location))
            Add(location, "InstallLocation");

        // What points into the program's own folder belongs to it, wherever that reference is.
        var removedFolders = results.Select(r => r.Path).ToList();
        if (ownFolder) removedFolders.Add(location);
        results = results
            .OrderByDescending(l => l.SizeBytes)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        results.AddRange(FindShortcuts(removedFolders));
        results.AddRange(FindRegistryKeys(names.Products, HoldsProducts));
        results.AddRange(FindReferences(removedFolders));
        return results;
    }

    /// <summary>
    /// True when the folder can only be this program's: never a Windows, data or personal folder or one above them,
    /// never a shared installer folder, and right below a drive only under the program's own name.
    /// </summary>
    private bool IsOwnInstallFolder(string location, HashSet<string> names)
    {
        if (location.Length <= 3 || !IsSafeLeftoverCandidate(Path.GetFileName(location), location))
            return false;

        if (FindingCleaner.IsUnderProtectedWindowsPath(location) ||
            new[] { @"\Common Files\", @"\Package Cache", @"\InstallShield Installation Information" }
                .Any(shared => location.Contains(shared, StringComparison.OrdinalIgnoreCase)))
            return false;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var real = LeftoverRoots.Windows();
        var roots = new[] { _roots, real }
            .SelectMany(r => new[] { r.Roaming, r.Local, r.LocalLow, r.ProgramData }.Concat(r.ProgramFiles).Concat(r.Personal))
            .Append(profile)
            .Append(Path.Combine(real.Local, "Programs"))
            .Append(Path.GetTempPath())
            .Select(NormalizeDirectory)
            .Where(r => r.Length > 0);
        // The folder itself is one of them, or one of them lies inside it.
        if (roots.Any(r => IsSameOrInside(r, location)))
            return false;

        if (_roots.Personal.Concat(real.Personal).Select(NormalizeDirectory).Any(p => p.Length > 0 && IsSameOrInside(location, p)))
            return false;

        var parent = Path.GetDirectoryName(location);
        return parent is not null && (Path.GetDirectoryName(parent) is not null || names.Contains(NameKey(Path.GetFileName(location))));
    }

    private static bool IsSameOrInside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool PointsInto(string command, IReadOnlyList<string> folders)
    {
        var path = Environment.ExpandEnvironmentVariables(command.Trim()).TrimStart('"');
        if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path[4..];
        return folders.Any(f => path.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private IEnumerable<LeftoverItemEntry> FindShortcuts(IReadOnlyList<string> folders)
    {
        if (folders.Count == 0) yield break;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _roots.Shortcuts.Where(Directory.Exists))
        {
            foreach (var link in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                string? target;
                long size;
                try
                {
                    var bytes = File.ReadAllBytes(link);
                    size = bytes.Length;
                    target = LnkTargetParser.Parse(bytes).TargetPath;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (target is not null && PointsInto(target, folders) && seen.Add(link))
                    yield return new LeftoverItemEntry(link, Path.GetFileName(link), UiText.Pick("Kısayol", "Shortcut"), size) { Kind = LeftoverKind.Shortcut };
            }
        }
    }

    private static readonly HashSet<string> SharedRegistryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Classes", "Policies", "WOW6432Node", "RegisteredApplications", "Clients", "ODBC", "OEM",
        "Khronos", "Fosheptic"
    };

    private IEnumerable<LeftoverItemEntry> FindRegistryKeys(HashSet<string> products, Func<string, bool> holdsProducts)
    {
        foreach (var root in new[] { @"HKCU\Software", @"HKLM\SOFTWARE", @"HKLM\SOFTWARE\WOW6432Node" })
        {
            foreach (var name in _system.KeyNames(root))
            {
                if (SharedRegistryKeys.Contains(name)) continue;
                if (!VendorRootNames.Contains(name) && products.Contains(NameKey(name)))
                    yield return RegistryKeyItem($@"{root}\{name}", name);
                else if (holdsProducts(name))
                {
                    foreach (var child in _system.KeyNames($@"{root}\{name}"))
                    {
                        if (products.Contains(NameKey(child)) || products.Contains(NameKey($"{name} {child}")))
                            yield return RegistryKeyItem($@"{root}\{name}\{child}", child);
                    }
                }
            }
        }
    }

    private static LeftoverItemEntry RegistryKeyItem(string key, string name) =>
        new(key, name, UiText.Pick("Kayıt defteri", "Registry"), 0) { Kind = LeftoverKind.RegistryKey };

    private IEnumerable<LeftoverItemEntry> FindReferences(IReadOnlyList<string> folders)
    {
        if (folders.Count == 0) yield break;

        foreach (var run in _system.RunValues().Where(r => PointsInto(r.Command, folders)))
            yield return new LeftoverItemEntry(run.Key, run.Name, UiText.Pick("Açılış kaydı", "Startup entry"), 0) { Kind = LeftoverKind.RunValue, Data = run.Name };

        foreach (var task in _system.Tasks().Where(t => PointsInto(t.Command, folders)))
            yield return new LeftoverItemEntry(task.Command, task.Name.TrimStart('\\'), UiText.Pick("Zamanlanmış görev", "Scheduled task"), 0) { Kind = LeftoverKind.Task, Data = task.Name };

        foreach (var service in _system.Services().Where(s => PointsInto(s.Command, folders)))
            yield return new LeftoverItemEntry(service.Command, service.Name, UiText.Pick("Hizmet", "Service"), 0) { Kind = LeftoverKind.Service, Data = service.Name };

        foreach (var rule in _system.FirewallRules().Where(r => PointsInto(r.Command, folders)))
            yield return new LeftoverItemEntry(rule.Command, rule.Name, UiText.Pick("Güvenlik duvarı kuralı", "Firewall rule"), 0)
            {
                Kind = LeftoverKind.FirewallRule,
                Data = rule.Name,
                Target = rule.Command
            };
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

    /// <summary>Folders and shortcuts go to the Recycle Bin; everything else is saved to a file and then removed.</summary>
    internal LeftoverCleanResult CleanLeftovers(IReadOnlyList<LeftoverItemEntry> items, string appName, string? installLocation = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (IsStillInstalled(appName, installLocation))
            return new LeftoverCleanResult(0, items.Count, 0, [], [StillInstalledMessage(appName)]);

        var files = items.Where(i => i.Kind is LeftoverKind.Folder or LeftoverKind.Shortcut).Select(i => i.Path).ToList();
        var result = CleanLeftoversToRecycleBin(files, appName, installLocation);

        var moved = result.MovedCount;
        var failed = result.FailedCount;
        var done = result.MovedPaths.ToList();
        var errors = result.Errors.ToList();
        var backup = Path.Combine(_backupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        var others = items.Where(i => i.Kind is not (LeftoverKind.Folder or LeftoverKind.Shortcut)).ToList();
        foreach (var item in others)
        {
            if (_system.Remove(item, backup) is { } problem)
            {
                failed++;
                errors.Add(problem);
            }
            else
            {
                moved++;
                done.Add(Identity(item));
            }
        }

        return new LeftoverCleanResult(moved, failed, result.FreedBytes, done, errors) { BackupFolder = others.Count > 0 ? backup : string.Empty };
    }

    /// <summary>What <see cref="LeftoverCleanResult.MovedPaths"/> holds for an item that was removed.</summary>
    internal static string Identity(LeftoverItemEntry item) =>
        item.Kind is LeftoverKind.Folder or LeftoverKind.Shortcut ? Path.GetFullPath(item.Path) : $"{item.Kind}|{item.Path}|{item.Data}";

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
    /// Folders: names (as <see cref="NameKey"/>) accepted directly under a data root.
    /// Products: product names accepted one level inside a vendor folder and as registry keys.
    /// </summary>
    private static (HashSet<string> Folders, HashSet<string> Products) BuildMatchNames(string appName, string? installLocation, string? mainExe)
    {
        var products = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in new[] { appName.Trim(), StripVersionSuffix(appName) })
        {
            if (NameKey(name).Length >= 3)
                products.Add(NameKey(name));
        }

        var folders = new HashSet<string>(products, StringComparer.Ordinal);
        var location = NormalizeDirectory(installLocation);
        if (location.Length > 0)
        {
            var leaf = Path.GetFileName(location);
            if (leaf.Length >= 3 && !GenericLeafNames.Contains(leaf) && !VersionFolderRegex().IsMatch(leaf))
                folders.Add(NameKey(leaf));
        }

        // "Code.exe" keeps its data in "Code"; words every program uses say nothing.
        var exe = Path.GetFileNameWithoutExtension(mainExe ?? string.Empty);
        if (NameKey(exe).Length >= 4 && !GenericExeNames.Contains(NameKey(exe)) && !GenericLeafNames.Contains(exe))
            folders.Add(NameKey(exe));

        folders.ExceptWith(VendorRootNames.Select(NameKey));
        folders.ExceptWith(ProtectedLeftoverNames.Select(NameKey));
        return (folders, products);
    }

    private static readonly HashSet<string> GenericExeNames = new(StringComparer.Ordinal)
    {
        "update", "updater", "uninstall", "uninstaller", "unins000", "setup", "install", "installer", "launcher", "start",
        "main", "host", "helper", "service", "agent", "client", "server", "gui", "player", "editor", "viewer", "console"
    };

    private static readonly string[] CompanyWords =
        ["inc", "llc", "ltd", "limited", "corporation", "corp", "co", "gmbh", "company", "software", "technologies", "team", "ab", "sa", "sro"];

    /// <summary>"Acme Software Inc." → "acme".</summary>
    internal static string PublisherKey(string? publisher)
    {
        var words = (publisher ?? string.Empty).Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && CompanyWords.Contains(words[^1], StringComparer.OrdinalIgnoreCase))
            words.RemoveAt(words.Count - 1);
        var key = NameKey(string.Concat(words));
        return key.Length >= 3 ? key : string.Empty;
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

                if (products.Contains(NameKey(name)) ||
                    products.Contains(NameKey($"{vendor} {name}")) ||
                    products.Contains(NameKey($"{vendorWord} {name}")))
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

    /// <summary>What the other installed programs call their own.</summary>
    private (List<string> Folders, HashSet<string> Names, HashSet<string> Publishers) OtherPrograms(string appName)
    {
        var others = _installedPrograms()
            .Where(p => !p.DisplayName.Equals(appName.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        var folders = others
            .SelectMany(p => p.Folders.Prepend(p.InstallLocation))
            .Select(NormalizeDirectory)
            .Where(p => p.Length > 0)
            .ToList();
        var names = others.Select(p => NameKey(StripVersionSuffix(p.DisplayName))).ToHashSet(StringComparer.Ordinal);
        var publishers = others.Select(p => PublisherKey(p.Publisher)).Where(p => p.Length > 0).ToHashSet(StringComparer.Ordinal);
        return (folders, names, publishers);
    }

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
            $"Aşağıdakiler kaldırılacak:\n\n{list}\n\nKlasörler ve kısayollar içindekilerle birlikte Geri Dönüşüm Kutusu'na taşınır. Kayıt defteri, görev, hizmet ve güvenlik duvarı girdileri yedeği alındıktan sonra silinir. Ayarlarınız ve kayıtlı verileriniz de içinde olabilir. Devam edilsin mi?",
            $"The following will be removed:\n\n{list}\n\nFolders and shortcuts go to the Recycle Bin with everything inside. Registry, task, service and firewall entries are backed up and then deleted. Your settings and saved data may be among them. Continue?");
    }

    private static long MeasureDirectorySize(string dirPath) => FolderSize.Measure(dirPath).Bytes;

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
