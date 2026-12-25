using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Management;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.Analysis;

public sealed record BugCheckExplanation(
    uint Code,
    string HexCode,
    string Name,
    string SummaryEn,
    string SummaryTr,
    string LikelyCulprit);

public sealed record MinidumpSummary(
    string FilePath,
    string FileName,
    DateTimeOffset? DumpTimestampUtc,
    long SizeBytes,
    string Format,
    uint? ExceptionCode,
    string? SummaryEn,
    string? SummaryTr);

public sealed record CrashEventEntry(
    string Source,
    int EventId,
    DateTimeOffset TimeCreatedUtc,
    uint? BugCheckCode,
    string? FaultingApplication,
    string? FaultingModule,
    string SummaryEn,
    string SummaryTr);

public sealed record BsodDiagnosticsReport(
    IReadOnlyList<MinidumpSummary> Minidumps,
    IReadOnlyList<CrashEventEntry> CrashEvents,
    string OverallSummaryEn,
    string OverallSummaryTr);

public sealed record HardwareIdentitySummary(
    string CpuName,
    int CpuCores,
    int CpuLogicalProcessors,
    string GpuName,
    long? GpuVramBytes,
    long TotalRamBytes,
    string RamSpeedSummary,
    string BiosVendor,
    string BiosVersion,
    string BiosReleaseDate,
    bool? TpmPresent,
    bool? TpmEnabled,
    string TpmSpecVersion);

public sealed record ThirdPartyDriverInfo(
    string PublishedName,
    string OriginalName,
    string ProviderName,
    string ClassName,
    string DriverVersion,
    string SignerName);

public sealed record DriverExportResult(
    bool Success,
    string DestinationFolder,
    int ExportedCount,
    string Message);

public sealed record FileShredResult(
    bool Success,
    bool SsdWarningTriggered,
    bool IsSsdDetected,
    int PassesCompleted,
    long BytesOverwritten,
    string MessageEn,
    string MessageTr);

/// <param name="Signature">Windows' own verdict, as <see cref="FileTrust.Check"/> gives it.</param>
public sealed record FileVerificationResult(
    bool Exists,
    string FilePath,
    long FileSizeBytes,
    string Sha256Hex,
    string Signature,
    string? Signer);

public sealed partial class BsodAndHardwareDiagnostics
{
    private static readonly Dictionary<uint, (string Name, string En, string Tr, string Culprit)> KnownBugChecks = new()
    {
        [0x0000001E] = ("KMODE_EXCEPTION_NOT_HANDLED",
            "Kernel-mode driver or system component threw an unhandled exception.",
            "Çekirdek modu sürücüsü veya sistem bileşeni işlenmeyen bir hata üretti.",
            "Outdated driver or unstable overclock"),
        [0x0000003B] = ("SYSTEM_SERVICE_EXCEPTION",
            "An exception occurred while executing a system service routine (often GPU, antivirus, or overlay driver).",
            "Bir sistem hizmeti çalıştırılırken hata oluştu (genellikle GPU, antivirüs veya katman sürücüsü).",
            "GPU / audio / security driver"),
        [0x00000050] = ("PAGE_FAULT_IN_NONPAGED_AREA",
            "Invalid system memory was referenced; commonly caused by faulty RAM, driver bug, or NTFS corruption.",
            "Geçersiz sistem belleğine erişildi; genellikle arızalı RAM, sürücü hatası veya disk bozulmasından kaynaklanır.",
            "RAM / Driver / Disk"),
        [0x0000007E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED",
            "A system thread generated an exception that the error handler did not catch.",
            "Bir sistem iş parçacığı yakalanamayan bir özel durum oluşturdu.",
            "3rd-party kernel driver"),
        [0x0000009F] = ("DRIVER_POWER_STATE_FAILURE",
            "A driver failed to complete a sleep/hibernation/power transition in time.",
            "Bir sürücü uyku/hazırda bekletme/güç geçişini zamanında tamamlayamadı.",
            "Chipset / Wi-Fi / GPU power driver"),
        [0x000000D1] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL",
            "A kernel-mode driver attempted to access pageable memory at a high interrupt level.",
            "Bir çekirdek sürücüsü yüksek kesme seviyesinde disk belleğine alınabilir belleğe erişmeye çalıştı.",
            "Network, storage, or peripheral driver"),
        [0x000000EF] = ("CRITICAL_PROCESS_DIED",
            "A critical Windows system process terminated unexpectedly.",
            "Kritik bir Windows sistem işlemi beklenmedik şekilde sonlandı.",
            "Corrupted system files or storage drop"),
        [0x00000116] = ("VIDEO_TDR_FAILURE",
            "GPU driver failed to respond in time and Windows could not recover it (TDR).",
            "GPU sürücüsü zamanında yanıt vermedi ve Windows sürücüyü sıfırlayamadı (TDR).",
            "GPU driver / GPU stability / PSU"),
        [0x00000119] = ("VIDEO_SCHEDULER_INTERNAL_ERROR",
            "The Windows video scheduler detected a fatal violation.",
            "Windows video zamanlayıcısı kritik bir ihlal algıladı.",
            "GPU driver or DirectX subsystem"),
        [0x00000124] = ("WHEA_UNCORRECTABLE_ERROR",
            "A fatal hardware error was reported by the CPU, PCIe bus, or memory controller.",
            "İşlemci, PCIe veri yolu veya bellek denetleyicisi tarafından kritik bir donanım hatası bildirildi.",
            "CPU / Vcore / Overclock / Thermal / Hardware"),
        [0x00000133] = ("DPC_WATCHDOG_VIOLATION",
            "A Deferred Procedure Call (DPC) ran longer than allowed, freezing the kernel.",
            "Gecikmeli Yordam Çağrısı (DPC) izin verilen süreden uzun sürdü ve çekirdeği kilitledi.",
            "SSD/NVMe firmware, network, or GPU driver"),
        [0x00000139] = ("KERNEL_SECURITY_CHECK_FAILURE",
            "The kernel detected corruption of a critical data structure or stack cookie.",
            "Çekirdek kritik bir veri yapısında veya güvenlik çerezinde bozulma algıladı.",
            "Faulty driver or memory corruption"),
        [0x00000154] = ("UNEXPECTED_STORE_EXCEPTION",
            "The kernel memory store encountered an unexpected I/O error (often SSD/NVMe or pagefile).",
            "Çekirdek bellek deposu beklenmeyen bir G/Ç hatasıyla karşılaştı (genellikle SSD/NVMe veya disk belleği).",
            "SSD/NVMe drive or SATA/PCIe cable")
    };

    public static BugCheckExplanation ExplainBugCheck(uint code)
    {
        var hex = $"0x{code:X8}";
        if (KnownBugChecks.TryGetValue(code, out var info))
        {
            return new BugCheckExplanation(code, hex, info.Name, info.En, info.Tr, info.Culprit);
        }

        return new BugCheckExplanation(
            Code: code,
            HexCode: hex,
            Name: "UNKNOWN_BUGCHECK",
            SummaryEn: $"Windows stopped with BugCheck {hex}. Inspect recent driver updates or hardware changes.",
            SummaryTr: $"Windows {hex} hata koduyla durdu. Son sürücü güncellemelerini veya donanım değişikliklerini kontrol edin.",
            LikelyCulprit: "Kernel driver or hardware");
    }

    public static uint? ParseBugCheckCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var m = BugCheckHexRegex().Match(text);
        if (!m.Success)
            return null;

        return uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)
            ? code
            : null;
    }

    public static MinidumpSummary? ParseMinidumpHeader(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            var fi = new FileInfo(filePath);
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 32)
                return null;

            using var br = new BinaryReader(fs);
            var sigBytes = br.ReadBytes(4);
            var sig = System.Text.Encoding.ASCII.GetString(sigBytes);

            if (sig == "MDMP")
            {
                _ = br.ReadUInt32(); // Version + ImplementationVersion
                var numStreams = br.ReadUInt32();
                var streamDirRva = br.ReadUInt32();
                _ = br.ReadUInt32(); // CheckSum
                var timeDateStamp = br.ReadUInt32();

                DateTimeOffset? dumpTime = timeDateStamp > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(timeDateStamp)
                    : fi.CreationTimeUtc;

                uint? exceptionCode = null;
                if (streamDirRva > 0 && numStreams > 0 && numStreams <= 128 &&
                    streamDirRva + (numStreams * 12L) <= fs.Length)
                {
                    fs.Seek(streamDirRva, SeekOrigin.Begin);
                    for (var i = 0; i < numStreams; i++)
                    {
                        var streamType = br.ReadUInt32();
                        var dataSize = br.ReadUInt32();
                        var rva = br.ReadUInt32();

                        // ExceptionStream = 6; MINIDUMP_EXCEPTION_STREAM has ExceptionCode at offset +8
                        if (streamType == 6 && dataSize >= 12 && rva + 12 <= fs.Length)
                        {
                            var savedPos = fs.Position;
                            fs.Seek(rva + 8, SeekOrigin.Begin);
                            exceptionCode = br.ReadUInt32();
                            fs.Seek(savedPos, SeekOrigin.Begin);
                            break;
                        }
                    }
                }

                var explained = exceptionCode.HasValue ? ExplainBugCheck(exceptionCode.Value) : null;
                return new MinidumpSummary(
                    FilePath: filePath,
                    FileName: fi.Name,
                    DumpTimestampUtc: dumpTime,
                    SizeBytes: fi.Length,
                    Format: "MDMP",
                    ExceptionCode: exceptionCode,
                    SummaryEn: explained?.SummaryEn ?? "Windows minidump captured (no ExceptionStream code).",
                    SummaryTr: explained?.SummaryTr ?? "Windows mini döküm dosyası yakalandı (ExceptionStream kodu yok).");
            }

            if (sig == "PAGE")
            {
                return new MinidumpSummary(
                    FilePath: filePath,
                    FileName: fi.Name,
                    DumpTimestampUtc: fi.CreationTimeUtc,
                    SizeBytes: fi.Length,
                    Format: "PAGE_DUMP",
                    ExceptionCode: null,
                    SummaryEn: "Full/Kernel Windows memory dump detected.",
                    SummaryTr: "Tam/Çekirdek Windows bellek dökümü algılandı.");
            }

            return new MinidumpSummary(
                FilePath: filePath,
                FileName: fi.Name,
                DumpTimestampUtc: fi.CreationTimeUtc,
                SizeBytes: fi.Length,
                Format: "UNKNOWN",
                ExceptionCode: null,
                SummaryEn: "Unrecognized dump header.",
                SummaryTr: "Tanınmayan döküm dosya başlığı.");
        }
        catch
        {
            return null;
        }
    }

    public BsodDiagnosticsReport AnalyzeBsodAndCrashes(string? minidumpDir = null, int maxEvents = 30)
    {
        var dumpDir = string.IsNullOrWhiteSpace(minidumpDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump")
            : minidumpDir;

        var dumps = new List<MinidumpSummary>();
        if (Directory.Exists(dumpDir))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(dumpDir, "*.dmp", SearchOption.TopDirectoryOnly)
                             .OrderByDescending(File.GetLastWriteTimeUtc)
                             .Take(20))
                {
                    var parsed = ParseMinidumpHeader(file);
                    if (parsed is not null)
                        dumps.Add(parsed);
                }
            }
            catch
            {
                // Minidump folder may require elevation if locked.
            }
        }

        var events = QueryCrashEvents(maxEvents);

        var enSummary = dumps.Count == 0 && events.Count == 0
            ? "No BSOD minidumps or recent critical crash events found."
            : $"Found {dumps.Count} minidump(s) and {events.Count} crash/power-loss event(s).";

        var trSummary = dumps.Count == 0 && events.Count == 0
            ? "BSOD mini dökümü veya kritik çökme olayı bulunamadı."
            : $"{dumps.Count} mini döküm ve {events.Count} çökme/güç kaybı olayı bulundu.";

        return new BsodDiagnosticsReport(dumps, events, enSummary, trSummary);
    }

    public static CrashEventEntry ClassifyCrashEvent(int eventId, string source, DateTimeOffset timeCreatedUtc, string message, IReadOnlyList<string>? values = null)
    {
        // The values are the same in every language, while the message is translated and sometimes missing.
        if (eventId == 41 && values is { Count: > 0 } && uint.TryParse(values[0], out var stop) && stop != 0 && ExplainBugCheck(stop) is { } blue)
        {
            return new CrashEventEntry(source, eventId, timeCreatedUtc, stop, null, null,
                $"BSOD {blue.HexCode} ({blue.Name}): {blue.SummaryEn}",
                $"Mavi Ekran {blue.HexCode} ({blue.Name}): {blue.SummaryTr}");
        }

        if (eventId == 1001)
        {
            var code = ParseBugCheckCode(message) ?? ParseBugCheckCode(values is { Count: > 0 } ? values[0] : null);
            var explained = code.HasValue ? ExplainBugCheck(code.Value) : null;
            return new CrashEventEntry(
                Source: source,
                EventId: eventId,
                TimeCreatedUtc: timeCreatedUtc,
                BugCheckCode: code,
                FaultingApplication: null,
                FaultingModule: null,
                SummaryEn: explained is not null
                    ? $"BSOD {explained.HexCode} ({explained.Name}): {explained.SummaryEn}"
                    : "Windows BugCheck (Event 1001) recorded.",
                SummaryTr: explained is not null
                    ? $"Mavi Ekran {explained.HexCode} ({explained.Name}): {explained.SummaryTr}"
                    : "Windows BugCheck (Olay 1001) kaydedildi.");
        }

        if (eventId == 41)
        {
            return new CrashEventEntry(
                Source: source,
                EventId: eventId,
                TimeCreatedUtc: timeCreatedUtc,
                BugCheckCode: null,
                FaultingApplication: null,
                FaultingModule: null,
                SummaryEn: "Kernel-Power 41: System rebooted without cleanly shutting down (power loss, PSU drop, thermal shutdown, or hard reset).",
                SummaryTr: "Kernel-Power 41: Sistem düzgün kapatılmadan yeniden başlatıldı (güç kesintisi, PSU sorunu, aşırı ısınma veya zorla kapatma).");
        }

        // Application Error 1000
        var appMatch = FaultingAppRegex().Match(message ?? string.Empty);
        var modMatch = FaultingModRegex().Match(message ?? string.Empty);
        var appName = values is { Count: >= 4 } ? values[0] : appMatch.Success ? appMatch.Groups[1].Value.Trim() : null;
        var modName = values is { Count: >= 4 } ? values[3] : modMatch.Success ? modMatch.Groups[1].Value.Trim() : null;

        return new CrashEventEntry(
            Source: source,
            EventId: eventId,
            TimeCreatedUtc: timeCreatedUtc,
            BugCheckCode: null,
            FaultingApplication: appName,
            FaultingModule: modName,
            SummaryEn: $"{appName ?? "An unknown program"} crashed (module: {modName ?? "unknown"}).",
            SummaryTr: $"{appName ?? "Bilinmeyen bir program"} çöktü (modül: {modName ?? "bilinmiyor"}).");
    }

    private static List<CrashEventEntry> QueryCrashEvents(int maxEvents)
    {
        var list = new List<CrashEventEntry>();
        if (!OperatingSystem.IsWindows())
            return list;

        TryReadEventLog(list, "System", "*[System[(EventID=1001 and Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting']) or (EventID=41 and Provider[@Name='Microsoft-Windows-Kernel-Power'])]]", maxEvents);
        TryReadEventLog(list, "Application", "*[System[EventID=1000 and Provider[@Name='Application Error']]]", maxEvents);

        return list
            .OrderByDescending(e => e.TimeCreatedUtc)
            .Take(maxEvents)
            .ToList();
    }

    private static void TryReadEventLog(List<CrashEventEntry> target, string logName, string xpathQuery, int limit)
    {
        try
        {
            var query = new EventLogQuery(logName, PathType.LogName, xpathQuery)
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(query);
            for (var i = 0; i < limit; i++)
            {
                using var evt = reader.ReadEvent();
                if (evt is null) break;

                var msg = string.Empty;
                try { msg = evt.FormatDescription() ?? string.Empty; } catch { }

                var time = evt.TimeCreated.HasValue
                    ? new DateTimeOffset(evt.TimeCreated.Value.ToUniversalTime(), TimeSpan.Zero)
                    : DateTimeOffset.UtcNow;

                var values = new List<string>();
                try { values.AddRange(evt.Properties.Select(p => p.Value?.ToString() ?? string.Empty)); } catch (EventLogException) { }

                target.Add(ClassifyCrashEvent(evt.Id, evt.ProviderName ?? logName, time, msg, values));
            }
        }
        catch
        {
            // Event log may be inaccessible or empty.
        }
    }

    public HardwareIdentitySummary GetHardwareIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new HardwareIdentitySummary("Unknown", 0, 0, "Unknown", null, 0, "Unknown", "Unknown", "Unknown", "Unknown", null, null, "Unknown");
        }

        var cpuName = "Unknown";
        var cores = 0;
        var logical = Environment.ProcessorCount;
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject obj in s.Get())
            {
                cpuName = obj["Name"]?.ToString()?.Trim() ?? cpuName;
                cores += Convert.ToInt32(obj["NumberOfCores"] ?? 0, CultureInfo.InvariantCulture);
                logical = Convert.ToInt32(obj["NumberOfLogicalProcessors"] ?? logical, CultureInfo.InvariantCulture);
            }
        }
        catch { }

        var gpuName = "Unknown";
        long? gpuVram = null;
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
            foreach (ManagementObject obj in s.Get())
            {
                gpuName = obj["Name"]?.ToString()?.Trim() ?? gpuName;
                if (obj["AdapterRAM"] is not null)
                    gpuVram = Convert.ToInt64(obj["AdapterRAM"], CultureInfo.InvariantCulture);
                break;
            }
        }
        catch { }

        long totalRam = 0;
        var speeds = new List<int>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Capacity, Speed FROM Win32_PhysicalMemory");
            foreach (ManagementObject obj in s.Get())
            {
                if (obj["Capacity"] is not null)
                    totalRam += Convert.ToInt64(obj["Capacity"], CultureInfo.InvariantCulture);
                if (obj["Speed"] is not null)
                    speeds.Add(Convert.ToInt32(obj["Speed"], CultureInfo.InvariantCulture));
            }
        }
        catch { }

        // Windows reports the card's memory in a 32 bit field that stops at 4 GB; the driver writes the real size here.
        gpuVram = ReadGpuMemory(gpuName) ?? gpuVram;

        var ramSpeedSummary = speeds.Count > 0 ? $"{speeds[0]} MT/s ({speeds.Count} DIMM)" : "Unknown";

        var biosVendor = "Unknown";
        var biosVersion = "Unknown";
        var biosDate = "Unknown";
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
            foreach (ManagementObject obj in s.Get())
            {
                biosVendor = obj["Manufacturer"]?.ToString()?.Trim() ?? biosVendor;
                biosVersion = obj["SMBIOSBIOSVersion"]?.ToString()?.Trim() ?? biosVersion;
                biosDate = FormatBiosDate(obj["ReleaseDate"]?.ToString()) ?? biosDate;
                break;
            }
        }
        catch { }

        bool? tpmPresent = null;
        bool? tpmEnabled = null;
        var tpmSpec = "Unknown";
        try
        {
            using var s = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftTpm", "SELECT IsActivated_InitialValue, IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm");
            foreach (ManagementObject obj in s.Get())
            {
                tpmPresent = true;
                tpmEnabled = obj["IsEnabled_InitialValue"] as bool?;
                tpmSpec = obj["SpecVersion"]?.ToString()?.Trim() ?? tpmSpec;
                break;
            }
            tpmPresent ??= false;
        }
        catch
        {
            // Requires admin on some Windows builds.
        }

        return new HardwareIdentitySummary(
            cpuName, cores, logical,
            gpuName, gpuVram,
            totalRam, ramSpeedSummary,
            biosVendor, biosVersion, biosDate,
            tpmPresent, tpmEnabled, tpmSpec);
    }

    private static long? ReadGpuMemory(string gpuName)
    {
        try
        {
            using var adapters = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in adapters?.GetSubKeyNames() ?? [])
            {
                if (!int.TryParse(name, out _)) continue;
                using var key = adapters!.OpenSubKey(name);
                if (key?.GetValue("DriverDesc") as string == gpuName && key.GetValue("HardwareInformation.qwMemorySize") is long and > 0 and var bytes)
                    return bytes;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            // The smaller number from WMI is still shown.
        }
        return null;
    }

    /// <summary>Turns WMI's "20230202000000.000000+000" into "2023-02-02".</summary>
    internal static string? FormatBiosDate(string? wmi) =>
        wmi is { Length: >= 8 } && DateOnly.TryParseExact(wmi[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;

    public static IReadOnlyList<ThirdPartyDriverInfo> ParsePnpUtilEnumDrivers(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var list = new List<ThirdPartyDriverInfo>();
        var blocks = output.Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            string? published = null, original = null, provider = null, className = null, version = null, signer = null;
            var values = new List<string>();
            foreach (var rawLine in block.Split('\n'))
            {
                var idx = rawLine.IndexOf(':');
                if (idx <= 0) continue;
                var key = rawLine[..idx].Trim().ToLowerInvariant();
                var val = rawLine[(idx + 1)..].Trim();
                values.Add(val);

                if (key.Contains("published name")) published = val;
                else if (key.Contains("original name")) original = val;
                else if (key.Contains("provider name")) provider = val;
                else if (key.Contains("class name")) className = val;
                else if (key.Contains("driver version")) version = val;
                else if (key.Contains("signer name")) signer = val;
            }

            // On a translated Windows the labels are translated too, but the order of the lines stays the same.
            if (published is null)
            {
                var first = values.FindIndex(v => v.StartsWith("oem", StringComparison.OrdinalIgnoreCase) && v.EndsWith(".inf", StringComparison.OrdinalIgnoreCase));
                if (first >= 0 && values.Count - first >= 6)
                {
                    published = values[first];
                    original = values[first + 1];
                    provider = values[first + 2];
                    className = values[first + 3];
                    version = values[^2];
                    signer = values[^1];
                }
            }

            if (!string.IsNullOrWhiteSpace(published))
            {
                list.Add(new ThirdPartyDriverInfo(
                    published,
                    original ?? string.Empty,
                    provider ?? string.Empty,
                    className ?? string.Empty,
                    version ?? string.Empty,
                    signer ?? string.Empty));
            }
        }
        return list;
    }

    public IReadOnlyList<ThirdPartyDriverInfo> GetThirdPartyDrivers()
    {
        var (ok, output, _) = RunSystemTool("pnputil.exe", "/enum-drivers", 8000);
        return ok ? ParsePnpUtilEnumDrivers(output) : [];
    }

    public DriverExportResult ExportThirdPartyDrivers(string destinationFolder)
    {
        if (string.IsNullOrWhiteSpace(destinationFolder))
            return new DriverExportResult(false, string.Empty, 0, "Destination folder cannot be empty.");

        if (PerformanceOptimizer.IsProtectedSystemPath(destinationFolder))
            return new DriverExportResult(false, destinationFolder, 0, "Cannot export drivers into a protected Windows system folder.");

        try
        {
            Directory.CreateDirectory(destinationFolder);
        }
        catch (Exception ex)
        {
            return new DriverExportResult(false, destinationFolder, 0, $"Failed to create destination folder: {ex.Message}");
        }

        var (ok, output, err) = RunSystemTool("pnputil.exe", $"/export-driver * \"{destinationFolder.TrimEnd('\\')}\"", 60000);
        var exportedCount = 0;
        try
        {
            exportedCount = Directory.EnumerateFiles(destinationFolder, "*.inf", SearchOption.AllDirectories).Count();
        }
        catch { }

        return ok
            ? new DriverExportResult(true, destinationFolder, exportedCount, $"Exported {exportedCount} third-party driver package(s).")
            : new DriverExportResult(false, destinationFolder, exportedCount,
                string.IsNullOrWhiteSpace(err) ? (string.IsNullOrWhiteSpace(output) ? "pnputil /export-driver failed (admin may be required)." : output.Trim()) : err.Trim());
    }

    public static FileShredResult ShredFile(string filePath, bool confirmSsdOverride = false, bool? isSsdDriveOverride = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new FileShredResult(false, false, false, 0, 0,
                UiText.Pick("Dosya bulunamadı.", "Target file does not exist."),
                "Hedef dosya bulunamadı.");
        }

        var fullPath = Path.GetFullPath(filePath);
        if (PerformanceOptimizer.IsProtectedSystemPath(fullPath) ||
            fullPath.Contains(@"\Program Files", StringComparison.OrdinalIgnoreCase))
        {
            return new FileShredResult(false, false, false, 0, 0,
                "Refused: cannot shred protected Windows or Program Files paths.",
                "Reddedildi: korumalı Windows veya Program Files yolları kalıcı olarak silinemez.");
        }

        var isSsd = isSsdDriveOverride ?? IsPathOnSsd(fullPath);
        if (isSsd && !confirmSsdOverride)
        {
            return new FileShredResult(
                Success: false,
                SsdWarningTriggered: true,
                IsSsdDetected: true,
                PassesCompleted: 0,
                BytesOverwritten: 0,
                MessageEn: "SSD detected: Due to wear-leveling and TRIM, 3-pass overwriting cannot guarantee physical erasure of a single file on flash storage. Confirm override to proceed anyway.",
                MessageTr: "SSD algılandı: Aşınma dengeleme (wear-leveling) ve TRIM nedeniyle 3 geçişli üzerine yazma tek bir dosyanın fiziksel olarak silinmesini garanti edemez. Yine de devam etmek için onayı etkinleştirin.");
        }

        try
        {
            var fi = new FileInfo(fullPath);
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return new FileShredResult(false, false, isSsd, 0, 0,
                    "Refused: target is a symbolic link / reparse point.",
                    "Reddedildi: hedef bir sembolik bağlantı.");
            }

            fi.IsReadOnly = false;
            var length = fi.Length;
            const int bufferSize = 65536;
            var buffer = new byte[bufferSize];

            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                for (var pass = 1; pass <= 3; pass++)
                {
                    fs.Seek(0, SeekOrigin.Begin);
                    long remaining = length;
                    while (remaining > 0)
                    {
                        var chunk = (int)Math.Min(buffer.Length, remaining);
                        if (pass == 1)
                            Array.Fill(buffer, (byte)0x00, 0, chunk);
                        else if (pass == 2)
                            Array.Fill(buffer, (byte)0xFF, 0, chunk);
                        else
                            RandomNumberGenerator.Fill(buffer.AsSpan(0, chunk));

                        fs.Write(buffer, 0, chunk);
                        remaining -= chunk;
                    }
                    fs.Flush(flushToDisk: true);
                }

                fs.SetLength(0);
                fs.Flush(flushToDisk: true);
            }

            var dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
            var tempName = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            File.Move(fullPath, tempName);
            File.Delete(tempName);

            return new FileShredResult(
                Success: true,
                SsdWarningTriggered: isSsd,
                IsSsdDetected: isSsd,
                PassesCompleted: 3,
                BytesOverwritten: length,
                MessageEn: $"Securely shredded {Path.GetFileName(fullPath)} (3 passes, {length} bytes).",
                MessageTr: $"{Path.GetFileName(fullPath)} güvenli şekilde yok edildi (3 geçiş, {length} bayt).");
        }
        catch (Exception ex)
        {
            return new FileShredResult(false, false, isSsd, 0, 0,
                $"Shred failed: {ex.Message}",
                $"Dosya yok etme başarısız: {ex.Message}");
        }
    }

    public static FileVerificationResult VerifyFileHashAndSignature(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new FileVerificationResult(false, filePath ?? string.Empty, 0, string.Empty, "unavailable", null);

        var fullPath = Path.GetFullPath(filePath);
        long size;
        string sha256;
        using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            size = fs.Length;
            sha256 = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }

        // A certificate inside the file proves nothing by itself; Windows checks that the content still matches it.
        var (signature, signer) = FileTrust.CheckDetailed(fullPath);
        return new FileVerificationResult(true, fullPath, size, sha256, signature, signer);
    }

    internal static string DescribeSignature(FileVerificationResult result) => result.Signature switch
    {
        "trusted-offline" => UiText.Pick("geçerli", "valid") + (result.Signer is null ? string.Empty : $" ({result.Signer})"),
        "digest-mismatch" => UiText.Pick("GEÇERSİZ, dosya imzalandıktan sonra değiştirilmiş", "NOT VALID, the file was changed after it was signed"),
        "untrusted-offline" => UiText.Pick("var ama güvenilir değil", "present but not trusted") + (result.Signer is null ? string.Empty : $" ({result.Signer})"),
        "unsigned" => UiText.Pick("yok", "none"),
        _ => UiText.Pick("bu dosya türünde imza olmaz", "this type of file has no signature")
    };

    private static bool IsPathOnSsd(string fullPath)
    {
        try
        {
            var disks = SmartDiskMonitor.QueryDisks();
            if (disks.Count == 1)
                return string.Equals(disks[0].MediaType, "SSD", StringComparison.OrdinalIgnoreCase);

            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root) &&
                root.StartsWith(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:", StringComparison.OrdinalIgnoreCase))
            {
                return disks.Any(d => string.Equals(d.MediaType, "SSD", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch { }
        return false;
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

    [GeneratedRegex(@"0x([0-9a-fA-F]{1,8})", RegexOptions.CultureInvariant)]
    private static partial Regex BugCheckHexRegex();

    [GeneratedRegex(@"Faulting application name:\s*([^,\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FaultingAppRegex();

    [GeneratedRegex(@"Faulting module name:\s*([^,\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FaultingModRegex();
}
