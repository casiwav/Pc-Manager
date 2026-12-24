using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Wire;

namespace Fosheptic.Scanner;

internal sealed partial class QuickScan
{
    private readonly HashSet<string> _runningExecutables = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Evidence> _evidence = [];
    private readonly List<CollectorResult> _collectors = [];
    private WireNetworkConnection[]? _networkSnapshot;
    private WireKernelDriver[]? _kernelDriverSnapshot;

    /// <summary>The collectors of a full scan, in the order their results are reported.</summary>
    internal IReadOnlyList<CollectorStep> CollectorPlan(Action<int, string>? uiStageProgress = null)
    {
        static TimeSpan Seconds(int value) => TimeSpan.FromSeconds(value);
        static CollectorStep Step(string id, Func<CancellationToken, Task<Collection>> run) => new(id, run, Seconds(12));

        return
        [
            new("windows-processes", ct => ProcessEvidence(ct, uiStageProgress), Seconds(30), Seconds(24)),
            new("user-files", FileEvidence, Seconds(30), Seconds(25), After: "windows-processes"),
            Step("windows-prefetch", PrefetchEvidence),
            Step("application-events", CrashEvidence06),
            Step("defender-status", DefenderEvidence),
            Step("windows-security", WindowsSecurityEvidence),
            Step("windows-bam-dam", BamDamEvidence),
            Step("windows-usb-history", UsbHistoryEvidence),
            Step("windows-autoruns", AutorunEvidence06),
            Step("powershell-metadata", PowerShellEvidence06),
            Step("windows-usn", UsnEvidence),
            new("download-history", DownloadHistoryEvidence, Seconds(20), Seconds(16)),
            Step("log-cleaner-traces", LogCleanerTracesEvidence),
            Step("eventlog-clear-audit", EventLogClearEvidence),
            Step("usb-file-activity", UsbFileActivityEvidence),
            Step("amcache-history", AmcacheEvidence),
            Step("shimcache-history", ShimCacheEvidence),
            Step("userassist-history", UserAssistEvidence),
            Step("network-connections", NetworkEvidence),
            new("kernel-drivers", DriverEvidence, Seconds(25), Seconds(20))
        ];
    }

    internal async Task<ScanReport> Collect(Func<int, Task> progress, CancellationToken token, Action<int, string>? uiStageProgress = null)
    {
        var started = DateTimeOffset.UtcNow;
        await RunCollectors(CollectorPlan(uiStageProgress), progress, token);

        return new ScanReport(2, Scope.Version, started, DateTimeOffset.UtcNow, [.. _evidence])
        {
            Collectors = [.. _collectors],
            Findings = [],
            NetworkConnections = _networkSnapshot,
            MemoryAnomalies = null,
            KernelDrivers = _kernelDriverSnapshot
        };
    }

    // Cross-process virtual memory scanning remains strictly on-demand via Deep Inspect
    // so routine system scans never trigger behavioral AV memory-read heuristics.
    private Task<Collection> NetworkEvidence(CancellationToken token)
    {
        const int snapshotCap = 200;
        var records = NewRecords();
        var connections = NetworkConnectionMapper.GetLiveConnections(token);
        token.ThrowIfCancellationRequested();
        _networkSnapshot = connections
            .Take(snapshotCap)
            .Select(c => new WireNetworkConnection(
                c.Protocol, c.LocalAddress, c.LocalPort, c.RemoteAddress, c.RemotePort,
                c.State, c.Pid, c.ProcessName, c.ExecutablePath, c.ClassificationLabel))
            .ToArray();

        foreach (var conn in connections
            .Where(c => c.State == "ESTABLISHED" && c.Classification != FileClassification.WindowsOS &&
                        !string.IsNullOrWhiteSpace(c.RemoteAddress) && c.RemoteAddress != "0.0.0.0")
            .Take(12))
        {
            // The source stays "windows-processes" so analysis rules and saved reports keep their meaning.
            records.Add(new("windows-processes", "collected", "network-connection")
            {
                Name = $"{conn.ProcessName} ({conn.RemoteAddress}:{conn.RemotePort})",
                FullPath = string.IsNullOrWhiteSpace(conn.ExecutablePath) ? null : conn.ExecutablePath,
                Signature = conn.SignatureStatus,
                RelatedName = conn.Publisher,
                Provenance = "windows-iphlpapi-table"
            });
        }

        return Task.FromResult(connections.Count > snapshotCap
            ? new Collection("limited", records, "record_limit")
            : new Collection(connections.Count == 0 ? "absent" : "collected", records));
    }

    private Task<Collection> DriverEvidence(CancellationToken token)
    {
        const int snapshotCap = 500;
        var records = NewRecords();
        var drivers = KernelDriverAuditor.AuditLoadedDrivers(token, () => OutOfTime);
        token.ThrowIfCancellationRequested();
        _kernelDriverSnapshot = drivers
            .Take(snapshotCap)
            .Select(d => new WireKernelDriver(
                d.DriverName, d.NormalizedPath, d.BaseAddressHex, d.SignatureStatus, d.Signer,
                d.IsKnownVulnerableByovd, d.ByovdMatchReason,
                SmartTriage.ClassificationLabel(d.Classification)))
            .ToArray();

        foreach (var drv in drivers.Where(d => d.IsKnownVulnerableByovd || d.IsUnsignedOrUntrusted).Take(12))
        {
            records.Add(new("log-cleaner-traces", "collected",
                drv.IsKnownVulnerableByovd ? "vulnerable-driver-trace" : "unsigned-kernel-driver")
            {
                Name = drv.DriverName,
                FullPath = drv.NormalizedPath,
                Sha256 = string.IsNullOrEmpty(drv.Sha256) ? null : drv.Sha256,
                Signature = drv.SignatureStatus,
                RelatedName = drv.ByovdMatchReason ?? drv.Signer,
                Provenance = "windows-kernel-driver-audit"
            });
        }

        return Task.FromResult(drivers.Count == 0
            ? new Collection("unavailable", records, "source_error")
            : drivers.Count > snapshotCap
                ? new Collection("limited", records, "record_limit")
                : new Collection("collected", records));
    }

    /// <summary>
    /// Orders processes for the deep checks: one entry per program file, riskiest locations first.
    /// </summary>
    internal static List<T> RankDeepTargets<T>(IEnumerable<T> candidates, Func<T, string> path)
    {
        static int Risk(string p)
        {
            if (FileHeuristics.IsKnownThreatName(p)) return 0;
            if (FileTrust.IsHighRiskStagingPath(p)) return 1;
            if (FileTrust.IsStandardSoftwareDirectoryPath(p)) return 4;
            return FileHeuristics.IsSuspiciousUserPath(p) ? 2 : 3;
        }

        return [.. candidates.DistinctBy(path, StringComparer.OrdinalIgnoreCase).OrderBy(c => Risk(path(c)))];
    }

    private static string? SafeName(string? name) => name is { Length: >= 1 and <= 100 } &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ' ') ? name : null;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetModuleHandleW(string lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentProcess();

    private Task<Collection> ProcessEvidence(CancellationToken token, Action<int, string>? uiStageProgress = null)
    {
        void Stage(int percent, string message)
        {
            if (!token.IsCancellationRequested) uiStageProgress?.Invoke(percent, message);
        }

        Stage(10, "Inspecting active Windows & user processes");
        const int processCap = 50;
        var threatRecords = new RecordList();
        var coreRecords = new RecordList();
        Publish(() => [.. threatRecords.Snapshot().Concat(coreRecords.Snapshot()).Take(processCap)]);
        var candidates = new List<(Process Process, string Path)>();
        var deepTruncated = false;
        var executables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenProcessPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var limited = false;
        var detailedCount = 0;
        long inspectBudget = FileHeuristics.DefaultTotalInspectBudget;
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                token.ThrowIfCancellationRequested();
                if (OutOfTime) break;
                if (process.Id <= 4 || process.Id == Environment.ProcessId) continue;

                string processName;
                try { processName = process.ProcessName; }
                catch (InvalidOperationException) { continue; }
                var name = SafeName(processName);
                if (name is null) continue;

                string? processPath = null;
                try
                {
                    var path = process.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && path.Length <= 512 && !path.Any(char.IsControl))
                        processPath = path;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    limited = true;
                    continue;
                }

                if (processPath is null) continue;

                var isWindowsSys = FileTrust.IsWindowsSystemDirectoryPath(processPath);
                if (!isWindowsSys)
                    candidates.Add((process, processPath));

                if (Path.GetPathRoot(processPath) is { Length: 3 } root && root[1] == ':' && !isWindowsSys &&
                    executables.Add(processPath))
                    CurrentCapture.Value?.AddExecutable(processPath);

                // Prioritize non-OS user processes in core process listing; skip duplicate path instances.
                if (isWindowsSys || !seenProcessPaths.Add(processPath)) continue;
                if (++detailedCount > 14) { limited = true; continue; }

                DateTimeOffset? started = null;
                try
                {
                    var rawStart = process.StartTime.ToUniversalTime();
                    var utcNow = DateTime.UtcNow;
                    started = rawStart > utcNow ? utcNow : rawStart;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { limited = true; }

                var (procSig, procSigner) = FileTrust.CheckDetailed(processPath);
                (string Name, string? FullPath)[] modules = [];
                try
                {
                    modules = process.Modules.Cast<ProcessModule>()
                        .Select(module => (
                            Name: SafeName(module.ModuleName),
                            FullPath: module.FileName is { Length: >= 1 and <= 512 } fn && !fn.Any(char.IsControl) ? fn : null))
                        .Where(m => m.Name is not null &&
                                    !string.Equals(m.FullPath, processPath, StringComparison.OrdinalIgnoreCase) &&
                                    !FileTrust.IsWindowsSystemDirectoryPath(m.FullPath))
                        .Select(m => (Name: m.Name!, m.FullPath))
                        .DistinctBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                        .Take(2)
                        .ToArray();
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    limited = true;
                }

                coreRecords.Add(new("windows-processes", "collected", "process")
                {
                    Name = name,
                    ObservedAt = started,
                    FullPath = processPath,
                    Signature = procSig,
                    RelatedName = procSigner,
                    Provenance = "windows-process-api"
                });

                foreach (var module in modules)
                {
                    var (modSig, modSigner) = module.FullPath is not null
                        ? FileTrust.CheckDetailed(module.FullPath)
                        : ("unavailable", (string?)null);
                    coreRecords.Add(new("windows-processes", "collected", "module")
                    {
                        Name = module.Name,
                        FullPath = module.FullPath,
                        Signature = modSig,
                        RelatedName = modSigner,
                        Provenance = "windows-process-module-api"
                    });
                }
            }

            // Live memory & integrity sweep across user-space processes, overlays, DNS cache & DPS/PcaSvc service memory.
            if (!OutOfTime)
            {
                var userSpaceTargets = RankDeepTargets(candidates, c => c.Path).ConvertAll(c => c.Process);
                ScanLiveForensicSignals(processes, userSpaceTargets, threatRecords, ref inspectBudget, token, Stage, ref deepTruncated);
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }

        CheckNtdllInlineHooks(threatRecords, token);

        var records = new List<Evidence>(processCap);
        foreach (var item in threatRecords)
        {
            if (records.Count >= processCap) { limited = true; break; }
            records.Add(item);
        }
        foreach (var item in coreRecords)
        {
            if (records.Count >= processCap) { limited = true; break; }
            records.Add(item);
        }

        var limitation = limited ? "process_or_module_access" : deepTruncated ? "deep_check_limit" : null;
        return Task.FromResult(limitation is not null ? new Collection("limited", records, limitation, [.. executables]) :
            new Collection(records.Count == 0 ? "absent" : "collected", records, RunningExecutables: [.. executables]));
    }

    private static void CheckNtdllInlineHooks(IList<Evidence> records, CancellationToken token)
    {
        string[] watchedExports = [
            "NtQuerySystemInformation",
            "NtOpenProcess",
            "NtReadVirtualMemory",
            "NtQueryVirtualMemory",
            "NtProtectVirtualMemory"
        ];
        try
        {
            var hNtdll = GetModuleHandleW("ntdll.dll");
            if (hNtdll == IntPtr.Zero) return;
            var self = GetCurrentProcess();
            var buf = new byte[12];
            foreach (var exportName in watchedExports)
            {
                token.ThrowIfCancellationRequested();
                var addr = GetProcAddress(hNtdll, exportName);
                if (addr == IntPtr.Zero) continue;
                // Use ReadProcessMemory instead of Marshal.Copy so guarded/hooked pages cannot raise uncatchable AccessViolationException.
                if (!ReadProcessMemory(self, addr, buf, buf.Length, out var bytesRead) || (int)bytesRead < 12)
                    continue;

                var hooked = buf[0] == 0xE9 ||
                             (buf[0] == 0xFF && buf[1] == 0x25) ||
                             (buf[0] == 0x68 && buf[5] == 0xC3) ||
                             (buf[0] == 0x48 && buf[1] == 0xB8 && buf[10] == 0xFF && (buf[11] == 0xE0 || buf[11] == 0xD0));
                if (hooked)
                {
                    records.Add(new("windows-processes", "collected", "inline-hook-detected")
                    {
                        Name = exportName,
                        FullPath = $"Inline hook byte (0x{buf[0]:X2}) detected at ntdll.dll!{exportName}",
                        Provenance = "windows-ntdll-hook-check"
                    });
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { }
    }
}
