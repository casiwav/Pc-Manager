using System.IO;
using System.Runtime.InteropServices;

namespace Fosheptic.Scanner.SystemTools;

internal enum CleanGroupKind
{
    TemporaryFiles,
    WindowsUpdate,
    WindowsCache,
    Logs,
    CrashReports,
    BrowserCache,
    AppCache,
    DeveloperCache,
    ShaderCache,
    GameDownloads,
    SetupLeftovers,
    RecycleBin
}

/// <summary>One folder the clean may empty. Files newer than <paramref name="MinimumAge"/> are always kept.</summary>
internal sealed record CleanSource(
    string Id,
    CleanGroupKind Group,
    string Name,
    string Path,
    TimeSpan MinimumAge,
    string? OwnerProcess = null)
{
    /// <summary>Only files of these names directly in the folder; everything else in it stays.</summary>
    internal IReadOnlyList<string>? Files { get; init; }

    /// <summary>The program that uses this cache keeps this file open while it runs.</summary>
    internal string? LockFile { get; init; }

    /// <summary>The folder itself goes as well, not only what is in it.</summary>
    internal bool WholeFolder { get; init; }
}

internal sealed record CleanSourcePreview(CleanSource Source, long Bytes, int Files, int KeptRecent, long KeptRecentBytes = 0)
{
    /// <summary>Null when nothing uses it; otherwise it can only be cleaned after this program is closed.</summary>
    internal string? OpenIn { get; init; }
}

/// <summary>A program that is open right now, and what it keeps from being cleaned.</summary>
internal sealed record CleanOpenApp(string Name, long Bytes, int Files, bool CanClose);

internal sealed record CleanGroupPreview(
    CleanGroupKind Kind,
    long Bytes,
    int Files,
    bool SelectedByDefault,
    IReadOnlyList<CleanSourcePreview> Sources,
    IReadOnlyList<CleanOpenApp> OpenApps)
{
    /// <summary>Too new to be deleted: a running installer or program may still need it.</summary>
    internal long RecentBytes { get; init; }

    /// <summary>Windows has to restart to finish an update; until then its files stay.</summary>
    internal long WaitingBytes { get; init; }

    /// <summary>The user's setting keeps this group; only an own tick in the preview cleans it.</summary>
    internal bool Protected { get; init; }
}

internal sealed record CleanProgress(CleanGroupKind Group, string SourceName, long FreedBytes, int DeletedFiles);

internal sealed record CleanGroupResult(CleanGroupKind Kind, long FreedBytes, int DeletedFiles, int SkippedFiles)
{
    internal long InUseBytes { get; init; }
    internal long RecentBytes { get; init; }
    internal int DeniedFiles { get; init; }
}

internal sealed record GuidedCleanResult(
    IReadOnlyList<CleanGroupResult> Groups,
    IReadOnlyList<string> SkippedRunningApps,
    bool Cancelled)
{
    internal long FreedBytes => Groups.Sum(g => g.FreedBytes);
    internal int DeletedFiles => Groups.Sum(g => g.DeletedFiles);
    internal int SkippedFiles => Groups.Sum(g => g.SkippedFiles);

    /// <summary>Files another program held to the end. Windows can delete them at the next restart.</summary>
    internal IReadOnlyList<string> InUse { get; init; } = [];

    internal long InUseBytes => Groups.Sum(g => g.InUseBytes);
    internal bool WaitsForRestart { get; init; }
}

internal interface IRecycleBin
{
    (long Bytes, int Items) Query();
    bool Empty();
}

/// <summary>
/// The one cleaning engine: a preview over every place in <see cref="CleanPlaces"/>, then one clean of what the user ticked.
/// Only cache, temp, log and report folders are ever listed; documents, downloads and saved logins are not reachable from here.
/// Whatever stays is reported with its reason: open program, too new, or an update that waits for a restart.
/// </summary>
internal sealed class GuidedCleanService
{
    private readonly Func<IReadOnlyList<CleanSource>> _discover;
    private readonly IRecycleBin _recycleBin;
    private readonly IOpenApps _apps;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<bool> _updateWaits;

    internal GuidedCleanService(
        Func<IReadOnlyList<CleanSource>>? discover = null,
        IRecycleBin? recycleBin = null,
        IOpenApps? apps = null,
        Func<DateTime>? utcNow = null,
        Func<bool>? updateWaits = null)
    {
        _discover = discover ?? (() => CleanPlaces.Discover());
        _recycleBin = recycleBin ?? new WindowsRecycleBin();
        _apps = apps ?? new WindowsOpenApps();
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _updateWaits = updateWaits ?? FileRemover.UpdateWaitsForRestart;
    }

    /// <summary>Groups that cost the user something (slower first game start, new downloads, lost files) start unticked.</summary>
    internal static bool IsSelectedByDefault(CleanGroupKind kind) =>
        kind is not (CleanGroupKind.ShaderCache or CleanGroupKind.DeveloperCache or CleanGroupKind.GameDownloads
            or CleanGroupKind.SetupLeftovers or CleanGroupKind.RecycleBin);

    internal IReadOnlyList<CleanGroupPreview> Preview(
        bool protectGameShaderCaches = false,
        IReadOnlyList<string>? exclusions = null,
        CancellationToken token = default)
    {
        using var rights = FileRemover.UseBackupRights();
        var updateWaits = _updateWaits();
        var open = new OpenAppFinder(_apps);
        var groups = new List<CleanGroupPreview>();
        foreach (var group in AllowedSources(exclusions).GroupBy(s => s.Group).OrderBy(g => g.Key))
        {
            var free = new List<CleanSourcePreview>();
            var held = new List<CleanSourcePreview>();
            long waiting = 0, recent = 0;
            foreach (var source in group)
            {
                token.ThrowIfCancellationRequested();
                var preview = Measure(source, exclusions, token);
                if (updateWaits && BelongsToUpdate(source))
                {
                    waiting += preview.Bytes + preview.KeptRecentBytes;
                    continue;
                }
                recent += preview.KeptRecentBytes;
                if (preview.Files == 0) continue;
                if (open.Of(source) is { } app) held.Add(preview with { OpenIn = app });
                else free.Add(preview);
            }

            // A group that only holds what stays is listed too: it says why it stays.
            if (free.Count == 0 && held.Count == 0 && waiting == 0 && recent == 0) continue;
            var isProtected = protectGameShaderCaches && group.Key == CleanGroupKind.ShaderCache;
            groups.Add(new CleanGroupPreview(
                group.Key,
                free.Sum(p => p.Bytes),
                free.Sum(p => p.Files),
                IsSelectedByDefault(group.Key) && free.Count > 0,
                free.Concat(held).OrderByDescending(p => p.Bytes).ToList(),
                held.GroupBy(h => h.OpenIn!, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new CleanOpenApp(g.Key, g.Sum(p => p.Bytes), g.Sum(p => p.Files), open.CanClose(g.Key)))
                    .OrderByDescending(a => a.Bytes).ToList())
            {
                RecentBytes = recent,
                WaitingBytes = waiting,
                Protected = isProtected
            });
        }

        var (binBytes, binItems) = _recycleBin.Query();
        if (binItems > 0)
            groups.Add(new CleanGroupPreview(CleanGroupKind.RecycleBin, binBytes, binItems, false, [], []));

        return groups;
    }

    /// <summary>
    /// Cleans the ticked groups. <paramref name="closeApps"/> are programs of the preview the user wants closed first; their
    /// caches are cleaned as well. <paramref name="onlyPaths"/> narrows it down to single folders.
    /// </summary>
    internal GuidedCleanResult Clean(
        IReadOnlyCollection<CleanGroupKind> selected,
        bool protectGameShaderCaches = false,
        IReadOnlyList<string>? exclusions = null,
        IProgress<CleanProgress>? progress = null,
        CancellationToken token = default,
        IReadOnlyCollection<string>? closeApps = null,
        IReadOnlySet<string>? onlyPaths = null)
    {
        ArgumentNullException.ThrowIfNull(selected);
        using var rights = FileRemover.UseBackupRights();
        var updateWaits = _updateWaits();
        var open = new OpenAppFinder(_apps);
        var places = AllowedSources(exclusions)
            .Where(s => !(protectGameShaderCaches && s.Group == CleanGroupKind.ShaderCache))
            .Where(s => onlyPaths is null || onlyPaths.Contains(s.Path))
            .ToList();

        // Who holds what is asked before anything is closed: a closed program no longer says which cache was its own.
        var wanted = new List<CleanSource>();
        var toClose = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in places)
        {
            var app = open.Of(source);
            var closing = app is not null && closeApps?.Contains(app, StringComparer.OrdinalIgnoreCase) == true;
            if (closing) toClose.Add(app!);
            if (closing || selected.Contains(source.Group)) wanted.Add(source);
        }
        foreach (var app in toClose)
        {
            if (token.IsCancellationRequested) break;
            progress?.Report(new CleanProgress(CleanGroupKind.AppCache, app, 0, 0));
            open.Close(app);
        }

        var stillOpen = new OpenAppFinder(_apps);
        var running = new List<string>();
        var tallies = new SortedDictionary<CleanGroupKind, Tally>();
        var retry = new List<(CleanGroupKind Group, FileInfo File, long Length)>();
        var emptied = new List<CleanSource>();
        var waits = false;
        long totalFreed = 0;
        var totalDeleted = 0;

        foreach (var source in wanted.OrderBy(s => s.Group))
        {
            if (token.IsCancellationRequested) break;
            if (!tallies.TryGetValue(source.Group, out var tally)) tallies[source.Group] = tally = new Tally();
            if (updateWaits && BelongsToUpdate(source))
            {
                waits |= Directory.Exists(source.Path);
                continue;
            }
            // Checked again here: the browser may have been opened after the preview.
            if (stillOpen.Of(source) is { } app)
            {
                if (Directory.Exists(source.Path)) running.Add(app);
                continue;
            }

            progress?.Report(new CleanProgress(source.Group, source.Name, totalFreed, totalDeleted));
            foreach (var file in EnumerateCandidates(source, exclusions, f => tally.Recent += LengthOf(f)))
            {
                if (token.IsCancellationRequested) break;
                var length = LengthOf(file);
                switch (FileRemover.Delete(file))
                {
                    case RemoveOutcome.Removed:
                        tally.Freed += length;
                        tally.Deleted++;
                        totalFreed += length;
                        if (++totalDeleted % 200 == 0)
                            progress?.Report(new CleanProgress(source.Group, source.Name, totalFreed, totalDeleted));
                        break;
                    case RemoveOutcome.InUse:
                        retry.Add((source.Group, file, length));
                        break;
                    case RemoveOutcome.Denied:
                        tally.Denied++;
                        break;
                }
            }
            emptied.Add(source);
        }

        // Many files are only held for a moment (a virus scan, a program that is just closing), so they get a second try.
        var inUse = new List<string>();
        if (retry.Count > 0 && !token.IsCancellationRequested) token.WaitHandle.WaitOne(600);
        foreach (var (group, file, length) in retry)
        {
            var tally = tallies[group];
            var outcome = token.IsCancellationRequested ? RemoveOutcome.InUse : FileRemover.Delete(file);
            if (outcome == RemoveOutcome.Removed)
            {
                tally.Freed += length;
                tally.Deleted++;
            }
            else if (outcome is RemoveOutcome.InUse or RemoveOutcome.Denied)
            {
                tally.InUse++;
                tally.InUseBytes += length;
                inUse.Add(file.FullName);
            }
        }

        if (!token.IsCancellationRequested)
            foreach (var source in emptied) RemoveEmptyFolders(source, exclusions);

        var results = tallies.Select(t => new CleanGroupResult(t.Key, t.Value.Freed, t.Value.Deleted, t.Value.InUse + t.Value.Denied)
        {
            InUseBytes = t.Value.InUseBytes,
            RecentBytes = t.Value.Recent,
            DeniedFiles = t.Value.Denied
        }).ToList();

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
            token.IsCancellationRequested)
        {
            InUse = inUse,
            WaitsForRestart = waits
        };
    }

    private sealed class Tally
    {
        internal long Freed, InUseBytes, Recent;
        internal int Deleted, InUse, Denied;
    }

    /// <summary>Which program holds which place. Every program and lock file is only asked about once per run.</summary>
    private sealed class OpenAppFinder(IOpenApps apps)
    {
        private readonly Dictionary<string, string?> _holders = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _running = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _processes = new(StringComparer.OrdinalIgnoreCase);

        internal string? Of(CleanSource source)
        {
            string? process = null;
            if (source.OwnerProcess is { } owner)
            {
                if (!_running.TryGetValue(owner, out var runs)) _running[owner] = runs = apps.IsRunning(owner);
                if (runs) process = owner;
            }
            if (process is null && source.LockFile is { } file)
            {
                if (!_holders.TryGetValue(file, out process)) _holders[file] = process = apps.HolderOf(file, source.Name);
            }
            if (process is null) return null;
            if (!_processes.TryGetValue(source.Name, out var known))
                _processes[source.Name] = known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            known.Add(process);
            return source.Name;
        }

        internal bool CanClose(string app) => _processes.TryGetValue(app, out var all) && all.All(apps.CanClose);

        internal void Close(string app)
        {
            if (!CanClose(app)) return;
            foreach (var process in _processes[app]) apps.Close(process);
        }
    }

    private static bool BelongsToUpdate(CleanSource source) => source.Id is "win-update-download" or "win-setup" or "win-old";

    private IEnumerable<CleanSource> AllowedSources(IReadOnlyList<string>? exclusions)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in _discover())
        {
            if (CacheExclusionPolicy.IsExcluded(source.Id, source.Name, source.Path, exclusions)) continue;
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Path)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { continue; }
            // Two rules can lead to the same folder (TEMP and its usual place): count it once.
            if (seen.Add(source.Files is null ? full : full + "|" + string.Join('|', source.Files)))
                yield return source with { Path = full };
        }
    }

    private CleanSourcePreview Measure(CleanSource source, IReadOnlyList<string>? exclusions, CancellationToken token)
    {
        long bytes = 0, recentBytes = 0;
        int files = 0, recent = 0;
        foreach (var file in EnumerateCandidates(source, exclusions, f => { recent++; recentBytes += LengthOf(f); }))
        {
            token.ThrowIfCancellationRequested();
            bytes += LengthOf(file);
            files++;
        }
        return new CleanSourcePreview(source, bytes, files, recent, recentBytes);
    }

    private static long LengthOf(FileInfo file)
    {
        try { return file.Length; }
        catch (IOException) { return 0; } // gone since it was listed
    }

    /// <summary>The same rule decides what is counted and what is deleted, so the preview cannot promise something else.</summary>
    private IEnumerable<FileInfo> EnumerateCandidates(CleanSource source, IReadOnlyList<string>? exclusions, Action<FileInfo> onRecent)
    {
        var root = new DirectoryInfo(source.Path);
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) yield break;

        var newestAllowed = _utcNow() - source.MinimumAge;
        var found = source.Files is null
            ? root.EnumerateFiles("*", Recursive)
            : source.Files.SelectMany(pattern => root.EnumerateFiles(pattern, OneFolder));
        foreach (var file in found)
        {
            if (CacheExclusionPolicy.ShouldSkipPath(file.FullName, exclusions)) continue;
            if (source.MinimumAge > TimeSpan.Zero && NewestTime(file) > newestAllowed)
            {
                onRecent(file);
                continue;
            }
            yield return file;
        }
    }

    private void RemoveEmptyFolders(CleanSource source, IReadOnlyList<string>? exclusions)
    {
        if (source.Files is not null) return;
        var root = new DirectoryInfo(source.Path);
        if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) return;
        var newestAllowed = _utcNow() - source.MinimumAge;

        var folders = new List<DirectoryInfo>();
        var open = new Stack<DirectoryInfo>([root]);
        while (open.TryPop(out var folder))
        {
            if (folder != root || source.WholeFolder) folders.Add(folder);
            try
            {
                foreach (var entry in folder.EnumerateFileSystemInfos("*", WithLinks))
                {
                    var isLink = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                    if (entry is DirectoryInfo sub && !isLink) open.Push(sub);
                    // An old Windows holds links to its own folders. The link goes, never what it points to.
                    else if (isLink && source.WholeFolder)
                    {
                        if (entry is DirectoryInfo) FileRemover.DeleteFolder(entry.FullName);
                        else FileRemover.Delete((FileInfo)entry);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        foreach (var folder in folders.OrderByDescending(d => d.FullName.Length))
        {
            // Creation time only: deleting the files above has just changed the write time.
            if (source.MinimumAge > TimeSpan.Zero && folder.CreationTimeUtc > newestAllowed) continue;
            if (CacheExclusionPolicy.ShouldSkipPath(folder.FullName, exclusions)) continue;
            FileRemover.DeleteFolder(folder.FullName); // a folder with anything left in it stays
        }
    }

    private static readonly EnumerationOptions Recursive = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly EnumerationOptions OneFolder = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    private static readonly EnumerationOptions WithLinks = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    // An unpacked archive keeps its old write time, so the creation time has to count as well.
    private static DateTime NewestTime(FileInfo file) =>
        file.CreationTimeUtc > file.LastWriteTimeUtc ? file.CreationTimeUtc : file.LastWriteTimeUtc;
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
