using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record RamCleanResult(
    bool Success,
    long FreedBytes,
    double RamPercentBefore,
    double RamPercentAfter,
    int TrimmedProcesses,
    string Summary);

internal sealed class AutoOptimizerService : IDisposable
{
    private const int SystemMemoryListInformation = 80;
    private const int MemoryPurgeStandbyList = 4;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessSetQuota = 0x0100;

    internal static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan DefaultMinimumGap = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan MaxBackoffWait = TimeSpan.FromHours(2);
    internal static readonly TimeSpan BalloonInterval = TimeSpan.FromHours(1);
    internal const int RearmMarginPercent = 5;
    internal const long LittleFreedBytes = 256L * 1024 * 1024;

    private readonly object _sync = new();
    private readonly GuidedCleanService _cleaner;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _minimumGap;
    private readonly Func<(double UsedPercent, ulong TotalBytes, ulong AvailableBytes)> _readMemory;
    private readonly Func<bool> _purgeStandby;
    private readonly Func<CancellationToken, int> _trimIdle;
    private readonly Func<bool> _fullScreenActive;
    private AppSettingsData _settings;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _startupTempCleanRan;
    private DateTimeOffset _lastAutoCleanUtc = DateTimeOffset.MinValue;
    private bool _fellBelowThreshold;
    private int _weakRuns;

    internal event Action<RamCleanResult>? AutoCleanCompleted;

    internal AutoOptimizerService(
        AppSettingsData? initialSettings = null,
        GuidedCleanService? cleaner = null,
        TimeSpan? pollInterval = null,
        TimeSpan? minimumGap = null,
        Func<(double UsedPercent, ulong TotalBytes, ulong AvailableBytes)>? memoryReader = null,
        Func<bool>? purgeStandby = null,
        Func<CancellationToken, int>? trimIdle = null,
        Func<bool>? fullScreenActive = null)
    {
        _settings = initialSettings ?? new AppSettingsData();
        _cleaner = cleaner ?? new GuidedCleanService();
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _minimumGap = minimumGap ?? DefaultMinimumGap;
        _readMemory = memoryReader ?? ReadMemoryStatus;
        _purgeStandby = purgeStandby ?? TryPurgeStandbyList;
        _trimIdle = trimIdle ?? TrimIdleWorkingSets;
        _fullScreenActive = fullScreenActive ?? TaskbarEdgeDetector.IsFullscreenAppActive;
    }

    internal AppSettingsData CurrentSettings
    {
        get { lock (_sync) return _settings; }
    }

    internal void UpdateSettings(AppSettingsData settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_sync)
        {
            _settings = settings;
        }
    }

    internal void UpdateSettings(AppSettings settingsStore)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        UpdateSettings(settingsStore.Load());
    }

    internal void StartBackgroundLoop()
    {
        lock (_sync)
        {
            if (_loopTask is not null && !_loopTask.IsCompleted)
                return;

            _loopCts?.Dispose();
            _loopCts = new CancellationTokenSource();
            var ct = _loopCts.Token;
            _loopTask = Task.Run(() => RunSchedulerLoopAsync(ct), ct);
        }
    }

    internal void StopBackgroundLoop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _loopCts;
            _loopCts = null;
            _loopTask = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    internal Task<RamCleanResult> CleanRamNowAsync(bool? trimIdleProcesses = null, CancellationToken token = default) =>
        Task.Run(() => CleanRamNowCore(trimIdleProcesses ?? CurrentSettings.AutoTrimIdleProcesses, token), token);

    internal static (double UsedPercent, ulong TotalBytes, ulong AvailableBytes) ReadMemoryStatus()
    {
        if (!OperatingSystem.IsWindows())
            return (0, 0, 0);

        var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
            return (0, 0, 0);

        var used = status.ullTotalPhys > status.ullAvailPhys ? status.ullTotalPhys - status.ullAvailPhys : 0;
        var pct = Math.Round(used * 100.0 / status.ullTotalPhys, 1);
        return (pct, status.ullTotalPhys, status.ullAvailPhys);
    }

    private async Task RunSchedulerLoopAsync(CancellationToken token)
    {
        if (CurrentSettings.AutoTempCleanOnStartup && !_startupTempCleanRan)
        {
            _startupTempCleanRan = true;
            try
            {
                // The same temporary files and the same day of grace as in "Clean my PC".
                _cleaner.Clean([CleanGroupKind.TemporaryFiles], exclusions: CurrentSettings.ExcludedCacheEntries, token: token);
            }
            catch
            {
                // Best-effort startup temp clean.
            }
        }

        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                _ = await EvaluateThresholdTickAsync(token: token);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    internal async Task<RamCleanResult?> EvaluateThresholdTickAsync(
        Func<double>? memoryPercentReader = null,
        Func<DateTimeOffset>? clock = null,
        Func<bool, CancellationToken, Task<RamCleanResult>>? cleanRunner = null,
        CancellationToken token = default)
    {
        var cfg = CurrentSettings;
        if (!cfg.AutoRamCleanEnabled && !cfg.AutoTrimIdleProcesses)
            return null;

        var now = (clock ?? (() => DateTimeOffset.UtcNow))();
        var hasRun = _lastAutoCleanUtc != DateTimeOffset.MinValue;
        var since = now - _lastAutoCleanUtc;

        // A run that freed little doubles the wait for the next one.
        var interval = TimeSpan.FromMinutes(cfg.AutoRamIntervalMinutes);
        if (interval < _minimumGap) interval = _minimumGap;
        var wait = interval * (1 << _weakRuns);
        if (wait > MaxBackoffWait) wait = MaxBackoffWait;

        if (cfg.AutoRamCleanEnabled)
        {
            var usedPct = (memoryPercentReader ?? (() => _readMemory().UsedPercent))();
            if (usedPct < cfg.AutoRamThresholdPercent - RearmMarginPercent)
                _fellBelowThreshold = true;
            if (usedPct < cfg.AutoRamThresholdPercent)
                return null;

            if (hasRun)
            {
                var rearmedByDrop = _fellBelowThreshold && _weakRuns == 0;
                if (since < _minimumGap || (!rearmedByDrop && since < wait))
                    return null;
            }
        }
        else if (hasRun && since < wait)
        {
            return null;
        }

        // Never interrupt a game or a full-screen app from the background.
        if (_fullScreenActive())
            return null;

        _lastAutoCleanUtc = now;
        _fellBelowThreshold = false;
        var result = cleanRunner is not null
            ? await cleanRunner(cfg.AutoTrimIdleProcesses, token)
            : await CleanRamNowAsync(cfg.AutoTrimIdleProcesses, token);
        _weakRuns = result.FreedBytes < LittleFreedBytes ? Math.Min(_weakRuns + 1, 4) : 0;
        AutoCleanCompleted?.Invoke(result);
        return result;
    }

    /// <summary>At most one tray balloon per hour, and none when little was freed.</summary>
    internal static bool ShouldShowBalloon(long freedBytes, DateTimeOffset now, DateTimeOffset lastShownUtc) =>
        freedBytes >= LittleFreedBytes && now - lastShownUtc >= BalloonInterval;

    private RamCleanResult CleanRamNowCore(bool trimIdleProcesses, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            return new(false, 0, 0, 0, 0, "Supported on Windows only.");

        var (pctBefore, _, availBefore) = _readMemory();

        var standbyPurged = _purgeStandby();
        var trimmedCount = 0;

        if (trimIdleProcesses || !standbyPurged)
        {
            trimmedCount = _trimIdle(token);
        }

        var (pctAfter, _, availAfter) = _readMemory();
        // Only the real change in available memory counts: trimmed working sets often come straight back.
        var freedBytes = availAfter > availBefore ? (long)(availAfter - availBefore) : 0L;
        var freedMb = Math.Round(freedBytes / (1024.0 * 1024.0), 1);

        var success = standbyPurged || trimmedCount > 0;
        var trimmedPart = trimmedCount > 0
            ? UiText.Pick($", {trimmedCount} boştaki programın belleği daraltıldı", $", {trimmedCount} idle programs trimmed")
            : string.Empty;
        var change = UiText.Pick($"{freedMb:0} MB açıldı (%{pctBefore:0} → %{pctAfter:0})", $"{freedMb:0} MB freed ({pctBefore:0}% → {pctAfter:0}%)");
        var summary = standbyPurged
            ? UiText.Pick($"Bekleyen bellek boşaltıldı{trimmedPart}: {change}.", $"Standby memory cleared{trimmedPart}: {change}.")
            : trimmedCount > 0
                ? UiText.Pick($"Boştaki {trimmedCount} programın belleği daraltıldı: {change}.", $"{trimmedCount} idle programs trimmed: {change}.")
                : UiText.Pick("Bekleme listesini boşaltmak yönetici izni ister; bellek boşaltılamadı.", "Standby list purge requires Administrator privileges; no user working sets freed.");

        return new(success, freedBytes, pctBefore, pctAfter, trimmedCount, summary);
    }

    private static bool TryPurgeStandbyList()
    {
        try
        {
            if (!TryEnablePrivilege("SeProfileSingleProcessPrivilege"))
                return false;

            var command = MemoryPurgeStandbyList;
            var status = NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));
            return status == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryEnablePrivilege(string privilegeName)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var tokenHandle) ||
            tokenHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (!LookupPrivilegeValueW(null, privilegeName, out var luid))
                return false;

            var tp = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };

            if (!AdjustTokenPrivileges(tokenHandle, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                return false;

            return Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            _ = CloseHandle(tokenHandle);
        }
    }

    private static readonly HashSet<string> NeverTrim = new(StringComparer.OrdinalIgnoreCase)
    {
        "csrss", "dwm", "lsass", "services", "smss", "wininit", "winlogon", "audiodg"
    };

    /// <summary>
    /// Skips system processes, this app, other sessions and the program the user is working in
    /// (including its other processes, which share the same name).
    /// </summary>
    internal static bool ShouldTrim(
        int pid,
        string name,
        int sessionId,
        int currentPid,
        int currentSession,
        int foregroundPid,
        string? foregroundName) =>
        pid > 4 &&
        pid != currentPid &&
        sessionId == currentSession &&
        pid != foregroundPid &&
        !string.Equals(name, foregroundName, StringComparison.OrdinalIgnoreCase) &&
        !NeverTrim.Contains(name);

    private static int TrimIdleWorkingSets(CancellationToken token)
    {
        var trimmed = 0;
        var currentPid = Environment.ProcessId;
        int currentSession;
        using (var cur = Process.GetCurrentProcess())
            currentSession = cur.SessionId;

        var foregroundPid = 0;
        string? foregroundName = null;
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow != IntPtr.Zero && GetWindowThreadProcessId(foregroundWindow, out var rawPid) != 0)
        {
            foregroundPid = (int)rawPid;
            try
            {
                using var foreground = Process.GetProcessById(foregroundPid);
                foregroundName = foreground.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // The window's process just exited.
            }
        }

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (token.IsCancellationRequested) break;
                if (!ShouldTrim(proc.Id, proc.ProcessName, proc.SessionId, currentPid, currentSession, foregroundPid, foregroundName))
                    continue;

                var handle = OpenProcess(ProcessQueryInformation | ProcessSetQuota, false, (uint)proc.Id);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    if (EmptyWorkingSet(handle))
                        trimmed++;
                }
                finally
                {
                    _ = CloseHandle(handle);
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // Skip protected/exited processes.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return trimmed;
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public void Dispose() => StopBackgroundLoop();

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        internal uint dwLength;
        internal uint dwMemoryLoad;
        internal ulong ullTotalPhys;
        internal ulong ullAvailPhys;
        internal ulong ullTotalPageFile;
        internal ulong ullAvailPageFile;
        internal ulong ullTotalVirtual;
        internal ulong ullAvailVirtual;
        internal ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        internal uint LowPart;
        internal int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        internal uint PrivilegeCount;
        internal Luid Luid;
        internal uint Attributes;
    }

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtSetSystemInformation(int systemInformationClass, ref int systemInformation, int systemInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out Luid lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("psapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);
}
