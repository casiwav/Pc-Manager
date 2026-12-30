using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

public sealed record SlowStartupAppEntry(
    string Name,
    string? FriendlyName,
    int DegradationTimeMs,
    int TotalTimeMs,
    DateTimeOffset? RecordedAtUtc);

public sealed record BootPerformanceReport(
    bool Available,
    DateTimeOffset? LastBootTimeUtc,
    int? BootDurationMs,
    int? MainPathBootTimeMs,
    int? BootPostBootTimeMs,
    IReadOnlyList<SlowStartupAppEntry> SlowStartupApps,
    string Summary);

public sealed record DiskBenchmarkResult(
    string DriveRoot,
    double WriteMBps,
    double ReadMBps,
    int SizeMb,
    double ElapsedSeconds,
    string? Error);

/// <param name="Root">"D:\"</param>
/// <param name="Model">Name of the disk the drive is on; null when Windows does not tell.</param>
/// <param name="DiskNumber">Two drives with the same number are parts of one disk.</param>
internal sealed record BenchmarkDrive(string Root, string? Model, int? DiskNumber)
{
    internal string Label => Model is null ? Root.TrimEnd('\\') : $"{Root.TrimEnd('\\')}  {Model}";

    /// <summary>One drive of each disk: a disk split into C: and D: is as fast in both.</summary>
    internal static IReadOnlyList<BenchmarkDrive> OnePerDisk(IEnumerable<BenchmarkDrive> drives) =>
        drives.DistinctBy(d => d.DiskNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? d.Root).ToList();
}

public sealed record BackupInstalledProgramEntry(
    string DisplayName,
    string? DisplayVersion,
    string? Publisher,
    string? InstallDate);

public sealed record PreFormatBackupResult(
    bool Success,
    string BackupFolder,
    IReadOnlyList<string> ExportedFiles,
    int InstalledProgramCount,
    string Summary,
    int DriverCount = 0);

public sealed class BootAndDiskBenchmarkService
{
    private const string DiagnosticsPerfLog = "Microsoft-Windows-Diagnostics-Performance/Operational";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _settingsFilePath;

    private const int NoDrivers = 259; // ERROR_NO_MORE_ITEMS
    private const int RestartNeeded = 3010;

    private readonly Func<string, IProgress<string>?, Task<(int Code, string Output)>> _exportDrivers;

    public BootAndDiskBenchmarkService(
        string? settingsFilePathOverride = null,
        Func<string, IProgress<string>?, Task<(int Code, string Output)>>? exportDrivers = null)
    {
        _exportDrivers = exportDrivers ?? ExportDriversAsync;
        _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePathOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "settings.json")
            : settingsFilePathOverride;
    }

    public BootPerformanceReport AnalyzeBootPerformance()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new BootPerformanceReport(false, null, null, null, null, [], "Boot diagnostics are only supported on Windows.");
        }

        var event100Xmls = new List<string>();
        var event101Xmls = new List<string>();

        try
        {
            var query100 = new EventLogQuery(DiagnosticsPerfLog, PathType.LogName, "*[System[(EventID=100)]]")
            {
                ReverseDirection = true
            };
            using (var reader100 = new EventLogReader(query100))
            {
                using var evt = reader100.ReadEvent();
                if (evt is not null)
                    event100Xmls.Add(evt.ToXml());
            }

            var query101 = new EventLogQuery(DiagnosticsPerfLog, PathType.LogName, "*[System[(EventID=101)]]")
            {
                ReverseDirection = true
            };
            using var reader101 = new EventLogReader(query101);
            for (var i = 0; i < 100; i++)
            {
                using var evt = reader101.ReadEvent();
                if (evt is null) break;
                event101Xmls.Add(evt.ToXml());
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or IOException)
        {
            return new BootPerformanceReport(
                Available: false,
                LastBootTimeUtc: null,
                BootDurationMs: null,
                MainPathBootTimeMs: null,
                BootPostBootTimeMs: null,
                SlowStartupApps: [],
                Summary: UiText.Pick($"Windows açılış günlüğü okunamadı ({ex.Message}).", $"Windows Diagnostics-Performance log unavailable ({ex.Message})."));
        }

        return ParseBootEventXmls(event100Xmls, event101Xmls);
    }

    private static readonly TimeSpan SameBoot = TimeSpan.FromMinutes(10);

    public static BootPerformanceReport ParseBootEventXmls(
        IEnumerable<string> event100Xmls,
        IEnumerable<string> event101Xmls)
    {
        ArgumentNullException.ThrowIfNull(event100Xmls);
        ArgumentNullException.ThrowIfNull(event101Xmls);

        DateTimeOffset? lastBootTime = null;
        int? bootDuration = null;
        int? mainPath = null;
        int? postBoot = null;

        foreach (var xml in event100Xmls)
        {
            if (string.IsNullOrWhiteSpace(xml)) continue;
            try
            {
                var doc = XDocument.Parse(xml);
                var dataMap = ExtractEventDataMap(doc);
                lastBootTime = ExtractTimeCreated(doc) ?? lastBootTime;
                bootDuration = TryParseInt(dataMap, "BootDuration") ?? bootDuration;
                mainPath = TryParseInt(dataMap, "MainPathBootTime") ?? mainPath;
                postBoot = TryParseInt(dataMap, "BootPostBootTime") ?? postBoot;
                if (bootDuration.HasValue)
                    break;
            }
            catch
            {
                // Skip malformed event XML.
            }
        }

        var slowApps = new List<SlowStartupAppEntry>();
        foreach (var xml in event101Xmls)
        {
            if (string.IsNullOrWhiteSpace(xml)) continue;
            try
            {
                var doc = XDocument.Parse(xml);
                var dataMap = ExtractEventDataMap(doc);
                var name = dataMap.GetValueOrDefault("Name")
                           ?? dataMap.GetValueOrDefault("FileName")
                           ?? "Unknown";
                var friendly = dataMap.GetValueOrDefault("FriendlyName");
                var degradation = TryParseInt(dataMap, "DegradationTime") ?? 0;
                var total = TryParseInt(dataMap, "TotalTime") ?? degradation;
                var recorded = ExtractTimeCreated(doc);

                slowApps.Add(new SlowStartupAppEntry(name, friendly, degradation, total, recorded));
            }
            catch
            {
                // Skip malformed event XML.
            }
        }

        // Event 101 is written together with the boot it belongs to; older boots are not what slows the PC now.
        var newest = lastBootTime ?? slowApps.Max(a => a.RecordedAtUtc);
        var orderedSlowApps = slowApps
            .Where(a => newest is null || a.RecordedAtUtc is null || (newest.Value - a.RecordedAtUtc.Value).Duration() <= SameBoot)
            .OrderByDescending(a => a.DegradationTimeMs)
            .DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!bootDuration.HasValue && orderedSlowApps.Count == 0)
        {
            return new BootPerformanceReport(
                Available: false,
                LastBootTimeUtc: null,
                BootDurationMs: null,
                MainPathBootTimeMs: null,
                BootPostBootTimeMs: null,
                SlowStartupApps: [],
                Summary: UiText.Pick("Windows günlüğünde yakın tarihli açılış kaydı yok (olay 100/101).", "No recent boot performance events (Event ID 100/101) recorded."));
        }

        var secText = bootDuration.HasValue
            ? ShellHelpers.FormatDuration(bootDuration.Value)
            : UiText.Pick("bilinmiyor", "unknown");
        var summary = UiText.Pick($"Son açılış: {secText} (ana bölüm {mainPath ?? 0} ms, sonrası {postBoot ?? 0} ms); açılışı yavaşlatan öğe: {orderedSlowApps.Count}.", $"Last boot: {secText} (main path {mainPath ?? 0} ms, post-boot {postBoot ?? 0} ms); {orderedSlowApps.Count} slow startup item(s).");

        return new BootPerformanceReport(
            Available: true,
            LastBootTimeUtc: lastBootTime,
            BootDurationMs: bootDuration,
            MainPathBootTimeMs: mainPath,
            BootPostBootTimeMs: postBoot,
            SlowStartupApps: orderedSlowApps,
            Summary: summary);
    }

    private const int SectorAlignment = 4096;

    private static int AlignedOffset(byte[] pinned)
    {
        var address = (long)System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(pinned, 0);
        return (int)((SectorAlignment - address % SectorAlignment) % SectorAlignment);
    }

    public async Task<DiskBenchmarkResult> RunDiskSpeedBenchmarkAsync(
        string driveRoot,
        int sizeMb = 64,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var clampedMb = Math.Clamp(sizeMb, 1, 1024);
        if (ResolveWritableBenchmarkDirectory(driveRoot) is not { } targetDir)
        {
            return new DiskBenchmarkResult(driveRoot, 0, 0, clampedMb, 0, UiText.Pick(
                "Bu sürücüye yazılamıyor (yazma korumalı, dolu ya da takılı değil).",
                "This drive cannot be written to (write-protected, full or not connected)."));
        }
        var tempFile = Path.Combine(targetDir, $"fosheptic-bench-{Guid.NewGuid():N}.tmp");

        var totalBytes = (long)clampedMb * 1024L * 1024L;
        // Windows would answer the read from memory, so both directions go past its cache. That needs aligned memory.
        const FileOptions noBuffering = (FileOptions)0x20000000;
        var blockSize = Math.Min(8, clampedMb) * 1024 * 1024;
        var pinned = GC.AllocateUninitializedArray<byte>(blockSize + SectorAlignment, pinned: true);
        var buffer = pinned.AsMemory(AlignedOffset(pinned), blockSize);
        Random.Shared.NextBytes(buffer.Span);

        var totalSw = Stopwatch.StartNew();
        try
        {
            progress?.Report(UiText.Pick($"Sıralı yazma ölçülüyor ({clampedMb} MB): {targetDir}...", $"Benchmarking sequential write ({clampedMb} MB) in {targetDir}..."));

            var writeSw = Stopwatch.StartNew();
            using (var file = File.OpenHandle(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                FileOptions.WriteThrough | FileOptions.Asynchronous | noBuffering, totalBytes))
            {
                for (long at = 0; at < totalBytes; at += blockSize)
                {
                    ct.ThrowIfCancellationRequested();
                    await RandomAccess.WriteAsync(file, buffer[..(int)Math.Min(blockSize, totalBytes - at)], at, ct).ConfigureAwait(false);
                }
            }
            writeSw.Stop();

            progress?.Report(UiText.Pick($"Sıralı okuma ölçülüyor ({clampedMb} MB)...", $"Benchmarking sequential read ({clampedMb} MB)..."));

            var readSw = Stopwatch.StartNew();
            using (var file = File.OpenHandle(tempFile, FileMode.Open, FileAccess.Read, FileShare.None,
                FileOptions.SequentialScan | FileOptions.Asynchronous | noBuffering))
            {
                long at = 0;
                int got;
                while (at < totalBytes && (got = await RandomAccess.ReadAsync(file, buffer, at, ct).ConfigureAwait(false)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    at += got;
                }
            }
            readSw.Stop();
            totalSw.Stop();

            var mbDouble = (double)totalBytes / (1024.0 * 1024.0);
            var writeMBps = Math.Round(mbDouble / Math.Max(writeSw.Elapsed.TotalSeconds, 0.001), 2);
            var readMBps = Math.Round(mbDouble / Math.Max(readSw.Elapsed.TotalSeconds, 0.001), 2);
            var elapsed = Math.Round(totalSw.Elapsed.TotalSeconds, 2);

            return new DiskBenchmarkResult(targetDir, writeMBps, readMBps, clampedMb, elapsed, null);
        }
        catch (OperationCanceledException)
        {
            totalSw.Stop();
            return new DiskBenchmarkResult(targetDir, 0, 0, clampedMb, Math.Round(totalSw.Elapsed.TotalSeconds, 2), UiText.Pick("Ölçüm iptal edildi.", "Benchmark cancelled."));
        }
        catch (Exception ex)
        {
            totalSw.Stop();
            return new DiskBenchmarkResult(targetDir, 0, 0, clampedMb, Math.Round(totalSw.Elapsed.TotalSeconds, 2), ex.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    public async Task<PreFormatBackupResult> ExportPreFormatBackupAsync(string outputDir, IProgress<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(outputDir))
            return new PreFormatBackupResult(false, string.Empty, [], 0, UiText.Pick("Hedef klasör seçilmedi.", "Output directory cannot be empty."));

        var folderName = $"Fosheptic-Backup-{DateTime.Now:yyyyMMdd-HHmm}";
        var backupFolder = Path.Combine(outputDir.Trim(), folderName);
        var exportedFiles = new List<string>();

        try
        {
            Directory.CreateDirectory(backupFolder);

            // 1. Export Fosheptic settings.json if present
            if (File.Exists(_settingsFilePath))
            {
                var destSettings = Path.Combine(backupFolder, "settings.json");
                File.Copy(_settingsFilePath, destSettings, overwrite: true);
                exportedFiles.Add(destSettings);
            }

            // 2. Installed programs list (.txt + .json)
            var programs = await Task.Run(QueryInstalledPrograms).ConfigureAwait(false);
            var programsJsonPath = Path.Combine(backupFolder, "installed-programs.json");
            await File.WriteAllTextAsync(programsJsonPath, JsonSerializer.Serialize(programs, JsonOptions)).ConfigureAwait(false);
            exportedFiles.Add(programsJsonPath);

            var programsTxtPath = Path.Combine(backupFolder, "installed-programs.txt");
            var sbProg = new StringBuilder();
            sbProg.AppendLine($"Fosheptic Pre-Format Installed Programs ({programs.Count})");
            sbProg.AppendLine($"Exported: {DateTimeOffset.Now:O}");
            sbProg.AppendLine(new string('-', 72));
            foreach (var p in programs)
            {
                sbProg.AppendLine($"{p.DisplayName} | {p.DisplayVersion ?? "-"} | {p.Publisher ?? "-"}");
            }
            await File.WriteAllTextAsync(programsTxtPath, sbProg.ToString()).ConfigureAwait(false);
            exportedFiles.Add(programsTxtPath);

            // 3. 3rd-party drivers (drivers.txt)
            var driversPath = Path.Combine(backupFolder, "drivers.txt");
            var (pnpOk, pnpOut, pnpErr) = await Task.Run(() => RunSystemTool("pnputil.exe", "/enum-drivers", 8000)).ConfigureAwait(false);
            var driversText = pnpOk && !string.IsNullOrWhiteSpace(pnpOut)
                ? pnpOut
                : $"pnputil /enum-drivers unavailable: {pnpErr}";
            await File.WriteAllTextAsync(driversPath, driversText).ConfigureAwait(false);
            exportedFiles.Add(driversPath);

            // 4. Network / DNS summary (network-summary.txt)
            var networkPath = Path.Combine(backupFolder, "network-summary.txt");
            var netSummary = await Task.Run(BuildNetworkSummaryText).ConfigureAwait(false);
            await File.WriteAllTextAsync(networkPath, netSummary).ConfigureAwait(false);
            exportedFiles.Add(networkPath);

            // 5. The driver packages themselves, so that they can be installed again after the format.
            var driverFolder = Path.Combine(backupFolder, "drivers");
            Directory.CreateDirectory(driverFolder);
            progress?.Report(UiText.Pick("Sürücüler kopyalanıyor...", "Copying drivers..."));
            var (code, output) = await _exportDrivers(driverFolder, progress).ConfigureAwait(false);
            var drivers = Directory.EnumerateFiles(driverFolder, "*.inf", SearchOption.AllDirectories).Count();
            var driversOk = code is 0 or RestartNeeded || (code == NoDrivers && drivers == 0);

            var summary = UiText.Pick(
                $"Yedek yazıldı: {backupFolder}. {programs.Count} kurulu programın listesi ve ağ ayarları kaydedildi.",
                $"Backup written to {backupFolder}. The list of {programs.Count} installed programs and the network settings were saved.");
            summary += " " + (driversOk
                ? UiText.Pick($"{drivers} sürücü paketi 'drivers' klasörüne kopyalandı.", $"{drivers} driver packages were copied to the 'drivers' folder.")
                : UiText.Pick($"Sürücüler tam kopyalanamadı ({drivers} paket kopyalandı): {LastLine(output, code)}", $"Not all drivers could be copied ({drivers} packages copied): {LastLine(output, code)}"));
            summary += " " + UiText.Pick("Kişisel dosyalarınız (belgeler, fotoğraflar, oyun kayıtları) ve programların kendisi bu yedekte yok.", "Your personal files (documents, photos, game saves) and the programs themselves are not in this backup.");
            if (string.Equals(Path.GetPathRoot(Path.GetFullPath(backupFolder)), Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
                summary += " " + UiText.Pick("Bu klasör Windows sürücüsünde: format atmadan önce başka bir diske kopyalayın.", "This folder is on the Windows drive: copy it to another disk before you format.");

            return new PreFormatBackupResult(driversOk, backupFolder, exportedFiles, programs.Count, summary, drivers);
        }
        catch (Exception ex)
        {
            return new PreFormatBackupResult(false, backupFolder, exportedFiles, 0, UiText.Pick($"Yedek alınamadı: {ex.Message}", $"Pre-format backup failed: {ex.Message}"));
        }
    }

    private static string LastLine(string output, int code) =>
        output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault()
        ?? UiText.Pick($"pnputil {code} koduyla bitti.", $"pnputil ended with code {code}.");

    // No time limit: copying every driver package can take minutes.
    private static async Task<(int Code, string Output)> ExportDriversAsync(string folder, IProgress<string>? progress)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem,
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var arg in new[] { "/export-driver", "*", folder }) psi.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(psi);
            if (process is null) return (-1, UiText.Pick("pnputil başlatılamadı.", "Failed to start pnputil."));
            var error = process.StandardError.ReadToEndAsync();
            var text = new StringBuilder();
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                text.AppendLine(line);
                progress?.Report(line.Trim());
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            return (process.ExitCode, text + await error.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return (-1, ex.Message);
        }
    }

    /// <summary>The temporary folder stands in for its own drive only; otherwise one disk would get another's speed.</summary>
    internal static string? ResolveWritableBenchmarkDirectory(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot)) return null;
        var candidate = driveRoot.Trim();
        if (Directory.Exists(candidate) && CanWriteTempFile(candidate)) return candidate;
        var temp = Path.GetTempPath();
        return string.Equals(Path.GetPathRoot(temp), Path.GetPathRoot(candidate), StringComparison.OrdinalIgnoreCase) && CanWriteTempFile(temp)
            ? temp
            : null;
    }

    /// <summary>Every drive the speed test can run on, USB sticks too. The Windows drive comes first.</summary>
    internal static IReadOnlyList<BenchmarkDrive> ListBenchmarkDrives()
    {
        var models = new Dictionary<int, string>();
        foreach (var disk in SmartDiskMonitor.QueryDisks())
        {
            if (int.TryParse(disk.DeviceId, out var number) && !string.IsNullOrWhiteSpace(disk.Model))
                models[number] = disk.Model.Trim();
        }

        var windows = Path.GetPathRoot(Environment.SystemDirectory);
        var drives = new List<BenchmarkDrive>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
            var number = SmartDiskMonitor.ReadDiskNumber(drive.Name);
            drives.Add(new(drive.Name, number is { } n ? models.GetValueOrDefault(n) : null, number));
        }
        return drives.OrderByDescending(d => string.Equals(d.Root, windows, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static bool CanWriteTempFile(string dir)
    {
        var probe = Path.Combine(dir, $".fosheptic-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, string> ExtractEventDataMap(XDocument doc)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var elem in doc.Descendants().Where(e => e.Name.LocalName == "Data"))
        {
            var key = elem.Attribute("Name")?.Value;
            if (!string.IsNullOrWhiteSpace(key))
                map[key] = elem.Value ?? string.Empty;
        }
        return map;
    }

    private static DateTimeOffset? ExtractTimeCreated(XDocument doc)
    {
        var raw = doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "TimeCreated")
            ?.Attribute("SystemTime")
            ?.Value;

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)
            ? dto.ToUniversalTime()
            : null;
    }

    private static int? TryParseInt(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;

    private static List<BackupInstalledProgramEntry> QueryInstalledPrograms()
    {
        var list = new List<BackupInstalledProgramEntry>();
        if (!OperatingSystem.IsWindows())
            return list;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ReadUninstallHive(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", list, seen);
        ReadUninstallHive(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", list, seen);
        ReadUninstallHive(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", list, seen);

        return list.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ReadUninstallHive(
        RegistryKey root,
        string subKeyPath,
        List<BackupInstalledProgramEntry> target,
        HashSet<string> seen)
    {
        try
        {
            using var baseKey = root.OpenSubKey(subKeyPath);
            if (baseKey is null) return;

            foreach (var subName in baseKey.GetSubKeyNames())
            {
                try
                {
                    using var sub = baseKey.OpenSubKey(subName);
                    var name = WindowsFacts.RegistryText(sub?.GetValue("DisplayName"));
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!seen.Add(name)) continue;

                    target.Add(new BackupInstalledProgramEntry(
                        DisplayName: name,
                        DisplayVersion: WindowsFacts.RegistryText(sub?.GetValue("DisplayVersion")),
                        Publisher: WindowsFacts.RegistryText(sub?.GetValue("Publisher")),
                        InstallDate: sub?.GetValue("InstallDate")?.ToString()?.Trim()));
                }
                catch
                {
                    // Skip unreadable registry subkey.
                }
            }
        }
        catch
        {
            // Skip inaccessible hive.
        }
    }

    private static string BuildNetworkSummaryText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Fosheptic Pre-Format Network & DNS Summary");
        sb.AppendLine($"Exported: {DateTimeOffset.Now:O}");
        sb.AppendLine(new string('-', 72));

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback)
                    continue;

                sb.AppendLine($"Adapter: {ni.Name} ({ni.Description})");
                sb.AppendLine($"  Status: {ni.OperationalStatus} | Type: {ni.NetworkInterfaceType}");

                var props = ni.GetIPProperties();
                var addrs = props.UnicastAddresses
                    .Where(a => a.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                    .Select(a => a.Address.ToString());
                sb.AppendLine($"  IPs: {string.Join(", ", addrs)}");

                var dns = props.DnsAddresses.Select(d => d.ToString());
                sb.AppendLine($"  DNS: {string.Join(", ", dns)}");
                sb.AppendLine();
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"Network enumeration error: {ex.Message}");
        }

        return sb.ToString();
    }

    private static (bool Success, string StdOut, string StdErr) RunSystemTool(string exeName, string args, int timeoutMs)
    {
        var exePath = Path.Combine(Environment.SystemDirectory, exeName);
        if (!File.Exists(exePath))
            return (false, string.Empty, $"{exeName} not found.");

        try
        {
            var psi = new ProcessStartInfo(exePath, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ToolOutput.Oem,
                StandardErrorEncoding = ToolOutput.Oem,
                WorkingDirectory = Environment.SystemDirectory
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, string.Empty, UiText.Pick("Windows aracı başlatılamadı.", "Failed to start system utility."));

            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                return (false, string.Empty, "Timed out.");
            }
            return (proc.ExitCode == 0, stdout, stderr);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            return (false, string.Empty, ex.Message);
        }
    }
}
