using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Fosheptic.Scanner.SystemTools;

internal enum CleanGroupKind
{
    TemporaryFiles,
    WindowsUpdate,
    CrashReports,
    BrowserCache,
    AppCache,
    DeveloperCache,
    ShaderCache,
    RecycleBin
}

/// <summary>One folder the guided clean may empty. Files newer than <paramref name="MinimumAge"/> are always kept.</summary>
internal sealed record CleanSource(
    string Id,
    CleanGroupKind Group,
    string Name,
    string Path,
    TimeSpan MinimumAge,
    string? OwnerProcess = null);

internal sealed record CleanSourcePreview(CleanSource Source, long Bytes, int Files, int KeptRecent);

internal sealed record CleanGroupPreview(
    CleanGroupKind Kind,
    long Bytes,
    int Files,
    bool SelectedByDefault,
    IReadOnlyList<CleanSourcePreview> Sources,
    IReadOnlyList<string> SkippedRunningApps);

internal sealed record CleanProgress(CleanGroupKind Group, string SourceName, long FreedBytes, int DeletedFiles);

internal sealed record CleanGroupResult(CleanGroupKind Kind, long FreedBytes, int DeletedFiles, int SkippedFiles);

internal sealed record GuidedCleanResult(
    IReadOnlyList<CleanGroupResult> Groups,
    IReadOnlyList<string> SkippedRunningApps,
    bool Cancelled)
{
    internal long FreedBytes => Groups.Sum(g => g.FreedBytes);
    internal int DeletedFiles => Groups.Sum(g => g.DeletedFiles);
    internal int SkippedFiles => Groups.Sum(g => g.SkippedFiles);
}

internal interface IRecycleBin
{
    (long Bytes, int Items) Query();
    bool Empty();
}

/// <summary>
/// The "Clean my PC" flow: one preview over every cache cleaner, then one clean of the groups the user ticked.
/// Only cache, temp and report folders are ever listed; documents, downloads and saved logins are not reachable from here.
/// </summary>
internal sealed class GuidedCleanService
{
    /// <summary>Installers and running programs keep working files in temp folders, so a day of grace is kept.</summary>
    internal static readonly TimeSpan TempGrace = TimeSpan.FromHours(24);

    /// <summary>A downloaded update can wait for its restart; removing it too early makes Windows download it again.</summary>
    internal static readonly TimeSpan UpdateGrace = TimeSpan.FromDays(10);

    private readonly Func<IReadOnlyList<CleanSource>> _discover;
    private readonly IRecycleBin _recycleBin;
    private readonly Func<string, bool> _isRunning;
    private readonly Func<DateTime> _utcNow;

    internal GuidedCleanService(
        Func<IReadOnlyList<CleanSource>>? discover = null,
        IRecycleBin? recycleBin = null,
        Func<string, bool>? isRunning = null,
        Func<DateTime>? utcNow = null)
    {
        _discover = discover ?? DiscoverSources;
        _recycleBin = recycleBin ?? new WindowsRecycleBin();
        _isRunning = isRunning ?? IsProcessRunning;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Groups that cost the user something (slower first game start, new downloads, lost files) start unticked.</summary>
    internal static bool IsSelectedByDefault(CleanGroupKind kind) =>
        kind is not (CleanGroupKind.ShaderCache or CleanGroupKind.DeveloperCache or CleanGroupKind.RecycleBin);

    internal IReadOnlyList<CleanGroupPreview> Preview(
        bool protectGameShaderCaches = false,
        IReadOnlyList<string>? exclusions = null,
        CancellationToken token = default)
    {
        var groups = new List<CleanGroupPreview>();
        foreach (var group in AllowedSources(protectGameShaderCaches, exclusions).GroupBy(s => s.Group).OrderBy(g => g.Key))
        {
            var previews = new List<CleanSourcePreview>();
            var running = new List<string>();
            foreach (var source in group)
            {
                token.ThrowIfCancellationRequested();
                if (source.OwnerProcess is not null && _isRunning(source.OwnerProcess))
                {
                    if (Directory.Exists(source.Path)) running.Add(source.Name);
                    continue;
                }

                var preview = Measure(source, protectGameShaderCaches, exclusions, token);
                if (preview.Files > 0) previews.Add(preview);
            }

            if (previews.Count == 0 && running.Count == 0) continue;
            groups.Add(new CleanGroupPreview(
                group.Key,
                previews.Sum(p => p.Bytes),
                previews.Sum(p => p.Files),
                IsSelectedByDefault(group.Key) && previews.Count > 0,
                previews.OrderByDescending(p => p.Bytes).ToList(),
                running.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
        }

        var (binBytes, binItems) = _recycleBin.Query();
        if (binItems > 0)
            groups.Add(new CleanGroupPreview(CleanGroupKind.RecycleBin, binBytes, binItems, false, [], []));

        return groups;
    }

    internal GuidedCleanResult Clean(
        IReadOnlyCollection<CleanGroupKind> selected,
        bool protectGameShaderCaches = false,
        IReadOnlyList<string>? exclusions = null,
        IProgress<CleanProgress>? progress = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var results = new List<CleanGroupResult>();
        var running = new List<string>();
        long totalFreed = 0;
        var totalDeleted = 0;

        foreach (var group in AllowedSources(protectGameShaderCaches, exclusions)
                     .Where(s => selected.Contains(s.Group))
                     .GroupBy(s => s.Group)
                     .OrderBy(g => g.Key))
        {
            long freed = 0;
            int deleted = 0, skipped = 0;
            foreach (var source in group)
            {
                if (token.IsCancellationRequested) break;
                // Checked again here: the browser may have been opened after the preview.
                if (source.OwnerProcess is not null && _isRunning(source.OwnerProcess))
                {
                    if (Directory.Exists(source.Path)) running.Add(source.Name);
                    continue;
                }

                progress?.Report(new CleanProgress(group.Key, source.Name, totalFreed, totalDeleted));
                foreach (var file in EnumerateCandidates(source, protectGameShaderCaches, exclusions, null))
                {
                    if (token.IsCancellationRequested) break;
                    try
                    {
                        var length = file.Length;
                        if (file.IsReadOnly) file.IsReadOnly = false;
                        file.Delete();
                        freed += length;
                        totalFreed += length;
                        deleted++;
                        if (++totalDeleted % 200 == 0)
                            progress?.Report(new CleanProgress(group.Key, source.Name, totalFreed, totalDeleted));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skipped++;
                    }
                }

                if (!token.IsCancellationRequested)
                    RemoveEmptyFolders(source, protectGameShaderCaches, exclusions);
            }
            results.Add(new CleanGroupResult(group.Key, freed, deleted, skipped));
        }

        if (selected.Contains(CleanGroupKind.RecycleBin) && !token.IsCancellationRequested)
        {
            var before = _recycleBin.Query();
            progress?.Report(new CleanProgress(CleanGroupKind.RecycleBin, string.Empty, totalFreed, totalDeleted));
            _recycleBin.Empty();
            var after = _recycleBin.Query();
            results.Add(new CleanGroupResult(
                CleanGroupKind.RecycleBin,
                Math.Max(0, before.Bytes - after.Bytes),
                Math.Max(0, before.Items - after.Items),
                after.Items));
        }

        return new GuidedCleanResult(
            results,
            running.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            token.IsCancellationRequested);
    }

    private IEnumerable<CleanSource> AllowedSources(bool protectGameShaderCaches, IReadOnlyList<string>? exclusions)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in _discover())
        {
            if (CacheExclusionPolicy.IsExcluded(source.Id, source.Name, null, source.Path, protectGameShaderCaches, exclusions))
                continue;
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Path)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { continue; }
            // Several cleaners know the same folder (for example the DirectX shader cache): count it once.
            if (seen.Add(full)) yield return source with { Path = full };
        }
    }

    private CleanSourcePreview Measure(
        CleanSource source, bool protectShaders, IReadOnlyList<string>? exclusions, CancellationToken token)
    {
        long bytes = 0;
        var files = 0;
        var recent = 0;
        foreach (var file in EnumerateCandidates(source, protectShaders, exclusions, () => recent++))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                bytes += file.Length;
                files++;
            }
            catch (IOException)
            {
                // Gone since it was listed.
            }
        }
        return new CleanSourcePreview(source, bytes, files, recent);
    }

    /// <summary>The same rule decides what is counted and what is deleted, so the preview cannot promise something else.</summary>
    private IEnumerable<FileInfo> EnumerateCandidates(
        CleanSource source, bool protectShaders, IReadOnlyList<string>? exclusions, Action? onRecent)
    {
        var root = new DirectoryInfo(source.Path);
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) yield break;

        var newestAllowed = _utcNow() - source.MinimumAge;
        foreach (var file in root.EnumerateFiles("*", Recursive))
        {
            if (CacheExclusionPolicy.ShouldSkipPath(file.FullName, protectShaders, exclusions)) continue;
            if (source.MinimumAge > TimeSpan.Zero && NewestTime(file) > newestAllowed)
            {
                onRecent?.Invoke();
                continue;
            }
            yield return file;
        }
    }

    private void RemoveEmptyFolders(CleanSource source, bool protectShaders, IReadOnlyList<string>? exclusions)
    {
        var root = new DirectoryInfo(source.Path);
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) return;
        var newestAllowed = _utcNow() - source.MinimumAge;
        List<DirectoryInfo> folders;
        try { folders = root.EnumerateDirectories("*", Recursive).OrderByDescending(d => d.FullName.Length).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        foreach (var folder in folders)
        {
            // Creation time only: deleting the files above has just changed the write time.
            if (source.MinimumAge > TimeSpan.Zero && folder.CreationTimeUtc > newestAllowed) continue;
            if (CacheExclusionPolicy.ShouldSkipPath(folder.FullName, protectShaders, exclusions)) continue;
            try { folder.Delete(); } // not recursive: a folder with anything left in it stays
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static readonly EnumerationOptions Recursive = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    // An unpacked archive keeps its old write time, so the creation time has to count as well.
    private static DateTime NewestTime(FileInfo file) =>
        file.CreationTimeUtc > file.LastWriteTimeUtc ? file.CreationTimeUtc : file.LastWriteTimeUtc;

    internal static IReadOnlyList<CleanSource> DiscoverSources()
    {
        var list = new List<CleanSource>();

        foreach (var (id, label, _, path) in new PerformanceOptimizer().GetCacheTargets())
        {
            if (PerformanceOptimizer.IsProtectedSystemPath(path)) continue;
            var group = id switch
            {
                "user-temp" or "windows-temp" => CleanGroupKind.TemporaryFiles,
                "crash-dumps" => CleanGroupKind.CrashReports,
                _ => CleanGroupKind.ShaderCache
            };
            list.Add(new(id, group, label, path, group == CleanGroupKind.TemporaryFiles ? TempGrace : TimeSpan.Zero));
        }

        foreach (var spec in new DeepSystemCleanerAndRepair().DiscoverTargets())
        {
            if (!DeepSystemCleanerAndRepair.IsSafeDeepCleanPath(spec.Path)) continue;
            var group = spec.Category switch
            {
                "Windows Update" or "Delivery Optimization" => CleanGroupKind.WindowsUpdate,
                "Crash & Error Reports" => CleanGroupKind.CrashReports,
                _ => CleanGroupKind.ShaderCache
            };
            list.Add(new(spec.Id, group, spec.Name, spec.Path, group == CleanGroupKind.WindowsUpdate ? UpdateGrace : TimeSpan.Zero));
        }

        foreach (var spec in new AppCacheCleaner().DiscoverTargets())
        {
            if (!AppCacheCleaner.IsSafeAppCachePath(spec.Path)) continue;
            var group = spec.Category switch
            {
                "Developer Cache" => CleanGroupKind.DeveloperCache,
                "Windows Cache" => CleanGroupKind.WindowsUpdate,
                _ when spec.Category.StartsWith("Browser", StringComparison.OrdinalIgnoreCase) => CleanGroupKind.BrowserCache,
                _ => CleanGroupKind.AppCache
            };
            list.Add(new(spec.Id, group, spec.AppName, spec.Path,
                group == CleanGroupKind.WindowsUpdate ? UpdateGrace : TimeSpan.Zero, OwnerProcessOf(spec.Id)));
        }

        return list;
    }

    internal static string? OwnerProcessOf(string id) => id.Split('-')[0] switch
    {
        "chrome" => "chrome",
        "edge" => "msedge",
        "brave" => "brave",
        "firefox" => "firefox",
        "discord" => "Discord",
        "vscode" => "Code",
        _ => null
    };

    private static bool IsProcessRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }
}

internal sealed class WindowsRecycleBin : IRecycleBin
{
    private const uint NoConfirmationNoUiNoSound = 0x0001 | 0x0002 | 0x0004;

    public (long Bytes, int Items) Query()
    {
        var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
        return SHQueryRecycleBin(null, ref info) == 0
            ? (info.Bytes, (int)Math.Min(int.MaxValue, info.Items))
            : (0, 0);
    }

    public bool Empty() => SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmationNoUiNoSound) == 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public int Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref ShQueryRbInfo info);

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHEmptyRecycleBin(IntPtr owner, string? rootPath, uint flags);
}
