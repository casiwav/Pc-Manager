using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record FindingCleanResult(bool Success, string Message, string NormalizedPath, bool CanDeletePermanently = false);

internal sealed record RecycleFailure(string Path, string Reason, bool CanDeletePermanently);

internal sealed record RecycleBatch(IReadOnlyList<string> Moved, IReadOnlyList<RecycleFailure> Failed);

internal sealed record FindingTraceTarget(string? Path, string? Name, string? Source);

internal sealed record BatchTraceCleanResult(
    int CleanedItemsCount,
    int DeletedPrefetchCount,
    int DeletedRecentCount,
    int DeletedRegistryTraceCount,
    bool UsnJournalReset,
    IReadOnlyList<string> ClearedKeys,
    IReadOnlyList<string> Errors,
    bool ActuallyCleanedOnOs = false,
    int CleanedArtifactsCount = 0,
    string? RemainingLockedReason = null,
    string Summary = "",
    IReadOnlyList<string>? KeptOnDisk = null);

/// <summary>The registry places that remember what ran. Reading a missing key gives nothing.</summary>
internal interface ITraceRegistry
{
    string[] SubKeyNames(bool localMachine, string path);
    string[] ValueNames(bool localMachine, string path);
    object? Value(bool localMachine, string path, string name);

    /// <summary>Throws when Windows keeps the value.</summary>
    void DeleteValue(bool localMachine, string path, string name);
}

internal sealed class WindowsTraceRegistry : ITraceRegistry
{
    private static RegistryKey Root(bool localMachine) => localMachine ? Registry.LocalMachine : Registry.CurrentUser;

    private static T Read<T>(bool localMachine, string path, Func<RegistryKey, T> read, T none)
    {
        try
        {
            using var key = Root(localMachine).OpenSubKey(path);
            return key is null ? none : read(key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return none;
        }
    }

    public string[] SubKeyNames(bool localMachine, string path) => Read(localMachine, path, k => k.GetSubKeyNames(), []);

    public string[] ValueNames(bool localMachine, string path) => Read(localMachine, path, k => k.GetValueNames(), []);

    public object? Value(bool localMachine, string path, string name) => Read(localMachine, path, k => k.GetValue(name), null);

    public void DeleteValue(bool localMachine, string path, string name)
    {
        using var key = Root(localMachine).OpenSubKey(path, writable: true)
            ?? throw new UnauthorizedAccessException(path);
        key.DeleteValue(name, throwOnMissingValue: false);
    }
}

internal sealed record CleanedTraceEntry(
    string Key,
    string BaseName,
    string? Source,
    string? OriginalPath,
    DateTimeOffset CleanedAt);

internal static partial class FindingCleaner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> ProtectedSystemBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "csrss", "lsass", "explorer", "cmd", "powershell", "pwsh",
        "conhost", "services", "winlogon", "wininit", "smss", "dwm", "ntoskrnl",
        "spoolsv", "taskhostw", "dllhost", "rundll32", "regedit", "msiexec",
        "werfault", "searchindexer", "audiodg", "ctfmon", "smartscreen",
        "msmpeng", "securityhealthservice", "system", "idle", "fosheptic"
    };

    internal static string DefaultCleanedTracesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FOSHEPTIC",
        "cleaned-traces.json");

    internal static bool CanSafelyClean(string? path) => CanSafelyClean(path, out _);

    internal static bool CanSafelyClean(string? path, out string reason)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = UiText.Pick("Dosya yolu yok.", "No target file path was provided.");
            return false;
        }

        var trimmed = path.Trim().Trim('"');
        if (trimmed.Any(char.IsControl))
        {
            reason = UiText.Pick("Yol geçersiz karakter içeriyor.", "Target path contains invalid control characters.");
            return false;
        }

        if (!Path.IsPathRooted(trimmed))
        {
            reason = UiText.Pick("Yalnızca tam dosya yolları temizlenebilir.", "Only full rooted file paths can be cleaned.");
            return false;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(trimmed).Replace('/', '\\').TrimEnd('\\');
        }
        catch (Exception ex)
        {
            reason = UiText.Pick($"Geçersiz dosya yolu: {ex.Message}", $"Invalid file path: {ex.Message}");
            return false;
        }

        if (normalized.Length <= 3 || normalized.EndsWith(':'))
        {
            reason = UiText.Pick("Sürücünün kendisi silinemez.", "Drive roots cannot be deleted.");
            return false;
        }

        if (FileTrust.IsWindowsSystemDirectoryPath(normalized))
        {
            reason = UiText.Pick("Windows sistem dosyaları silinemez.", "Protected Windows OS directory files cannot be deleted.");
            return false;
        }

        if (IsUnderProtectedWindowsPath(normalized))
        {
            reason = UiText.Pick("Windows sistem klasörleri silinemez.", "Protected Windows system paths cannot be deleted.");
            return false;
        }

        var appBase = Path.GetFullPath(AppContext.BaseDirectory).Replace('/', '\\').TrimEnd('\\');
        if (!string.IsNullOrEmpty(appBase) &&
            (normalized.Equals(appBase, StringComparison.OrdinalIgnoreCase) ||
             normalized.StartsWith(appBase + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            reason = UiText.Pick("Fosheptic'in kendi dosyaları silinemez.", "Fosheptic application files cannot be deleted.");
            return false;
        }

        if (!File.Exists(normalized) && !Directory.Exists(normalized))
        {
            reason = UiText.Pick("Dosya diskte yok.", "Target path does not exist on disk.");
            return false;
        }

        if (HasReparsePointInChain(normalized))
        {
            reason = UiText.Pick("Güvenlik için bağlantılar silinmez.", "Symbolic links and NTFS junctions are blocked for safety.");
            return false;
        }

        reason = UiText.Pick("Geri Dönüşüm Kutusu'na taşınabilir.", "Safe to move to Windows Recycle Bin.");
        return true;
    }

    internal static FindingCleanResult MoveFindingToRecycleBin(string? path)
    {
        var raw = path?.Trim() ?? string.Empty;
        if (!CanSafelyClean(raw, out var reason))
            return new(false, reason, TryNormalize(raw));

        var normalized = Path.GetFullPath(raw.Trim('"')).Replace('/', '\\').TrimEnd('\\');

        if (!OperatingSystem.IsWindows())
            return new(false, "Recycle Bin deletion via SHFileOperationW is supported on Windows only.", normalized);

        var fileName = Path.GetFileName(normalized);
        var outcome = SafeRecycleBin.Move(normalized);
        return outcome.Success
            ? new(true, UiText.Pick($"'{fileName}' Windows Geri Dönüşüm Kutusu'na taşındı.", $"Moved '{fileName}' to Windows Recycle Bin."), normalized)
            : new(false, UiText.Pick($"'{fileName}' Geri Dönüşüm Kutusu'na taşınamadı: {outcome.Error}", $"Could not move '{fileName}' to Recycle Bin: {outcome.Error}"), normalized, outcome.TooLargeForBin);
    }

    /// <summary>Moves each path and keeps the reason for every one that stays, with the program that holds it.</summary>
    internal static RecycleBatch RecycleAll(
        IEnumerable<string> paths,
        Func<string, FindingCleanResult>? move = null,
        Func<string, IReadOnlyList<string>>? holders = null)
    {
        move ??= MoveFindingToRecycleBin;
        holders ??= ProgramsHolding;
        var moved = new List<string>();
        var failed = new List<RecycleFailure>();
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var result = move(path);
            if (result.Success)
            {
                moved.Add(path);
                continue;
            }

            var reason = result.Message;
            var programs = holders(path);
            if (programs.Count > 0)
            {
                var names = string.Join(", ", programs);
                reason += " " + UiText.Pick($"Dosyayı şu program kullanıyor: {names}. Kapatıp yeniden deneyin.", $"The file is in use by: {names}. Close it and try again.");
            }
            failed.Add(new(path, reason, result.CanDeletePermanently));
        }
        return new(moved, failed);
    }

    private static IReadOnlyList<string> ProgramsHolding(string path) =>
        ProcessTreeAndLockAnalyzer.FindLockingProcesses(path)
            .Select(p => $"{(p.AppName.Length > 0 ? p.AppName : Path.GetFileName(p.ExecutablePath))} (PID {p.Pid})")
            .ToList();

    /// <summary>Only for a file the Recycle Bin cannot take, after the user has said yes to losing it.</summary>
    internal static FindingCleanResult DeletePermanently(string path)
    {
        if (!CanSafelyClean(path, out var reason))
            return new(false, reason, TryNormalize(path));

        var full = Path.GetFullPath(path.Trim().Trim('"'));
        var name = Path.GetFileName(full);
        try
        {
            if (!File.Exists(full))
                return new(false, UiText.Pick("Yalnızca tek dosyalar kalıcı olarak silinebilir.", "Only single files can be deleted permanently."), full);
            File.Delete(full);
            return File.Exists(full)
                ? new(false, UiText.Pick($"'{name}' silinemedi; hâlâ diskte.", $"'{name}' could not be deleted; it is still on disk."), full)
                : new(true, UiText.Pick($"'{name}' kalıcı olarak silindi.", $"'{name}' was deleted permanently."), full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(false, UiText.Pick($"'{name}' silinemedi: {ex.Message}", $"Could not delete '{name}': {ex.Message}"), full);
        }
    }

    internal static bool CanCleanTrace(string? path, string? name, string? source, FileClassification cls) =>
        CanCleanTrace(path, name, source, cls, out _);

    internal static bool CanCleanTrace(string? path, string? name, string? source, FileClassification cls, out string reason)
    {
        if (cls == FileClassification.WindowsOS)
        {
            reason = UiText.Pick("Windows'un kendi çalıştırma izleri korunur, temizlenemez.", "Windows OS execution traces are protected and cannot be cleaned.");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            var trimmedPath = path.Trim().Trim('"');
            if (trimmedPath.Any(char.IsControl))
            {
                reason = UiText.Pick("İz yolu geçersiz karakter içeriyor.", "Trace path contains invalid control characters.");
                return false;
            }

            if (FileTrust.IsWindowsSystemDirectoryPath(trimmedPath) ||
                (Path.IsPathRooted(trimmedPath) && IsUnderProtectedWindowsPath(TryNormalize(trimmedPath))))
            {
                reason = UiText.Pick("Windows klasörüne ait izler temizlenemez.", "Protected Windows directory traces cannot be cleaned.");
                return false;
            }
        }

        var baseName = ExtractTraceBaseName(path, name);
        if (string.IsNullOrWhiteSpace(baseName) || baseName.Length < 2)
        {
            reason = UiText.Pick("Temizlenecek geçerli bir dosya adı yok.", "No valid executable or artifact name found for trace cleanup.");
            return false;
        }

        if (ProtectedSystemBaseNames.Contains(baseName))
        {
            reason = UiText.Pick($"'{baseName}' bir Windows dosyası, izi korunur.", $"System binary trace '{baseName}' is protected.");
            return false;
        }

        reason = UiText.Pick("Eşleşen Prefetch, son kullanılanlar ve geçmiş kayıtları temizlenebilir.", "Safe to clean matching Prefetch, Recent shortcut, and historical trace records.");
        return true;
    }

    internal static FindingCleanResult CleanTraceOrLog(string? path, string? name, string? source) =>
        CleanTraceOrLog(path, name, source, DefaultCleanedTracesPath, null, null);

    internal static FindingCleanResult CleanTraceOrLog(string? path, string? name, string? source, FileClassification cls)
    {
        if (!CanCleanTrace(path, name, source, cls, out var reason))
            return new(false, reason, TryNormalize(path ?? name ?? string.Empty));
        return CleanTraceOrLog(path, name, source, DefaultCleanedTracesPath, null, null);
    }

    internal static FindingCleanResult CleanTraceOrLog(
        string? path,
        string? name,
        string? source,
        string? cleanedTracesPathOverride,
        string? prefetchDirOverride,
        string? recentDirOverride)
    {
        if (!CanCleanTrace(path, name, source, FileClassification.UnsignedSoftware, out var reason))
            return new(false, reason, TryNormalize(path ?? name ?? string.Empty));

        var baseName = ExtractTraceBaseName(path, name)!;
        var tracesPath = string.IsNullOrWhiteSpace(cleanedTracesPathOverride) ? DefaultCleanedTracesPath : cleanedTracesPathOverride;

        var (recycledPrefetch, recycledRecent, skipped) = CleanPrefetchAndRecentFiles(
            baseName,
            prefetchDirOverride,
            recentDirOverride);

        var traceKey = BuildTraceKey(path, name, source);
        RecordCleanedTrace(tracesPath, new CleanedTraceEntry(traceKey, baseName, source, path, DateTimeOffset.UtcNow));

        var msg = UiText.Pick(
            $"'{baseName}' izi temizlendi: {recycledPrefetch} Prefetch dosyası ve {recycledRecent} kısayol Geri Dönüşüm Kutusu'na taşındı{(skipped > 0 ? $", {skipped} öğe atlandı" : "")}.",
            $"Trace cleaned for '{baseName}': {recycledPrefetch} Prefetch file(s) and {recycledRecent} shortcut(s) moved to the Recycle Bin{(skipped > 0 ? $", {skipped} skipped" : "")}.");
        return new(true, msg, traceKey);
    }

    internal static BatchTraceCleanResult CleanFindingTracesBatch(
        IEnumerable<FindingTraceTarget> targets,
        bool resetUsnJournalIfAdmin = false) =>
        CleanFindingTracesBatch(targets, resetUsnJournalIfAdmin, DefaultCleanedTracesPath, null, null, skipRegistryAndUsn: false);

    internal static BatchTraceCleanResult CleanFindingTracesBatch(
        IEnumerable<FindingTraceTarget> targets,
        bool resetUsnJournalIfAdmin,
        string? cleanedTracesPathOverride,
        string? prefetchDirOverride,
        string? recentDirOverride,
        bool skipRegistryAndUsn = false,
        ITraceRegistry? registryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var targetList = targets.ToList();
        var cleanedItems = 0;
        var deletedPrefetch = 0;
        var deletedRecent = 0;
        var deletedRegTraces = 0;
        var dpsRestartedCount = 0;
        var usnReset = false;
        var clearedKeys = new List<string>();
        var seenClearedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var lockedReasons = new List<string>();
        var keptOnDisk = new List<string>();
        var registry = registryOverride ?? new WindowsTraceRegistry();
        var pendingUsnTargets = new List<(FindingTraceTarget Target, string BaseName, string TraceKey)>();

        void AddClearedKey(string? k)
        {
            if (string.IsNullOrWhiteSpace(k)) return;
            var trimmed = k.Trim();
            if (seenClearedKeys.Add(trimmed))
                clearedKeys.Add(trimmed);
        }

        void MarkTargetCleaned(FindingTraceTarget target, string baseName, string traceKey)
        {
            var tracesPath = string.IsNullOrWhiteSpace(cleanedTracesPathOverride) ? DefaultCleanedTracesPath : cleanedTracesPathOverride;
            RecordCleanedTrace(tracesPath, new CleanedTraceEntry(traceKey, baseName, target.Source, target.Path, DateTimeOffset.UtcNow));

            cleanedItems++;

            // The record of a file that is still there stays in the list: only its traces are gone.
            var path = target.Path?.Trim().Trim('"');
            if (!string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && (File.Exists(path) || Directory.Exists(path)))
            {
                keptOnDisk.Add(path);
                return;
            }

            AddClearedKey(BuildClearedLogKey(target.Source, target.Name, target.Path));
            AddClearedKey(traceKey);
            // A name alone would also drop the records of other files that are called the same.
            AddClearedKey(string.IsNullOrEmpty(path) ? target.Name : path);
        }

        foreach (var target in targetList)
        {
            var isDpsTarget = IsDpsTelemetryTarget(target);
            if (!isDpsTarget && !CanCleanTrace(target.Path, target.Name, target.Source, FileClassification.UnsignedSoftware, out var reason))
            {
                errors.Add(reason);
                lockedReasons.Add(reason);
                continue;
            }

            if (isDpsTarget)
            {
                if (!skipRegistryAndUsn && TryRestartDpsService(out var dpsMsg))
                {
                    dpsRestartedCount++;
                    var key = BuildTraceKey(target.Path, target.Name ?? "DPS", target.Source ?? "dps");
                    MarkTargetCleaned(target, "DPS", key);
                }
                else
                {
                    var lockMsg = UiText.Pick("DPS hizmetini yeniden başlatmak yönetici izni ister.", "Administrator privileges required to restart DPS service and flush in-memory telemetry.");
                    errors.Add(lockMsg);
                    lockedReasons.Add(lockMsg);
                }
                continue;
            }

            var isUsnTarget = target.Source is not null && target.Source.Contains("usn", StringComparison.OrdinalIgnoreCase);
            var baseName = ExtractTraceBaseName(target.Path, target.Name)!;

            var removedFiles = new List<string>();
            var (pfCount, lnkCount, skippedFiles) = CleanPrefetchAndRecentFiles(
                baseName,
                prefetchDirOverride,
                recentDirOverride,
                removedFiles);
            foreach (var removed in removedFiles) AddClearedKey(removed);

            deletedPrefetch += pfCount;
            deletedRecent += lnkCount;
            if (skippedFiles > 0)
            {
                var skipMsg = UiText.Pick($"'{baseName}' için {skippedFiles} kilitli ya da korunan iz dosyası atlandı.", $"Skipped {skippedFiles} locked or protected trace file(s) for '{baseName}'.");
                errors.Add(skipMsg);
                lockedReasons.Add(skipMsg);
            }

            var (regCount, refused) = skipRegistryAndUsn
                ? (0, [])
                : CleanRegistryExecutionTraces(baseName, target.Path, target.Name, registry);
            deletedRegTraces += regCount;
            foreach (var (store, count) in refused)
            {
                var message = UiText.Pick(
                    $"'{baseName}': Windows {store} kaydını tutuyor; silinemedi ({count} kayıt).",
                    $"'{baseName}': Windows keeps this {store} record; it could not be removed ({count}).");
                errors.Add(message);
                lockedReasons.Add(message);
            }

            var traceKey = BuildTraceKey(target.Path, target.Name, target.Source);
            var targetOsCount = pfCount + lnkCount + regCount;
            if (targetOsCount > 0)
            {
                MarkTargetCleaned(target, baseName, traceKey);
            }
            else if (isUsnTarget && !skipRegistryAndUsn && resetUsnJournalIfAdmin)
            {
                pendingUsnTargets.Add((target, baseName, traceKey));
            }
            else if (refused.Count == 0 && skippedFiles == 0)
            {
                var noMatchMsg = UiText.Pick($"'{baseName}' için temizlenebilir iz yok (kilitli olabilir ya da yönetici izni gerekir).", $"No removable OS trace artifacts found for '{baseName}' (may be locked or require elevation).");
                errors.Add(noMatchMsg);
                lockedReasons.Add(noMatchMsg);
            }
        }

        if (!skipRegistryAndUsn && resetUsnJournalIfAdmin && (pendingUsnTargets.Count > 0 || targetList.Any(t => t.Source?.Contains("usn", StringComparison.OrdinalIgnoreCase) == true)))
        {
            if (TryResetNtfsUsnJournal("C:", out var usnMsg))
            {
                usnReset = true;
                foreach (var (uTarget, uBase, uKey) in pendingUsnTargets)
                    MarkTargetCleaned(uTarget, uBase, uKey);
            }
            else if (!string.IsNullOrWhiteSpace(usnMsg))
            {
                errors.Add(usnMsg);
                lockedReasons.Add(usnMsg);
            }
        }
        else if (pendingUsnTargets.Count > 0)
        {
            lockedReasons.Add(UiText.Pick("USN günlüğünü sıfırlama seçilmedi.", "USN journal reset was not enabled."));
        }

        var totalArtifacts = deletedPrefetch + deletedRecent + deletedRegTraces + dpsRestartedCount + (usnReset ? 1 : 0);
        var actuallyCleaned = totalArtifacts > 0;
        var remainingReason = lockedReasons.Count > 0 ? string.Join(" ", lockedReasons.Distinct(StringComparer.Ordinal)) : null;
        var summary = actuallyCleaned
            ? UiText.Pick(
                $"Silinen izler: {deletedPrefetch} Prefetch, {deletedRecent} son kullanılan kısayolu, {deletedRegTraces} kayıt defteri girdisi",
                $"Traces removed: {deletedPrefetch} Prefetch, {deletedRecent} recent shortcuts, {deletedRegTraces} registry entries") +
              (dpsRestartedCount > 0 ? UiText.Pick(", DPS hizmeti yeniden başlatıldı", ", DPS service restarted") : "") +
              (usnReset ? UiText.Pick(", USN günlüğü sıfırlandı", ", USN journal reset") : "") + "."
            : remainingReason ?? UiText.Pick("Hiçbir iz silinmedi.", "No OS traces were removed.");

        return new BatchTraceCleanResult(
            cleanedItems,
            deletedPrefetch,
            deletedRecent,
            deletedRegTraces,
            usnReset,
            clearedKeys,
            errors,
            actuallyCleaned,
            totalArtifacts,
            remainingReason,
            summary,
            keptOnDisk);
    }

    internal static bool TryResetNtfsUsnJournal(string driveLetter, out string message)
    {
        if (!OperatingSystem.IsWindows())
        {
            message = "NTFS USN journal reset is supported on Windows only.";
            return false;
        }

        var trimmed = (driveLetter ?? string.Empty).Trim().TrimEnd('\\', '/');
        if (trimmed.Length == 1 && char.IsAsciiLetter(trimmed[0]))
            trimmed += ":";

        if (trimmed.Length != 2 || !char.IsAsciiLetter(trimmed[0]) || trimmed[1] != ':')
        {
            message = UiText.Pick("Sürücü harfi geçersiz.", "Invalid drive letter for USN journal reset.");
            return false;
        }

        var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var fsutilPath = Path.Combine(systemDir, "fsutil.exe");
        if (!File.Exists(fsutilPath))
        {
            message = "fsutil.exe not found in System32.";
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(fsutilPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ToolOutput.Oem,
                StandardErrorEncoding = ToolOutput.Oem,
                WorkingDirectory = systemDir
            };
            psi.ArgumentList.Add("usn");
            psi.ArgumentList.Add("deletejournal");
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add(char.ToUpperInvariant(trimmed[0]) + ":");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                message = UiText.Pick("fsutil.exe başlatılamadı.", "Failed to launch fsutil.exe.");
                return false;
            }

            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(8000))
            {
                try { proc.Kill(); } catch { }
                message = "fsutil.exe timed out.";
                return false;
            }

            if (proc.ExitCode == 0)
            {
                message = $"NTFS USN journal deleted on {char.ToUpperInvariant(trimmed[0])}:.";
                return true;
            }

            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            message = string.IsNullOrWhiteSpace(detail)
                ? $"fsutil.exe exited with code {proc.ExitCode} (Administrator privileges required)."
                : detail.Trim();
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            message = ex.Message;
            return false;
        }
    }

    internal static string BuildClearedLogKey(string? source, string? name, string? fullPath, string? value = null) =>
        $"{source?.Trim().ToLowerInvariant() ?? ""}|{name?.Trim().ToLowerInvariant() ?? ""}|{fullPath?.Trim().Replace('/', '\\').ToLowerInvariant() ?? ""}|{value?.Trim().ToLowerInvariant() ?? ""}";

    private static (int PrefetchCount, int RecentCount, int SkippedCount) CleanPrefetchAndRecentFiles(
        string baseName,
        string? prefetchDirOverride,
        string? recentDirOverride,
        List<string>? removed = null)
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir)) winDir = @"C:\Windows";
        var prefetchDir = string.IsNullOrWhiteSpace(prefetchDirOverride)
            ? Path.Combine(winDir, "Prefetch")
            : prefetchDirOverride;

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var recentDir = string.IsNullOrWhiteSpace(recentDirOverride)
            ? (string.IsNullOrWhiteSpace(appData) ? string.Empty : Path.Combine(appData, "Microsoft", "Windows", "Recent"))
            : recentDirOverride;

        var recycledPrefetch = 0;
        var recycledRecent = 0;
        var skipped = 0;

        if (!string.IsNullOrWhiteSpace(prefetchDir) && Directory.Exists(prefetchDir) && !HasReparsePointInChain(prefetchDir))
        {
            var pfRegex = new Regex(
                $"^{Regex.Escape(baseName)}(?:\\.[A-Za-z0-9]{{1,8}})?-[0-9A-Fa-f]{{8}}\\.pf$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            try
            {
                foreach (var file in Directory.EnumerateFiles(prefetchDir, "*.pf"))
                {
                    if (!pfRegex.IsMatch(Path.GetFileName(file)))
                        continue;

                    if (HasReparsePointInChain(file))
                    {
                        skipped++;
                        continue;
                    }

                    if (OperatingSystem.IsWindows())
                    {
                        if (SafeRecycleBin.Move(file).Success) { recycledPrefetch++; removed?.Add(file); }
                        else skipped++;
                    }
                }
            }
            catch
            {
                skipped++;
            }
        }

        if (!string.IsNullOrWhiteSpace(recentDir) && Directory.Exists(recentDir) && !HasReparsePointInChain(recentDir))
        {
            var lnkRegex = new Regex(
                $"^{Regex.Escape(baseName)}(?:\\.[A-Za-z0-9]{{1,8}})?\\.lnk$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            try
            {
                foreach (var file in Directory.EnumerateFiles(recentDir, "*.lnk"))
                {
                    if (!lnkRegex.IsMatch(Path.GetFileName(file)))
                        continue;

                    if (HasReparsePointInChain(file))
                    {
                        skipped++;
                        continue;
                    }

                    if (OperatingSystem.IsWindows())
                    {
                        if (SafeRecycleBin.Move(file).Success) { recycledRecent++; removed?.Add(file); }
                        else skipped++;
                    }
                }
            }
            catch
            {
                skipped++;
            }
        }

        return (recycledPrefetch, recycledRecent, skipped);
    }

    /// <summary>
    /// Removes what Windows noted about this one file. With a full path only entries for that path match; without one,
    /// only the whole file name. Entries Windows will not let go of are counted by place.
    /// </summary>
    internal static (int Removed, IReadOnlyList<(string Store, int Count)> Refused) CleanRegistryExecutionTraces(
        string baseName, string? targetPath, string? targetName, ITraceRegistry registry)
    {
        var path = targetPath?.Trim().Trim('"').Replace('/', '\\') ?? string.Empty;
        var full = path.Length > 3 && path[1] == ':' ? path : null;
        var fileName = full is not null ? Path.GetFileName(full) : Path.GetFileName(path.Length > 0 ? path : targetName ?? baseName);
        // A title or a bare name stands for the program of that name.
        if (!Path.HasExtension(fileName) || !fileName.StartsWith(baseName, StringComparison.OrdinalIgnoreCase))
            fileName = baseName + ".exe";

        var removed = 0;
        var refused = new Dictionary<string, int>();

        void Delete(string store, bool localMachine, string key, string valueName)
        {
            try
            {
                registry.DeleteValue(localMachine, key, valueName);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                refused[store] = refused.GetValueOrDefault(store) + 1;
            }
        }

        void Sweep(string store, bool localMachine, string key, Func<string, bool> matches)
        {
            foreach (var valueName in registry.ValueNames(localMachine, key))
            {
                if (matches(valueName)) Delete(store, localMachine, key, valueName);
            }
        }

        bool Entry(string valueName) => MatchesTraceEntry(valueName, full, fileName);

        // Background activity (BAM/DAM), one key per user.
        foreach (var root in new[]
                 {
                     @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings",
                     @"SYSTEM\CurrentControlSet\Services\dam\State\UserSettings"
                 })
        {
            foreach (var sid in registry.SubKeyNames(true, root))
                Sweep("BAM/DAM", true, $@"{root}\{sid}", Entry);
        }

        Sweep("MuiCache", false, @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", Entry);
        Sweep("Compatibility Store", false, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", Entry);
        Sweep("AppSwitched", false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppSwitched", Entry);

        const string userAssist = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
        foreach (var guid in registry.SubKeyNames(false, userAssist))
            Sweep("UserAssist", false, $@"{userAssist}\{guid}\Count", value => Entry(DecodeRot13(value)));

        const string runMru = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU";
        Sweep("RunMRU", false, runMru, value =>
            !value.Equals("MRUList", StringComparison.OrdinalIgnoreCase) &&
            MatchesRunCommand(registry.Value(false, runMru, value)?.ToString(), full, fileName));

        const string recentDocs = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs";
        foreach (var key in registry.SubKeyNames(false, recentDocs).Select(sub => $@"{recentDocs}\{sub}").Prepend(recentDocs))
        {
            Sweep("RecentDocs", false, key, value =>
            {
                if (value.Equals("MRUListEx", StringComparison.OrdinalIgnoreCase)) return false;
                if (registry.Value(false, key, value) is not byte[] bytes || bytes.Length < 4) return false;
                var text = System.Text.Encoding.Unicode.GetString(bytes);
                var end = text.IndexOf('\0');
                if (end > 0) text = text[..end];
                return text.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                       text.Equals(fileName + ".lnk", StringComparison.OrdinalIgnoreCase);
            });
        }

        return (removed, refused.Select(r => (r.Key, r.Value)).ToList());
    }

    /// <summary>A value name that stands for a program: a path, a device path or a known-folder path.</summary>
    internal static bool MatchesTraceEntry(string valueName, string? fullPath, string fileName)
    {
        if (string.IsNullOrWhiteSpace(valueName)) return false;
        var value = TraceSuffixRegex().Replace(valueName.Replace('/', '\\'), string.Empty);

        if (fullPath is null)
        {
            return value.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                   value.EndsWith("\\" + fileName, StringComparison.OrdinalIgnoreCase);
        }

        if (value.Equals(fullPath, StringComparison.OrdinalIgnoreCase)) return true;

        if (value.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
        {
            var slash = value.IndexOf('\\', @"\Device\".Length);
            return slash > 0 && value[slash..].Equals(fullPath[2..], StringComparison.OrdinalIgnoreCase);
        }

        // {KnownFolderId}\rest, as UserAssist and AppSwitched write it.
        var brace = value.IndexOf("}\\", StringComparison.Ordinal);
        return value.StartsWith('{') && brace > 0 &&
               fullPath.EndsWith(value[(brace + 1)..], StringComparison.OrdinalIgnoreCase) &&
               value[(brace + 2)..].Contains('\\');
    }

    /// <summary>A line of the Run box: the program it starts has to be this file.</summary>
    internal static bool MatchesRunCommand(string? data, string? fullPath, string fileName)
    {
        if (string.IsNullOrWhiteSpace(data)) return false;
        var command = data.EndsWith("\\1", StringComparison.Ordinal) ? data[..^2] : data;
        command = command.Trim();
        if (command.Length == 0) return false;

        if (fullPath is not null &&
            (command.Equals(fullPath, StringComparison.OrdinalIgnoreCase) ||
             command.StartsWith(fullPath + " ", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var end = command[0] == '"' ? command.IndexOf('"', 1) : command.IndexOf(' ');
        var program = command[0] == '"'
            ? command[1..(end > 0 ? end : command.Length)]
            : command[..(end > 0 ? end : command.Length)];

        if (program.Contains('\\'))
        {
            return fullPath is null
                ? Path.GetFileName(program).Equals(fileName, StringComparison.OrdinalIgnoreCase)
                : program.Equals(fullPath, StringComparison.OrdinalIgnoreCase);
        }

        return program.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && program.Equals(fileName[..^4], StringComparison.OrdinalIgnoreCase);
    }

    internal static string DecodeRot13(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        Span<char> chars = stackalloc char[input.Length <= 512 ? input.Length : 0];
        var buf = chars.Length > 0 ? chars : new char[input.Length];
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            buf[i] = c switch
            {
                >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
                >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
                _ => c
            };
        }
        return new string(buf);
    }

    internal static bool IsDpsTelemetryTarget(FindingTraceTarget target)
    {
        var src = target.Source ?? string.Empty;
        var name = target.Name ?? string.Empty;
        return src.Contains("dps", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("dps service", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("DPS", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryRestartDpsService(out string message)
    {
        if (!OperatingSystem.IsWindows())
        {
            message = "DPS service restart is supported on Windows only.";
            return false;
        }

        var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var scPath = Path.Combine(systemDir, "sc.exe");
        if (!File.Exists(scPath))
        {
            message = "sc.exe not found in System32.";
            return false;
        }

        try
        {
            static (int Code, string Out, string Err) RunSc(string exe, string workDir, params string[] args)
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = ToolOutput.Oem,
                    StandardErrorEncoding = ToolOutput.Oem,
                    WorkingDirectory = workDir
                };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var proc = Process.Start(psi);
                if (proc is null) return (-1, string.Empty, UiText.Pick("sc.exe başlatılamadı.", "Failed to launch sc.exe."));
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(8000))
                {
                    try { proc.Kill(); } catch { }
                    return (-1, stdout, "sc.exe timed out.");
                }
                return (proc.ExitCode, stdout, stderr);
            }

            var (stopCode, _, stopErr) = RunSc(scPath, systemDir, "stop", "DPS");
            if (stopCode != 0 && stopCode != 1062 /* already stopped */)
            {
                message = string.IsNullOrWhiteSpace(stopErr)
                    ? $"Failed to stop DPS service (exit {stopCode}; Administrator privileges required)."
                    : stopErr.Trim();
                return false;
            }

            Thread.Sleep(300);
            var (startCode, _, startErr) = RunSc(scPath, systemDir, "start", "DPS");
            if (startCode == 0 || startCode == 1056 /* already running */)
            {
                message = UiText.Pick("DPS hizmeti yeniden başlatıldı.", "DPS service restarted and in-memory telemetry flushed.");
                return true;
            }

            message = string.IsNullOrWhiteSpace(startErr)
                ? $"Failed to start DPS service (exit {startCode})."
                : startErr.Trim();
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            message = ex.Message;
            return false;
        }
    }

    internal static bool IsTraceCleaned(string? path, string? name, string? source, string? cleanedTracesPathOverride = null)
    {
        var key = BuildTraceKey(path, name, source);
        if (string.IsNullOrEmpty(key)) return false;
        var entries = LoadCleanedTraces(cleanedTracesPathOverride);
        return entries.Any(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    internal static List<CleanedTraceEntry> LoadCleanedTraces(string? cleanedTracesPathOverride = null)
    {
        var path = string.IsNullOrWhiteSpace(cleanedTracesPathOverride) ? DefaultCleanedTracesPath : cleanedTracesPathOverride;
        if (!File.Exists(path)) return [];
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<List<CleanedTraceEntry>>(stream, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    internal static string? ExtractTraceBaseName(string? path, string? name)
    {
        // A finding's name can be the title of a rule ("Cheat Engine"); the file is what the path says it is.
        var file = path?.Trim().Trim('"') ?? string.Empty;
        var fileOfPath = file.Length == 0 ? string.Empty : Path.GetFileName(file.Replace('/', '\\'));
        var usePath = fileOfPath.Length > 0 && (Path.IsPathRooted(file) || Path.HasExtension(fileOfPath));
        var candidate = usePath || string.IsNullOrWhiteSpace(name) ? fileOfPath : name.Trim();

        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        // Strip Prefetch hash suffix if caller passed e.g. TOOL.EXE-1A2B3C4D.pf
        var pfMatch = PrefetchNameRegex().Match(candidate);
        if (pfMatch.Success)
            candidate = pfMatch.Groups[1].Value;

        if (candidate.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            candidate = candidate[..^4];

        var stem = Path.GetFileNameWithoutExtension(candidate);
        if (string.IsNullOrWhiteSpace(stem))
            stem = candidate;

        stem = stem.Trim();
        if (stem.Length < 2 || stem.Any(c => char.IsControl(c) || c is '*' or '?' or '\\' or '/' or ':'))
            return null;

        return stem;
    }

    internal static string BuildTraceKey(string? path, string? name, string? source)
    {
        var baseName = ExtractTraceBaseName(path, name) ?? name?.Trim() ?? string.Empty;
        var normPath = string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().Replace('/', '\\').ToLowerInvariant();
        var normSrc = source?.Trim().ToLowerInvariant() ?? string.Empty;
        return $"{normSrc}|{baseName.ToLowerInvariant()}|{normPath}";
    }

    private static void RecordCleanedTrace(string filePath, CleanedTraceEntry entry)
    {
        var list = LoadCleanedTraces(filePath);
        list.RemoveAll(e => string.Equals(e.Key, entry.Key, StringComparison.OrdinalIgnoreCase));
        list.Add(entry);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(list, JsonOptions);
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
        }
    }

    [GeneratedRegex(@"\.(FriendlyAppName|ApplicationCompany)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TraceSuffixRegex();

    [GeneratedRegex(@"^(.+?)-[0-9A-Fa-f]{8}\.pf$", RegexOptions.CultureInvariant)]
    private static partial Regex PrefetchNameRegex();

    internal static bool IsUnderProtectedWindowsPath(string normalizedPath)
    {
        var norm = normalizedPath.Replace('/', '\\').TrimEnd('\\');

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir)) winDir = @"C:\Windows";
        winDir = Path.GetFullPath(winDir).Replace('/', '\\').TrimEnd('\\');

        if (norm.Equals(winDir, StringComparison.OrdinalIgnoreCase) ||
            norm.StartsWith(winDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (norm.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase) &&
            (norm.Length == 10 || norm[10] == '\\'))
        {
            return true;
        }

        string[] programRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            @"C:\Program Files",
            @"C:\Program Files (x86)"
        ];

        foreach (var root in programRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var cleanRoot = root.Replace('/', '\\').TrimEnd('\\');
            if (norm.Equals(cleanRoot, StringComparison.OrdinalIgnoreCase))
                return true;

            if (norm.StartsWith(cleanRoot + "\\Windows", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool HasReparsePointInChain(string normalizedPath)
    {
        try
        {
            if ((File.GetAttributes(normalizedPath) & FileAttributes.ReparsePoint) != 0)
                return true;

            var current = Path.GetDirectoryName(normalizedPath);
            while (!string.IsNullOrEmpty(current) && current.Length > 3)
            {
                if (Directory.Exists(current) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
                current = Path.GetDirectoryName(current);
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static string TryNormalize(string raw)
    {
        try
        {
            return string.IsNullOrWhiteSpace(raw) ? string.Empty : Path.GetFullPath(raw.Trim('"'));
        }
        catch
        {
            return raw;
        }
    }
}

internal sealed record RecycleBinVolumeState(
    DriveType DriveType,
    bool DisabledByPolicy,
    bool NukeOnDelete,
    long? MaxCapacityBytes);

internal sealed record RecycleOutcome(bool Success, string? Error, bool TooLargeForBin = false);

/// <summary>
/// The only SHFileOperation delete path. It refuses whenever Windows would delete permanently instead of recycling,
/// and reports success only after the matching Recycle Bin record ($I file) has been found.
/// </summary>
internal static class SafeRecycleBin
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;

    // FOF_WANTNUKEWARNING partially overrides FOF_NOCONFIRMATION: the shell asks before destroying a file.
    // The user could still accept that dialog, so the flag alone is only a backstop for the checks below.
    internal const ushort DeleteFlags =
        FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning;

    private const int MaxShellPathLength = 259;

    internal static RecycleOutcome Move(
        string fullPath,
        Func<string, RecycleBinVolumeState?>? probeOverride = null,
        Func<string, ushort, (int Code, bool Aborted)>? shellOverride = null,
        Func<string, DateTime, bool>? verifyOverride = null)
    {
        if (fullPath.Length > MaxShellPathLength)
        {
            return new(false, UiText.Pick(
                "Yol, Geri Dönüşüm Kutusu için fazla uzun; dosyaya dokunulmadı.",
                "The path is too long for the Recycle Bin; nothing was deleted."), TooLargeForBin: true);
        }

        var state = (probeOverride ?? ReadVolumeState)(fullPath);
        var itemBytes = state?.MaxCapacityBytes is long capacity ? MeasureUpTo(fullPath, capacity) : 0L;
        var refusal = RefusalReason(state, itemBytes);
        if (refusal is not null)
        {
            // Only "it does not fit" may be answered with a permanent delete; an unmeasured item may not.
            var tooLarge = state is { DriveType: DriveType.Fixed, DisabledByPolicy: false, NukeOnDelete: false } &&
                           itemBytes != long.MaxValue && itemBytes > state.MaxCapacityBytes;
            return new(false, refusal, tooLarge);
        }

        var longPath = ToLongPath(fullPath);
        var startedUtc = DateTime.UtcNow;
        var (code, aborted) = (shellOverride ?? InvokeShell)(fullPath, DeleteFlags);
        if (code != 0 || aborted)
        {
            return new(false, UiText.Pick(
                $"Windows işlemi tamamlamadı (kod 0x{code:X}, iptal={aborted}).",
                $"Windows did not complete the operation (code 0x{code:X}, aborted={aborted})."));
        }

        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            return new(false, UiText.Pick("Öğe hâlâ diskte duruyor.", "The item is still on disk."));
        }

        return (verifyOverride ?? HasRecycleRecord)(longPath, startedUtc)
            ? new(true, null)
            : new(false, UiText.Pick(
                "Öğe Geri Dönüşüm Kutusu'nda doğrulanamadı; kalıcı olarak silinmiş olabilir.",
                "The item could not be verified in the Recycle Bin; it may have been permanently deleted."));
    }

    internal static string? RefusalReason(RecycleBinVolumeState? state, long itemBytes)
    {
        if (state is null)
        {
            return UiText.Pick(
                "Sürücünün Geri Dönüşüm Kutusu durumu okunamadı; dosyaya dokunulmadı.",
                "The drive's Recycle Bin state could not be read; nothing was deleted.");
        }

        if (state.DriveType != DriveType.Fixed)
        {
            return UiText.Pick(
                "Bu sürücüde (çıkarılabilir, ağ veya bilinmeyen) Geri Dönüşüm Kutusu yok; dosyaya dokunulmadı.",
                "This drive (removable, network or unknown) has no Recycle Bin; nothing was deleted.");
        }

        if (state.DisabledByPolicy || state.NukeOnDelete)
        {
            return UiText.Pick(
                "Geri Dönüşüm Kutusu kapalı; öğe kalıcı olarak silineceği için dokunulmadı.",
                "The Recycle Bin is turned off; the item was left alone because it would be deleted permanently.");
        }

        if (state.MaxCapacityBytes is long capacity && itemBytes > capacity)
        {
            return UiText.Pick(
                "Öğe Geri Dönüşüm Kutusu'na sığmayacak kadar büyük; dosyaya dokunulmadı.",
                "The item is larger than the Recycle Bin allows; nothing was deleted.");
        }

        return null;
    }

    /// <summary>Reads the original path stored in a Recycle Bin $I record (version 1 and 2 layouts).</summary>
    internal static string? ParseRecycleRecordPath(ReadOnlySpan<byte> data)
    {
        if (data.Length < 28)
            return null;

        var version = BitConverter.ToInt64(data);
        var offset = version == 2 ? 28 : 24;
        if (version != 1 && version != 2)
            return null;

        var text = System.Text.Encoding.Unicode.GetString(data[offset..]);
        var end = text.IndexOf('\0');
        return end >= 0 ? text[..end] : text;
    }

    private static RecycleBinVolumeState? ReadVolumeState(string fullPath)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                return new(DriveType.Network, false, false, null);

            var driveType = new DriveInfo(root).DriveType;
            if (driveType != DriveType.Fixed)
                return new(driveType, false, false, null);

            var volumeName = new char[64];
            if (!GetVolumeNameForVolumeMountPointW(root, volumeName, (uint)volumeName.Length))
                return null;

            var name = new string(volumeName).TrimEnd('\0');
            var brace = name.IndexOf('{');
            if (brace < 0)
                return null;
            var volumeId = name[brace..].TrimEnd('\\');

            const string policyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
            var disabled = false;
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var policy = hive.OpenSubKey(policyKey);
                if (policy?.GetValue("NoRecycleFiles") is int value && value != 0)
                    disabled = true;
            }

            using var volume = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volumeId}");
            var nuke = volume?.GetValue("NukeOnDelete") is int nukeValue && nukeValue != 0;
            long? capacity = volume?.GetValue("MaxCapacity") is int megabytes && megabytes > 0
                ? megabytes * 1024L * 1024L
                : null;

            return new(driveType, disabled, nuke, capacity);
        }
        catch
        {
            return null;
        }
    }

    private static long MeasureUpTo(string path, long limit)
    {
        try
        {
            if (File.Exists(path))
                return new FileInfo(path).Length;

            long total = 0;
            var options = new System.IO.EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
            {
                total += file.Length;
                if (total > limit)
                    break;
            }
            return total;
        }
        catch
        {
            // Unmeasurable: treat as too large so the item is refused instead of risked.
            return long.MaxValue;
        }
    }

    private static string ToLongPath(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;

        var buffer = new char[1024];
        var length = GetLongPathNameW(path, buffer, (uint)buffer.Length);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : path;
    }

    private static bool HasRecycleRecord(string originalPath, DateTime startedUtc)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value;
            var root = Path.GetPathRoot(originalPath);
            if (sid is null || root is null)
                return false;

            var bin = new DirectoryInfo(Path.Combine(root, "$Recycle.Bin", sid));
            foreach (var record in bin.EnumerateFiles("$I*"))
            {
                if (record.LastWriteTimeUtc < startedUtc.AddSeconds(-5))
                    continue;

                var recorded = ParseRecycleRecordPath(File.ReadAllBytes(record.FullName));
                if (string.Equals(recorded, originalPath, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static (int Code, bool Aborted) InvokeShell(string fullPath, ushort flags)
    {
        var fromPtr = Marshal.StringToHGlobalUni(fullPath + "\0");
        try
        {
            var op = new ShFileOpStructW
            {
                hwnd = IntPtr.Zero,
                wFunc = FoDelete,
                pFrom = fromPtr,
                pTo = IntPtr.Zero,
                fFlags = flags,
                fAnyOperationsAborted = false,
                hNameMappings = IntPtr.Zero,
                lpszProgressTitle = IntPtr.Zero
            };
            var code = SHFileOperationW(ref op);
            return (code, op.fAnyOperationsAborted);
        }
        finally
        {
            Marshal.FreeHGlobal(fromPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStructW
    {
        internal IntPtr hwnd;
        internal uint wFunc;
        internal IntPtr pFrom;
        internal IntPtr pTo;
        internal ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        internal bool fAnyOperationsAborted;
        internal IntPtr hNameMappings;
        internal IntPtr lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHFileOperationW(ref ShFileOpStructW lpFileOp);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint bufferLength);
}
