using System.Globalization;
using System.IO;
using System.Management;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

public enum SmartCareSeverity
{
    Good,
    Warning,
    Attention
}

public sealed record SmartCareItem(
    string Id,
    string Title,
    SmartCareSeverity Severity,
    string CurrentValue,
    string Recommendation,
    long? ReclaimableBytes = null);

public sealed record SmartCareReport(
    int HealthScore,
    string Summary,
    IReadOnlyList<SmartCareItem> Items);

public sealed record SmartCareFixResult(
    bool Success,
    long FreedDiskBytes,
    int DeletedTempFiles,
    long FreedRamBytes,
    double RamPercentBefore,
    double RamPercentAfter,
    string Summary);

public sealed record ThermalAlert(
    DateTimeOffset TimestampUtc,
    string SensorName,
    double TemperatureC,
    double ThresholdC,
    string Message);

public sealed record ThermalSessionSummary(
    double? CpuMinC,
    double? CpuAvgC,
    double? CpuMaxC,
    double? GpuMinC,
    double? GpuAvgC,
    double? GpuMaxC,
    int SampleCount,
    int AlertsTriggered);

public sealed class ThermalMonitor
{
    public const double DefaultThresholdCelsius = 85.0;
    public const int DefaultCooldownMinutes = 5;

    private readonly object _sync = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<double> _cpuSamples = [];
    private readonly List<double> _gpuSamples = [];
    private DateTimeOffset _lastAlertUtc = DateTimeOffset.MinValue;
    private int _sampleCount;
    private int _alertsTriggered;

    public double ThresholdCelsius { get; set; }
    public int CooldownMinutes { get; set; }

    public ThermalMonitor(
        double thresholdCelsius = DefaultThresholdCelsius,
        int cooldownMinutes = DefaultCooldownMinutes,
        Func<DateTimeOffset>? clock = null)
    {
        ThresholdCelsius = thresholdCelsius > 0 ? thresholdCelsius : DefaultThresholdCelsius;
        CooldownMinutes = cooldownMinutes >= 0 ? cooldownMinutes : DefaultCooldownMinutes;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public ThermalAlert? RecordReading(double? cpuTempC, double? gpuTempC, DateTimeOffset? timestampUtc = null)
    {
        var now = timestampUtc ?? _clock();

        lock (_sync)
        {
            if (cpuTempC is > 0 and < 150)
                _cpuSamples.Add(cpuTempC.Value);
            if (gpuTempC is > 0 and < 150)
                _gpuSamples.Add(gpuTempC.Value);

            if (cpuTempC.HasValue || gpuTempC.HasValue)
                _sampleCount++;

            string? hotSensor = null;
            double hotTemp = 0;

            if (cpuTempC is >= 0 && cpuTempC.Value >= ThresholdCelsius)
            {
                hotSensor = "CPU";
                hotTemp = cpuTempC.Value;
            }
            if (gpuTempC is >= 0 && gpuTempC.Value >= ThresholdCelsius && gpuTempC.Value > hotTemp)
            {
                hotSensor = "GPU";
                hotTemp = gpuTempC.Value;
            }

            if (hotSensor is null)
                return null;

            var cooldown = TimeSpan.FromMinutes(CooldownMinutes);
            if (_lastAlertUtc != DateTimeOffset.MinValue && (now - _lastAlertUtc) < cooldown)
                return null;

            _lastAlertUtc = now;
            _alertsTriggered++;
            var rounded = Math.Round(hotTemp, 1);
            return new ThermalAlert(
                TimestampUtc: now,
                SensorName: hotSensor,
                TemperatureC: rounded,
                ThresholdC: ThresholdCelsius,
                Message: $"{hotSensor} temperature reached {rounded.ToString("0.0", CultureInfo.InvariantCulture)} °C (threshold {ThresholdCelsius.ToString("0.0", CultureInfo.InvariantCulture)} °C).");
        }
    }

    public ThermalSessionSummary GetSessionSummary()
    {
        lock (_sync)
        {
            return new ThermalSessionSummary(
                CpuMinC: _cpuSamples.Count > 0 ? Math.Round(_cpuSamples.Min(), 1) : null,
                CpuAvgC: _cpuSamples.Count > 0 ? Math.Round(_cpuSamples.Average(), 1) : null,
                CpuMaxC: _cpuSamples.Count > 0 ? Math.Round(_cpuSamples.Max(), 1) : null,
                GpuMinC: _gpuSamples.Count > 0 ? Math.Round(_gpuSamples.Min(), 1) : null,
                GpuAvgC: _gpuSamples.Count > 0 ? Math.Round(_gpuSamples.Average(), 1) : null,
                GpuMaxC: _gpuSamples.Count > 0 ? Math.Round(_gpuSamples.Max(), 1) : null,
                SampleCount: _sampleCount,
                AlertsTriggered: _alertsTriggered);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _cpuSamples.Clear();
            _gpuSamples.Clear();
            _lastAlertUtc = DateTimeOffset.MinValue;
            _sampleCount = 0;
            _alertsTriggered = 0;
        }
    }

    public static (double? CpuTempC, double? GpuTempC) TryReadSystemTemperatures()
    {
        if (!OperatingSystem.IsWindows())
            return (null, null);

        double? cpuTemp = null;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["CurrentTemperature"] is null) continue;
                var raw = Convert.ToDouble(obj["CurrentTemperature"], CultureInfo.InvariantCulture);
                var celsius = Math.Round((raw - 2732.0) / 10.0, 1);
                if (celsius is > 0 and < 140)
                {
                    cpuTemp = cpuTemp.HasValue ? Math.Max(cpuTemp.Value, celsius) : celsius;
                }
            }
        }
        catch
        {
            // ACPI thermal zone requires admin on some hardware.
        }

        return (cpuTemp, null);
    }
}

public sealed class SmartCareAndThermalService
{
    // The same rules as "Clean my PC": files in use, recent files and the user's exclusions are left alone.
    private static readonly CleanGroupKind[] CleanedGroups = [CleanGroupKind.TemporaryFiles, CleanGroupKind.WindowsUpdate];

    private readonly BootAndDiskBenchmarkService _bootService = new();
    private readonly GuidedCleanService _cleaner;

    private readonly Func<bool, CancellationToken, Task<RamCleanResult>> _cleanRam;

    internal SmartCareAndThermalService(
        GuidedCleanService? cleaner = null,
        Func<bool, CancellationToken, Task<RamCleanResult>>? cleanRam = null)
    {
        _cleaner = cleaner ?? new GuidedCleanService();
        _cleanRam = cleanRam ?? (async (trimIdle, ct) =>
        {
            using var optimizer = new AutoOptimizerService();
            return await optimizer.CleanRamNowAsync(trimIdle, ct).ConfigureAwait(false);
        });
    }

    internal Task<SmartCareReport> RunSmartCareAuditAsync(IReadOnlyList<string>? exclusions = null, CancellationToken ct = default) =>
        Task.Run(() => RunSmartCareAuditCore(exclusions, ct), ct);

    internal async Task<SmartCareFixResult> RunSmartCareFixAsync(IReadOnlyList<string>? exclusions = null, bool trimIdleProcesses = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var clean = await Task.Run(() => _cleaner.Clean(CleanedGroups, protectGameShaderCaches: true, exclusions ?? [], progress: null, ct), ct).ConfigureAwait(false);

        var ram = await _cleanRam(trimIdleProcesses, ct).ConfigureAwait(false);

        var disk = ShellHelpers.FormatBytes(clean.FreedBytes);
        var summary = UiText.Pick(
            $"Diskte {disk} açıldı ({UiText.Count(clean.DeletedFiles)} dosya silindi).",
            $"Freed {disk} on disk ({UiText.Count(clean.DeletedFiles)} files deleted).");
        if (clean.SkippedFiles > 0)
            summary += " " + UiText.Pick(
                $"{UiText.Count(clean.SkippedFiles)} dosya kullanımda olduğu ya da yeni olduğu için bırakıldı.",
                $"{UiText.Count(clean.SkippedFiles)} files were left because they are in use or recent.");
        summary += " " + ram.Summary + " " + UiText.Pick("Açılışta çalışan programlar değiştirilmedi.", "Startup programs were not changed.");
        return new SmartCareFixResult(
            Success: ram.Success,
            FreedDiskBytes: clean.FreedBytes,
            DeletedTempFiles: clean.DeletedFiles,
            FreedRamBytes: ram.FreedBytes,
            RamPercentBefore: ram.RamPercentBefore,
            RamPercentAfter: ram.RamPercentAfter,
            Summary: summary);
    }

    public static int ComputeHealthScore(
        long reclaimableBytes,
        double ramUsedPercent,
        int? bootDurationMs,
        int startupEntryCount)
    {
        var score = 100;

        if (reclaimableBytes >= 2L * 1024 * 1024 * 1024) score -= 20;
        else if (reclaimableBytes >= 512L * 1024 * 1024) score -= 10;

        if (ramUsedPercent >= 90.0) score -= 25;
        else if (ramUsedPercent >= 80.0) score -= 12;

        if (bootDurationMs is >= 60000) score -= 15;
        else if (bootDurationMs is >= 35000) score -= 8;

        if (startupEntryCount >= 15) score -= 12;
        else if (startupEntryCount >= 8) score -= 5;

        return Math.Clamp(score, 0, 100);
    }

    private SmartCareReport RunSmartCareAuditCore(IReadOnlyList<string>? exclusions, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        const long mb = 1024L * 1024;
        var reclaimable = _cleaner.Preview(protectGameShaderCaches: true, exclusions ?? [], ct)
            .Where(g => CleanedGroups.Contains(g.Kind))
            .Sum(g => g.Bytes);
        var diskText = ShellHelpers.FormatBytes(reclaimable);
        var (ramPct, _, _) = AutoOptimizerService.ReadMemoryStatus();
        var boot = _bootService.AnalyzeBootPerformance();
        var bootText = boot.BootDurationMs is { } ms
            ? UiText.Pick($"{(ms / 1000.0).ToString("0.0", UiText.Numbers)} sn", $"{(ms / 1000.0).ToString("0.0", UiText.Numbers)} s")
            : UiText.Pick("Bilinmiyor", "Unknown");
        var startupCount = StartupManager.ListEntries().Count(e => e.Enabled);

        var items = new List<SmartCareItem>
        {
            new("reclaimable-cache",
                UiText.Pick("Geçici ve güncelleme dosyaları", "Temporary and update files"),
                reclaimable >= 1024 * mb ? SmartCareSeverity.Attention : reclaimable >= 256 * mb ? SmartCareSeverity.Warning : SmartCareSeverity.Good,
                diskText,
                reclaimable >= 256 * mb
                    ? UiText.Pick("Tek tıkla temizlenebilir.", "Can be cleaned with one click.")
                    : UiText.Pick("Temizlemeye değer bir şey yok.", "Nothing worth cleaning."),
                reclaimable),
            new("ram-usage",
                UiText.Pick("Bellek kullanımı", "Memory use"),
                ramPct >= 85 ? SmartCareSeverity.Attention : ramPct >= 75 ? SmartCareSeverity.Warning : SmartCareSeverity.Good,
                $"{ramPct:0}%",
                ramPct >= 75
                    ? UiText.Pick("Bellek dolmaya yakın. Kullanmadığınız programları kapatın.", "Memory is nearly full. Close programs you are not using.")
                    : UiText.Pick("Yeterli boş bellek var.", "There is enough free memory.")),
            new("boot-duration",
                UiText.Pick("Son açılış süresi", "Last boot time"),
                boot.BootDurationMs is >= 45000 ? SmartCareSeverity.Warning : SmartCareSeverity.Good,
                bootText,
                boot.SlowStartupApps.Count > 0
                    ? UiText.Pick($"{boot.SlowStartupApps.Count} program açılışı yavaşlatıyor.", $"{boot.SlowStartupApps.Count} programs slow down the start.")
                    : boot.BootDurationMs is null
                        ? UiText.Pick("Windows bu bilgisayarın açılış süresini kaydetmemiş.", "Windows has not recorded how long this PC takes to start.")
                        : UiText.Pick("Açılış normal görünüyor.", "The start looks normal.")),
            new("startup-snapshot",
                UiText.Pick("Windows ile açılan programlar", "Programs that start with Windows"),
                startupCount >= 12 ? SmartCareSeverity.Warning : SmartCareSeverity.Good,
                startupCount.ToString(CultureInfo.CurrentCulture),
                startupCount >= 12
                    ? UiText.Pick("Gereksiz olanları Başlangıç Yöneticisi'nden kapatın.", "Turn off the ones you do not need in Startup Manager.")
                    : UiText.Pick("Makul bir sayı.", "A reasonable number."))
        };

        var score = ComputeHealthScore(reclaimable, ramPct, boot.BootDurationMs, startupCount);
        var known = boot.BootDurationMs is not null;
        var summary = UiText.Pick(
            $"{diskText} temizlenebilir · RAM %{ramPct:0} dolu{(known ? $" · açılış {bootText}" : "")} · Windows ile {startupCount} program açılıyor.",
            $"{diskText} can be cleaned · RAM {ramPct:0}% used{(known ? $" · boot {bootText}" : "")} · {startupCount} programs start with Windows.");
        return new SmartCareReport(score, summary, items);
    }
}
