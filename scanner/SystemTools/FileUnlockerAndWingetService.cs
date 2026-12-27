using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record LockingProcessEntry(
    int Pid,
    string ProcessName,
    string AppType,
    bool IsProtectedSystemProcess);

/// <param name="Problem">Why the search could not be done; null when it was, even with nothing found.</param>
/// <param name="Note">What the search did not cover.</param>
internal sealed record LockSearchResult(IReadOnlyList<LockingProcessEntry> Processes, string? Problem = null, string? Note = null);

internal sealed record ProcessTerminateResult(
    bool Success,
    int Pid,
    string Message);

internal sealed record WingetUpgradeEntry(
    string Name,
    string Id,
    string CurrentVersion,
    string AvailableVersion,
    string Source);

/// <param name="Problem">Why the list could not be read; null when the list is complete, even if it is empty.</param>
internal sealed record WingetCheckResult(IReadOnlyList<WingetUpgradeEntry> Apps, string? Problem, int UnreadTables = 0);

internal sealed record WingetUpgradeResult(
    bool Success,
    string AppId,
    int ExitCode,
    string Message);

internal sealed class FileUnlockerAndWingetService
{
    private const int RmRebootReasonNone = 0;
    private const int ErrorMoreData = 234;
    private const int CchRmMaxAppName = 255;
    private const int CchRmMaxSvcName = 63;
    internal const int MaxFolderFiles = 2000;

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Idle",
        "csrss",
        "lsass",
        "wininit",
        "services",
        "smss",
        "svchost",
        "explorer",
        "winlogon"
    };

    internal static bool IsProtectedSystemProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return true;

        var trimmed = processName.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];

        return ProtectedProcessNames.Contains(trimmed);
    }

    internal IReadOnlyList<LockingProcessEntry> FindLockingProcesses(string path) => FindLocks(path).Processes;

    /// <summary>For a folder, the programs holding any of the files inside it.</summary>
    internal LockSearchResult FindLocks(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !OperatingSystem.IsWindows())
            return new([]);

        var fullPath = Path.GetFullPath(path.Trim());
        var (files, note) = FilesToCheck(fullPath);
        if (files.Length == 0)
        {
            return new([], Directory.Exists(fullPath)
                ? UiText.Pick("Klasörde okunabilen dosya yok. Klasörün kendisini açık tutan program bulunamaz.", "The folder has no readable files. A program holding the folder itself cannot be found.")
                : UiText.Pick("Bu yolda bir dosya yok.", "There is no file at this path."));
        }

        var sessionKey = Guid.NewGuid().ToString("N");
        var res = RmStartSession(out var handle, 0, sessionKey);
        if (res != 0)
            return new([], SearchFailed(res));

        try
        {
            res = RmRegisterResources(handle, (uint)files.Length, files, 0, null, 0, null);
            if (res != 0)
                return new([], SearchFailed(res));

            uint pnProcInfoNeeded = 0;
            uint pnProcInfo = 0;
            uint lpdwRebootReasons = RmRebootReasonNone;

            res = RmGetList(handle, out pnProcInfoNeeded, ref pnProcInfo, null, out lpdwRebootReasons);
            if (res == 0 || (res == ErrorMoreData && pnProcInfoNeeded == 0))
                return new([], null, note);
            if (res != ErrorMoreData)
                return new([], SearchFailed(res));

            var processInfo = new RM_PROCESS_INFO[pnProcInfoNeeded];
            pnProcInfo = pnProcInfoNeeded;

            res = RmGetList(handle, out pnProcInfoNeeded, ref pnProcInfo, processInfo, out lpdwRebootReasons);
            if (res != 0)
                return new([], SearchFailed(res));

            var results = new List<LockingProcessEntry>((int)pnProcInfo);
            var seenPids = new HashSet<int>();

            for (var i = 0; i < pnProcInfo; i++)
            {
                var info = processInfo[i];
                var pid = info.Process.dwProcessId;
                if (pid <= 0 || !seenPids.Add(pid))
                    continue;

                var name = info.strAppName?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        name = p.ProcessName;
                    }
                    catch
                    {
                        name = $"PID {pid}";
                    }
                }

                // Also check actual ProcessName when available so protected system processes are never misclassified.
                var actualProcName = name;
                try
                {
                    using var p = Process.GetProcessById(pid);
                    actualProcName = p.ProcessName;
                }
                catch
                {
                    // Process may have exited or access denied.
                }

                var isProtected = IsProtectedSystemProcessName(actualProcName) || IsProtectedSystemProcessName(name);
                var appType = info.ApplicationType.ToString();
                results.Add(new LockingProcessEntry(pid, name, appType, isProtected));
            }

            return new(results, null, note);
        }
        finally
        {
            _ = RmEndSession(handle);
        }
    }

    private static string SearchFailed(int code) => UiText.Pick(
        $"Windows kilitleri okuyamadı (hata {code}).", $"Windows could not read the locks (error {code}).");

    internal static (string[] Files, string? Note) FilesToCheck(string path)
    {
        if (File.Exists(path)) return ([path], null);
        if (!Directory.Exists(path)) return ([], null);

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var files = Directory.EnumerateFiles(path, "*", options).Take(MaxFolderFiles + 1).ToArray();
        var note = files.Length > MaxFolderFiles
            ? UiText.Pick($"Yalnızca ilk {MaxFolderFiles} dosya kontrol edildi.", $"Only the first {MaxFolderFiles} files were checked.")
            : UiText.Pick("Klasörün kendisini açık tutan program (örneğin içinde açık bir komut penceresi) bulunamaz.", "A program holding the folder itself (for example a command window open in it) cannot be found.");
        return (files.Length > MaxFolderFiles ? files[..MaxFolderFiles] : files, note);
    }

    internal ProcessTerminateResult TerminateLockingProcess(int pid)
    {
        if (!OperatingSystem.IsWindows())
            return new ProcessTerminateResult(false, pid, "Supported on Windows only.");

        if (pid <= 4)
            return new ProcessTerminateResult(false, pid, UiText.Pick($"Korumalı: PID {pid} kapatılamaz.", $"ProtectedSystem guard: Process PID {pid} cannot be terminated."));

        try
        {
            using var proc = Process.GetProcessById(pid);
            var procName = proc.ProcessName;
            if (IsProtectedSystemProcessName(procName))
            {
                return new ProcessTerminateResult(
                    false,
                    pid,
                    UiText.Pick($"Korumalı: Windows işlemi '{procName}' (PID {pid}) kapatılamaz.", $"ProtectedSystem guard: Critical OS process '{procName}' (PID {pid}) cannot be terminated."));
            }

            proc.Kill(entireProcessTree: false);
            if (!proc.WaitForExit(3000))
                return new ProcessTerminateResult(false, pid, UiText.Pick($"'{procName}' (PID {pid}) kapatma isteğine rağmen hâlâ çalışıyor.", $"'{procName}' (PID {pid}) is still running although it was told to end."));
            return new ProcessTerminateResult(true, pid, UiText.Pick($"Dosyayı kilitleyen '{procName}' kapatıldı (PID {pid}).", $"Terminated locking process '{procName}' (PID {pid})."));
        }
        catch (ArgumentException)
        {
            return new ProcessTerminateResult(false, pid, UiText.Pick($"PID {pid} artık çalışmıyor.", $"Process PID {pid} is no longer running."));
        }
        catch (Exception ex)
        {
            return new ProcessTerminateResult(false, pid, UiText.Pick($"PID {pid} kapatılamadı: {ex.Message}", $"Failed to terminate PID {pid}: {ex.Message}"));
        }
    }

    internal async Task<WingetCheckResult> CheckOutdatedAppsAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            return new([], "Winget is supported on Windows only.");

        var (exitCode, stdout, stderr) = await RunWingetAsync(
            ["upgrade", "--include-unknown", "--accept-source-agreements", "--disable-interactivity"],
            cancellationToken).ConfigureAwait(false);
        return ReadCheck(exitCode, stdout, stderr);
    }

    /// <summary>A table counts even when winget also reports a source it could not reach.</summary>
    internal static WingetCheckResult ReadCheck(int exitCode, string stdout, string stderr)
    {
        var apps = ParseWingetUpgradeOutput(stdout, out var unread);
        if (apps.Count > 0)
            return new(apps, null, unread);
        if (exitCode is not (0 or NoPackagesFound or NoApplicableUpdate))
            return new([], ExplainFailure(exitCode, stdout, stderr));
        // A table that is there but was not understood is not the same as no updates.
        return new([], unread == 0 ? null : UiText.Pick("winget'in listesi okunamadı.", "The list winget printed could not be read."), unread);
    }

    internal async Task<WingetUpgradeResult> UpgradeAppAsync(string appId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return new WingetUpgradeResult(false, string.Empty, -1, "App ID is required.");

        if (!OperatingSystem.IsWindows())
            return new WingetUpgradeResult(false, appId, -1, "Winget is supported on Windows only.");

        var trimmedId = appId.Trim();
        var (exitCode, stdout, stderr) = await RunWingetAsync(UpgradeArguments(trimmedId), cancellationToken).ConfigureAwait(false);

        // "Restart to finish" means that the new version is in place.
        return exitCode switch
        {
            0 => new(true, trimmedId, 0, UiText.Pick("güncellendi", "updated")),
            RestartToFinish => new(true, trimmedId, exitCode, UiText.Pick("güncellendi, bitmesi için bilgisayarı yeniden başlat", "updated, restart the PC to finish")),
            _ => new(false, trimmedId, exitCode, ExplainFailure(exitCode, stdout, stderr))
        };
    }

    /// <summary>
    /// The whole id must match, or winget may pick another program whose id contains it. In a narrow table winget
    /// cuts long ids and ends them with "…"; there the readable part is all there is.
    /// </summary>
    internal static string[] UpgradeArguments(string id)
    {
        string[] rest = ["--include-unknown", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"];
        return id.EndsWith('…')
            ? ["upgrade", "--id", id.TrimEnd('…'), .. rest]
            : ["upgrade", "--id", id, "--exact", .. rest];
    }

    private const int NoPackagesFound = unchecked((int)0x8A150014);
    private const int NoApplicableUpdate = unchecked((int)0x8A15002B);
    private const int RestartToFinish = unchecked((int)0x8A150109);

    /// <summary>The codes and their meaning come from `winget error`.</summary>
    internal static string ExplainFailure(int exitCode, string stdout, string stderr)
    {
        var known = unchecked((uint)exitCode) switch
        {
            0x8A150011 => UiText.Pick("indirilen dosya beklenenle aynı değil, kurulmadı", "the downloaded file is not the expected one, so it was not installed"),
            0x8A150014 => UiText.Pick("paket bulunamadı", "the package was not found"),
            0x8A15002B => UiText.Pick("uygun güncelleme yok", "there is no update for it"),
            0x8A150101 or 0x8A150103 or 0x8A150111 => UiText.Pick("program açık; kapatıp yeniden dene", "the program is open; close it and try again"),
            0x8A150102 => UiText.Pick("başka bir kurulum sürüyor; bitince yeniden dene", "another installation is running; try again when it ends"),
            0x8A150105 => UiText.Pick("diskte yer yok", "the disk is full"),
            0x8A150107 => UiText.Pick("internet bağlantısı yok", "there is no internet connection"),
            0x8A15010A => UiText.Pick("önce bilgisayarı yeniden başlat", "restart the PC first"),
            0x8A15010C => UiText.Pick("kurulum iptal edildi", "the installation was cancelled"),
            0x8A15010F => UiText.Pick("kurum ilkesi engelliyor", "a policy of your organisation blocks it"),
            _ => null
        };
        if (known is not null) return known;

        // Without a known code, winget's own last line says most; the lines above it are progress bars.
        var detail = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr)
            .Split('\n', '\r').Select(static l => l.Trim()).LastOrDefault(static l => l.Any(char.IsLetter));
        return detail ?? UiText.Pick($"winget {exitCode} koduyla durdu", $"winget stopped with code {exitCode}");
    }

    /// <summary>
    /// Parses the tables of `winget upgrade`; the second one holds the programs that are only updated by name.
    /// Column titles and footers are translated, so nothing here depends on words: a header is the line above a
    /// dashed separator, and each column starts where a title starts (measured in console cells, the unit winget
    /// pads with).
    /// </summary>
    internal static IReadOnlyList<WingetUpgradeEntry> ParseWingetUpgradeOutput(string? output) =>
        ParseWingetUpgradeOutput(output, out _);

    internal static IReadOnlyList<WingetUpgradeEntry> ParseWingetUpgradeOutput(string? output, out int unreadTables)
    {
        unreadTables = 0;
        if (string.IsNullOrWhiteSpace(output))
            return [];

        // Progress spinners redraw with a bare '\r'; treating it as a line break isolates the header.
        var lines = output
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        var results = new List<WingetUpgradeEntry>();
        for (var i = 1; i < lines.Length; i++)
        {
            if (!IsSeparatorLine(lines[i]))
                continue;
            var before = results.Count;
            ReadTable(lines, i, results);
            if (results.Count == before)
                unreadTables++;
        }

        return results.DistinctBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ReadTable(string[] lines, int separatorIdx, List<WingetUpgradeEntry> results)
    {
        var header = ToCells(lines[separatorIdx - 1].TrimStart(' ', '\t', '\b', '-', '\\', '|', '/', '█', '▒'));
        var starts = new List<int>(5);
        for (var c = 0; c < header.Count; c++)
        {
            if (header[c] != " " && (c == 0 || header[c - 1] == " "))
                starts.Add(c);
        }

        // Name, Id, Version, Available and (unless a single source was requested) Source.
        if (starts.Count is < 4 or > 5)
            return;

        var idCol = starts[1];
        var verCol = starts[2];
        var availCol = starts[3];
        var srcCol = starts.Count == 5 ? starts[4] : -1;

        for (var i = separatorIdx + 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
                continue;

            // The first line that does not fit the columns is the footer.
            var cells = ToCells(lines[i]);
            if (cells.Count <= availCol ||
                cells[idCol - 1] != " " || cells[verCol - 1] != " " || cells[availCol - 1] != " " ||
                (srcCol > 0 && cells.Count > srcCol && cells[srcCol - 1] != " "))
            {
                break;
            }

            var name = Slice(cells, 0, idCol);
            var id = Slice(cells, idCol, verCol);
            var current = Slice(cells, verCol, availCol);
            var available = Slice(cells, availCol, srcCol > 0 ? srcCol : cells.Count);
            var source = srcCol > 0 ? Slice(cells, srcCol, cells.Count) : string.Empty;

            if (name.Length == 0 || id.Length == 0 || available.Length == 0 ||
                id.Contains(' ', StringComparison.Ordinal) || source.Contains(' ', StringComparison.Ordinal))
            {
                break;
            }

            results.Add(new WingetUpgradeEntry(name, id, current, available, source));
        }

    }

    private static bool IsSeparatorLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 8 && trimmed.All(static ch => ch == '-');
    }

    /// <summary>One element per console cell; a double-width character is followed by an empty cell.</summary>
    private static List<string> ToCells(string line)
    {
        var cells = new List<string>(line.Length);
        foreach (var rune in line.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (cells.Count > 0 && category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            {
                cells[^1] += rune.ToString();
                continue;
            }

            cells.Add(rune.ToString());
            if (IsWide(rune.Value))
                cells.Add(string.Empty);
        }

        return cells;
    }

    private static bool IsWide(int c) =>
        c is >= 0x1100 and <= 0x115F
            or >= 0x2E80 and <= 0x303E
            or >= 0x3041 and <= 0x33FF
            or >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0x9FFF
            or >= 0xA000 and <= 0xA4CF
            or >= 0xAC00 and <= 0xD7A3
            or >= 0xF900 and <= 0xFAFF
            or >= 0xFE30 and <= 0xFE6F
            or >= 0xFF00 and <= 0xFF60
            or >= 0xFFE0 and <= 0xFFE6
            or >= 0x1F300 and <= 0x1F64F
            or >= 0x1F900 and <= 0x1F9FF
            or >= 0x20000 and <= 0x3FFFD;

    private static string Slice(List<string> cells, int start, int end)
    {
        var clampedEnd = Math.Min(end, cells.Count);
        return clampedEnd > start
            ? string.Concat(cells.GetRange(start, clampedEnd - start)).Trim()
            : string.Empty;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunWingetAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var wingetPath = string.IsNullOrWhiteSpace(localAppData)
            ? string.Empty
            : Path.Combine(localAppData, "Microsoft", "WindowsApps", "winget.exe");

        if (string.IsNullOrWhiteSpace(wingetPath) || !File.Exists(wingetPath))
            return (-1, string.Empty, UiText.Pick("Bu bilgisayarda winget yok. Microsoft Store'dan \"Uygulama Yükleyicisi\"ni kurabilirsin.", "winget is not on this PC. You can get \"App Installer\" from the Microsoft Store."));

        using var alias = WingetAlias.Open(wingetPath);
        if (alias is null)
        {
            return (-1, string.Empty, UiText.Pick(
                "winget dosyası Microsoft'un kısayolu değil; güvenlik için çalıştırılmadı.",
                "The winget file is not Microsoft's link, so it was not run."));
        }

        var psi = new ProcessStartInfo
        {
            FileName = alias.Path,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            // winget writes UTF-8; the OEM code page would turn "…" into three characters and shift columns.
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (-1, string.Empty, UiText.Pick("winget.exe başlatılamadı.", "Unable to launch winget.exe."));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    private enum RM_APP_TYPE
    {
        RmUnknownApp = 0,
        RmMainWindow = 1,
        RmOtherWindow = 2,
        RmService = 3,
        RmExplorer = 4,
        RmConsole = 5,
        RmCritical = 1000
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
        public string strAppName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
        public string strServiceShortName;

        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;

        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmStartSession(
        out uint pSessionHandle,
        int dwSessionFlags,
        string strSessionKey);

    [DllImport("rstrtmgr.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmRegisterResources(
        uint pSessionHandle,
        uint nFiles,
        string[] rgsFileNames,
        uint nApplications,
        [In] RM_UNIQUE_PROCESS[]? rgApplications,
        uint nServices,
        string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps,
        out uint lpdwRebootReasons);
}
