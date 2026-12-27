using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal enum FanControlMode
{
    Auto,
    Manual,
    CustomCurve
}

internal sealed record FanCurvePoint(int TempC, int SpeedPercent);

internal sealed record FanControlProfile(
    FanControlMode PreferredMode,
    int ManualSpeedPercent,
    bool ApplyOnStartup,
    IReadOnlyList<FanCurvePoint> CurvePoints);

internal sealed record GpuFanTelemetry(
    bool Supported,
    string GpuName,
    int FanCount,
    int? CurrentSpeedPercent,
    int? CurrentRpm,
    int? GpuTempC,
    int MinSpeedPercent,
    int MaxSpeedPercent,
    bool IsManualPolicy,
    FanControlMode ActiveMode,
    int TargetSpeedPercent,
    string StatusNote);

internal sealed record FanControlResult(bool Success, string Message);

internal sealed class GpuFanControlService : IDisposable
{
    private const int DefaultMinSpeed = 30;
    private const int DefaultMaxSpeed = 100;
    private const int EmergencyTempC = 88;
    private const int EmergencyReleaseC = 5;
    private const int CurveHysteresisC = 2;
    private const uint NvmlTemperatureGpu = 0;
    private const uint NvmlPolicyAuto = 0;
    private const uint NvmlPolicyManual = 1;

    private static readonly TimeSpan CurveTickInterval = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions ProfileJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly object _sync = new();
    private readonly EventHandler _processExitHandler;
    private readonly string _profilePath;
    private readonly string _markerPath;
    private readonly PowerModeChangedEventHandler _powerModeHandler;
    private static readonly List<WeakReference<GpuFanControlService>> Instances = [];
    private bool _emergencyActive;
    private int _manualSpeedPercent;

    private IntPtr _nvmlHandle;
    private bool _nvmlInitialized;
    private bool _hasModifiedFanPolicy;
    private bool _disposed;

    private NvmlNoArgFn? _nvmlInit;
    private NvmlNoArgFn? _nvmlShutdown;
    private NvmlGetCountFn? _nvmlGetCount;
    private NvmlGetHandleFn? _nvmlGetHandle;
    private NvmlGetNameFn? _nvmlGetName;
    private NvmlGetTempFn? _nvmlGetTemp;
    private NvmlGetNumFansFn? _nvmlGetNumFans;
    private NvmlGetMinMaxFanSpeedFn? _nvmlGetMinMaxFanSpeed;
    private NvmlGetFanSpeedV2Fn? _nvmlGetFanSpeedV2;
    private NvmlGetFanSpeedFn? _nvmlGetFanSpeed;
    private NvmlGetFanSpeedRpmFn? _nvmlGetFanSpeedRpm;
    private NvmlGetFanPolicyFn? _nvmlGetFanPolicy;
    private NvmlSetFanPolicyFn? _nvmlSetFanPolicy;
    private NvmlSetFanSpeedV2Fn? _nvmlSetFanSpeedV2;
    private NvmlSetDefaultFanSpeedV2Fn? _nvmlSetDefaultFanSpeedV2;

    private FanControlMode _activeMode = FanControlMode.Auto;
    private int _targetSpeedPercent;
    private IReadOnlyList<FanCurvePoint> _currentCurve = GetPresetCurve("balanced");
    private FanControlProfile _currentProfile = CreateDefaultProfile();
    private double _lastCurveAppliedTempC = double.NaN;
    private int _lastCurveAppliedSpeed = -1;

    private CancellationTokenSource? _curveCts;
    private Task? _curveTask;

    internal GpuFanControlService() : this(null) { }

    internal GpuFanControlService(string? profilePath)
    {
        _profilePath = string.IsNullOrWhiteSpace(profilePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "fan-control.json")
            : profilePath;

        _markerPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_profilePath))!, "fan-override.flag");

        _currentProfile = LoadProfileFromDisk();
        _currentCurve = _currentProfile.CurvePoints;

        var weakSelf = new WeakReference<GpuFanControlService>(this);
        _processExitHandler = (_, _) =>
        {
            if (weakSelf.TryGetTarget(out var svc))
                svc.RestoreAuto();
        };
        AppDomain.CurrentDomain.ProcessExit += _processExitHandler;

        // Drivers often drop a manual fan policy during sleep.
        _powerModeHandler = (_, e) =>
        {
            if (e.Mode == PowerModes.Resume && weakSelf.TryGetTarget(out var svc))
                svc.ReapplyOnNextTick();
        };
        if (OperatingSystem.IsWindows())
            SystemEvents.PowerModeChanged += _powerModeHandler;

        lock (Instances)
        {
            Instances.RemoveAll(w => !w.TryGetTarget(out _));
            Instances.Add(weakSelf);
        }
    }

    /// <summary>For fatal error paths: gives every overridden fan back to the driver.</summary>
    internal static void RestoreAllOverrides()
    {
        WeakReference<GpuFanControlService>[] all;
        lock (Instances) all = [.. Instances];
        foreach (var weak in all)
        {
            try
            {
                if (weak.TryGetTarget(out var svc))
                    svc.RestoreAuto();
            }
            catch
            {
                // Best effort while the app is failing.
            }
        }
    }

    internal bool HasOverrideMarker => File.Exists(_markerPath);

    internal void MarkOverridden()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_markerPath)!);
            File.WriteAllText(_markerPath, DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fan control still works; only the crash recovery is lost.
        }
    }

    private void ClearOverrideMarker()
    {
        try { File.Delete(_markerPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// If the previous run ended while the fan was overridden, returns it to Auto.
    /// The marker stays when that fails, so the next start tries again.
    /// </summary>
    internal bool RecoverFromUncleanExit(Func<bool>? restoreHardware = null)
    {
        if (!HasOverrideMarker) return false;
        var restored = (restoreHardware ?? RestoreHardwareForRecovery)();
        if (restored) ClearOverrideMarker();
        return restored;
    }

    private bool RestoreHardwareForRecovery()
    {
        if (!OperatingSystem.IsWindows()) return false;
        lock (_sync)
            return !_disposed && EnsureNvmlLoaded(out _) && RestoreAutoOnHardwareLocked().Success;
    }

    private void ReapplyOnNextTick()
    {
        lock (_sync)
        {
            _lastCurveAppliedSpeed = -1;
            _lastCurveAppliedTempC = double.NaN;
        }
    }

    /// <summary>Starts at 88 °C and ends only once the GPU has cooled to 83 °C.</summary>
    internal static bool IsEmergency(double tempC, bool active) =>
        tempC >= EmergencyTempC || (active && tempC > EmergencyTempC - EmergencyReleaseC);

    /// <summary>The speed an overridden fan should run at now, for both manual and curve mode.</summary>
    internal static (int Speed, bool Emergency) NextFanSpeed(
        FanControlMode mode,
        double tempC,
        bool emergencyActive,
        int manualSpeed,
        IReadOnlyList<FanCurvePoint> curve,
        double lastAppliedTempC,
        int lastAppliedSpeed,
        int minSpeed = DefaultMinSpeed,
        int maxSpeed = DefaultMaxSpeed)
    {
        if (IsEmergency(tempC, emergencyActive))
            return (maxSpeed, true);
        if (mode == FanControlMode.Manual)
            return (Math.Clamp(manualSpeed, minSpeed, maxSpeed), false);

        var desired = EvaluateFanCurve(tempC, curve, minSpeed, maxSpeed);
        return (ApplyHysteresis(tempC, lastAppliedTempC, lastAppliedSpeed, desired), false);
    }

    /// <summary>What the fans are doing now; the saved profile only says what was last chosen.</summary>
    internal FanControlMode ActiveMode
    {
        get
        {
            lock (_sync)
                return _activeMode;
        }
    }

    /// <summary>Raised on a pool thread when a manual speed or curve could not be kept up and Auto was restored.</summary>
    internal event Action<string>? OverrideLost;

    private const int MaxFailedWrites = 3;

    internal static bool ShouldGiveUp(bool writeSucceeded, ref int failedInARow)
    {
        failedInARow = writeSucceeded ? 0 : failedInARow + 1;
        return failedInARow >= MaxFailedWrites;
    }

    internal static FanControlResult RestoreOutcome(int fanCount, int fansRestored, string lastError) =>
        fansRestored >= fanCount
            ? new(true, UiText.Pick("Fan denetimi otomatik moda döndü.", "GPU fan control restored to automatic VBIOS mode."))
            : new(false, UiText.Pick(
                $"{fanCount} fandan {fansRestored} tanesi otomatik moda döndü. {lastError}",
                $"{fansRestored} of {fanCount} fans returned to automatic mode. {lastError}").TrimEnd());

    internal FanControlProfile CurrentProfile
    {
        get
        {
            lock (_sync)
                return _currentProfile;
        }
    }

    internal IReadOnlyList<FanCurvePoint> CurrentCurve
    {
        get
        {
            lock (_sync)
                return _currentCurve;
        }
    }

    internal void SaveProfile(FanControlProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var sanitized = SanitizeProfile(profile);
        lock (_sync)
        {
            _currentProfile = sanitized;
            _currentCurve = sanitized.CurvePoints;
            SaveProfileLocked(sanitized);
        }
    }

    internal FanControlResult ApplySavedProfileIfEnabled()
    {
        FanControlProfile profile;
        lock (_sync)
        {
            profile = _currentProfile;
        }

        if (!profile.ApplyOnStartup)
            return new(false, UiText.Pick("Açılışta fan profili uygulama kapalı.", "Startup fan profile is disabled."));

        if (profile.PreferredMode == FanControlMode.Auto)
            return new(true, UiText.Pick("Kayıtlı fan profili otomatik.", "Saved fan profile is VBIOS Auto."));

        var telemetry = ReadTelemetry();
        if (!telemetry.Supported)
            return new(false, telemetry.StatusNote);

        return profile.PreferredMode switch
        {
            FanControlMode.Manual => ApplyManualSpeed(profile.ManualSpeedPercent),
            FanControlMode.CustomCurve => ApplyCustomCurve(profile.CurvePoints),
            _ => new(true, UiText.Pick("Otomatik fan denetimi etkin.", "VBIOS Auto active."))
        };
    }

    internal GpuFanTelemetry ReadTelemetry()
    {
        if (!OperatingSystem.IsWindows())
            return UnsupportedTelemetry("Windows GPU fan control unavailable on this OS.");

        lock (_sync)
        {
            if (_disposed)
                return UnsupportedTelemetry(UiText.Pick("GPU fan denetimi kapatıldı.", "GPU fan controller disposed."));

            if (!EnsureNvmlLoaded(out var loadError))
                return UnsupportedTelemetry(loadError);

            try
            {
                if (_nvmlGetCount!(out var count) != 0 || count == 0)
                    return UnsupportedTelemetry(UiText.Pick("NVIDIA ekran kartı bulunamadı.", "No NVIDIA GPU detected."));

                if (_nvmlGetHandle!(0, out var dev) != 0 || dev == IntPtr.Zero)
                    return UnsupportedTelemetry(UiText.Pick("NVIDIA ekran kartına ulaşılamadı.", "Could not acquire NVIDIA GPU handle."));

                var gpuName = ReadGpuName(dev);
                int? gpuTempC = _nvmlGetTemp!(dev, NvmlTemperatureGpu, out var rawTemp) == 0 && rawTemp <= 130
                    ? (int)rawTemp
                    : null;

                var fanCount = 1;
                if (_nvmlGetNumFans is not null && _nvmlGetNumFans(dev, out var rawFans) == 0 && rawFans > 0)
                    fanCount = (int)Math.Min(rawFans, 8u);

                var minSpeed = DefaultMinSpeed;
                var maxSpeed = DefaultMaxSpeed;
                if (_nvmlGetMinMaxFanSpeed is not null &&
                    _nvmlGetMinMaxFanSpeed(dev, out var rawMin, out var rawMax) == 0 &&
                    rawMax >= rawMin && rawMax <= 100)
                {
                    minSpeed = (int)rawMin;
                    maxSpeed = (int)rawMax;
                }

                int? speedPct = null;
                if (_nvmlGetFanSpeedV2 is not null && _nvmlGetFanSpeedV2(dev, 0, out var pctV2) == 0 && pctV2 <= 100)
                    speedPct = (int)pctV2;
                else if (_nvmlGetFanSpeed is not null && _nvmlGetFanSpeed(dev, out var pctV1) == 0 && pctV1 <= 100)
                    speedPct = (int)pctV1;

                int? rpm = null;
                if (_nvmlGetFanSpeedRpm is not null)
                {
                    var rpmInfo = new NvmlFanSpeedInfo
                    {
                        Version = (uint)Marshal.SizeOf<NvmlFanSpeedInfo>() | (1u << 24),
                        Fan = 0,
                        Speed = 0
                    };
                    if (_nvmlGetFanSpeedRpm(dev, ref rpmInfo) == 0 && rpmInfo.Speed <= 15000)
                        rpm = (int)rpmInfo.Speed;
                }

                var isManualPolicy = _activeMode != FanControlMode.Auto;
                if (_nvmlGetFanPolicy is not null && _nvmlGetFanPolicy(dev, 0, out var policy) == 0)
                    isManualPolicy = policy == NvmlPolicyManual;

                var canControl = _nvmlSetFanPolicy is not null && _nvmlSetFanSpeedV2 is not null;
                var note = !canControl
                    ? UiText.Pick("Yalnızca okuma: bu sürücü fan denetimine izin vermiyor", "NVML read-only (fan control exports unavailable in driver)")
                    : _activeMode switch
                    {
                        FanControlMode.Manual => UiText.Pick($"Elle ayar etkin: %{_targetSpeedPercent}", $"Manual target {_targetSpeedPercent}% active"),
                        FanControlMode.CustomCurve => UiText.Pick($"Özel eğri etkin (hedef %{_targetSpeedPercent}; {EmergencyTempC}°C ve üstünde %100)", $"Custom curve active (target {_targetSpeedPercent}%, >= {EmergencyTempC}°C emergency 100%)"),
                        _ => isManualPolicy ? UiText.Pick("Elle ayar etkin", "Manual VBIOS policy active") : UiText.Pick("Otomatik fan denetimi (VBIOS)", "VBIOS Automatic fan control")
                    };

                var targetDisplay = _activeMode == FanControlMode.Auto ? (speedPct ?? 0) : _targetSpeedPercent;

                return new GpuFanTelemetry(
                    Supported: true,
                    GpuName: gpuName,
                    FanCount: fanCount,
                    CurrentSpeedPercent: speedPct,
                    CurrentRpm: rpm,
                    GpuTempC: gpuTempC,
                    MinSpeedPercent: minSpeed,
                    MaxSpeedPercent: maxSpeed,
                    IsManualPolicy: isManualPolicy,
                    ActiveMode: _activeMode,
                    TargetSpeedPercent: targetDisplay,
                    StatusNote: note);
            }
            catch (Exception ex)
            {
                return UnsupportedTelemetry(UiText.Pick($"Ekran kartı bilgisi okunamadı: {ex.Message}", $"NVML telemetry failed: {ex.Message}"));
            }
        }
    }

    internal FanControlResult ApplyAuto()
    {
        StopCurveLoop();

        if (!OperatingSystem.IsWindows())
            return new(false, "GPU fan control is supported on Windows only.");

        lock (_sync)
        {
            _activeMode = FanControlMode.Auto;
            _targetSpeedPercent = 0;
            _lastCurveAppliedTempC = double.NaN;
            _lastCurveAppliedSpeed = -1;
            _currentProfile = _currentProfile with { PreferredMode = FanControlMode.Auto };
            SaveProfileLocked(_currentProfile);

            if (!EnsureNvmlLoaded(out var loadError))
                return new(false, loadError);

            return RestoreAutoOnHardwareLocked();
        }
    }

    internal FanControlResult ApplyManualSpeed(int speedPercent)
    {
        StopCurveLoop();

        if (!OperatingSystem.IsWindows())
            return new(false, "GPU fan control is supported on Windows only.");

        lock (_sync)
        {
            if (_disposed)
                return new(false, UiText.Pick("GPU fan denetimi kapatıldı.", "GPU fan controller is disposed."));

            if (!EnsureNvmlLoaded(out var loadError))
                return new(false, loadError);

            var (okRange, dev, fanCount, minSpeed, maxSpeed, devErr) = GetPrimaryGpuAndBoundsLocked();
            if (!okRange)
                return new(false, devErr);

            var clamped = Math.Clamp(speedPercent, minSpeed, maxSpeed);
            double? temp = _nvmlGetTemp!(dev, NvmlTemperatureGpu, out var rawTemp) == 0 && rawTemp <= 130 ? rawTemp : null;
            _emergencyActive = temp is { } t && IsEmergency(t, _emergencyActive);
            var applied = _emergencyActive ? maxSpeed : clamped;

            MarkOverridden();
            var (setOk, setMsg) = SetManualSpeedAcrossFansLocked(dev, fanCount, applied);
            if (!setOk)
            {
                _activeMode = FanControlMode.Auto;
                _ = RestoreAutoOnHardwareLocked();
                return new(false, setMsg);
            }

            _activeMode = FanControlMode.Manual;
            _manualSpeedPercent = clamped;
            _targetSpeedPercent = clamped;
            _lastCurveAppliedSpeed = applied;
            _lastCurveAppliedTempC = temp ?? double.NaN;
            _hasModifiedFanPolicy = true;
            _currentProfile = _currentProfile with
            {
                PreferredMode = FanControlMode.Manual,
                ManualSpeedPercent = clamped
            };
            SaveProfileLocked(_currentProfile);
            StartCurveLoopLocked();
            return new(true, UiText.Pick($"{fanCount} fan %{clamped} hıza ayarlandı.", $"Manual GPU fan speed set to {clamped}% across {fanCount} fan(s)."));
        }
    }

    internal FanControlResult ApplyCustomCurve(IReadOnlyList<FanCurvePoint> points)
    {
        if (points is null || points.Count == 0)
            return new(false, UiText.Pick("Fan eğrisi en az bir nokta ister.", "Custom fan curve requires at least one (TempC, SpeedPercent) point."));

        StopCurveLoop();

        if (!OperatingSystem.IsWindows())
            return new(false, "GPU fan control is supported on Windows only.");

        var normalizedPoints = NormalizeCurvePoints(points);

        lock (_sync)
        {
            if (_disposed)
                return new(false, UiText.Pick("GPU fan denetimi kapatıldı.", "GPU fan controller is disposed."));

            if (!EnsureNvmlLoaded(out var loadError))
                return new(false, loadError);

            var (okRange, dev, fanCount, minSpeed, maxSpeed, devErr) = GetPrimaryGpuAndBoundsLocked();
            if (!okRange)
                return new(false, devErr);

            _currentCurve = normalizedPoints;
            _activeMode = FanControlMode.CustomCurve;
            _lastCurveAppliedTempC = double.NaN;
            _lastCurveAppliedSpeed = -1;

            double currentTemp = 50.0;
            if (_nvmlGetTemp!(dev, NvmlTemperatureGpu, out var rawTemp) == 0 && rawTemp <= 130)
                currentTemp = rawTemp;

            _emergencyActive = IsEmergency(currentTemp, _emergencyActive);
            var initialTarget = _emergencyActive ? maxSpeed : EvaluateFanCurve(currentTemp, normalizedPoints, minSpeed, maxSpeed, EmergencyTempC);
            MarkOverridden();
            var (setOk, setMsg) = SetManualSpeedAcrossFansLocked(dev, fanCount, initialTarget);
            if (!setOk)
            {
                _activeMode = FanControlMode.Auto;
                _ = RestoreAutoOnHardwareLocked();
                return new(false, setMsg);
            }

            _targetSpeedPercent = initialTarget;
            _lastCurveAppliedTempC = currentTemp;
            _lastCurveAppliedSpeed = initialTarget;
            _hasModifiedFanPolicy = true;
            _currentProfile = _currentProfile with
            {
                PreferredMode = FanControlMode.CustomCurve,
                CurvePoints = normalizedPoints
            };
            SaveProfileLocked(_currentProfile);

            StartCurveLoopLocked();
            return new(true, UiText.Pick($"Fan eğrisi çalışıyor ({normalizedPoints.Count} nokta, şu an {currentTemp:0}°C için %{initialTarget}).", $"Custom GPU fan curve active ({normalizedPoints.Count} points, initial {initialTarget}% at {currentTemp:0}°C)."));
        }
    }

    internal void RestoreAuto()
    {
        StopCurveLoop();

        lock (_sync)
        {
            if (!_hasModifiedFanPolicy && _activeMode == FanControlMode.Auto)
                return;

            _activeMode = FanControlMode.Auto;
            _targetSpeedPercent = 0;
            _lastCurveAppliedTempC = double.NaN;
            _lastCurveAppliedSpeed = -1;

            if (_nvmlInitialized && _nvmlHandle != IntPtr.Zero)
                _ = RestoreAutoOnHardwareLocked();
        }
    }

    private static FanControlProfile CreateDefaultProfile() => new(
        PreferredMode: FanControlMode.Auto,
        ManualSpeedPercent: 50,
        ApplyOnStartup: false,
        CurvePoints: GetPresetCurve("balanced"));

    private static FanControlProfile SanitizeProfile(FanControlProfile? profile)
    {
        if (profile is null)
            return CreateDefaultProfile();

        var mode = Enum.IsDefined(profile.PreferredMode) ? profile.PreferredMode : FanControlMode.Auto;
        var manual = Math.Clamp(profile.ManualSpeedPercent, 0, 100);
        var points = profile.CurvePoints is { Count: > 0 }
            ? NormalizeCurvePoints(profile.CurvePoints)
            : GetPresetCurve("balanced");

        return new FanControlProfile(mode, manual, profile.ApplyOnStartup, points);
    }

    private FanControlProfile LoadProfileFromDisk()
    {
        try
        {
            if (!File.Exists(_profilePath))
                return CreateDefaultProfile();

            var json = File.ReadAllText(_profilePath);
            var parsed = JsonSerializer.Deserialize<FanControlProfile>(json, ProfileJsonOptions);
            return SanitizeProfile(parsed);
        }
        catch
        {
            return CreateDefaultProfile();
        }
    }

    private void SaveProfileLocked(FanControlProfile profile)
    {
        try
        {
            var dir = Path.GetDirectoryName(_profilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmpPath = _profilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(profile, ProfileJsonOptions));
            File.Move(tmpPath, _profilePath, overwrite: true);
        }
        catch
        {
            // Non-fatal if profile location is read-only.
        }
    }

    internal static IReadOnlyList<FanCurvePoint> GetPresetCurve(string presetName)
    {
        var key = (presetName ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            "silent" =>
            [
                new(35, 30),
                new(50, 35),
                new(65, 50),
                new(78, 72),
                new(88, 100)
            ],
            "aggressive" =>
            [
                new(30, 40),
                new(45, 55),
                new(60, 75),
                new(75, 92),
                new(85, 100)
            ],
            _ =>
            [
                new(35, 30),
                new(50, 45),
                new(65, 62),
                new(78, 82),
                new(88, 100)
            ]
        };
    }

    internal static int EvaluateFanCurve(
        double tempC,
        IReadOnlyList<FanCurvePoint> points,
        int minSpeed = DefaultMinSpeed,
        int maxSpeed = DefaultMaxSpeed,
        int emergencyTempC = EmergencyTempC)
    {
        if (minSpeed > maxSpeed)
            (minSpeed, maxSpeed) = (maxSpeed, minSpeed);
        minSpeed = Math.Clamp(minSpeed, 0, 100);
        maxSpeed = Math.Clamp(maxSpeed, minSpeed, 100);

        if (double.IsNaN(tempC) || double.IsInfinity(tempC))
            return Math.Clamp(50, minSpeed, maxSpeed);

        if (tempC >= emergencyTempC)
            return maxSpeed;

        if (points is null || points.Count == 0)
            return Math.Clamp(50, minSpeed, maxSpeed);

        var sorted = NormalizeCurvePoints(points);
        if (tempC <= sorted[0].TempC)
            return Math.Clamp(sorted[0].SpeedPercent, minSpeed, maxSpeed);

        var last = sorted[^1];
        if (tempC >= last.TempC)
            return Math.Clamp(last.SpeedPercent, minSpeed, maxSpeed);

        for (var i = 0; i < sorted.Count - 1; i++)
        {
            var p0 = sorted[i];
            var p1 = sorted[i + 1];
            if (tempC >= p0.TempC && tempC <= p1.TempC)
            {
                if (p1.TempC == p0.TempC)
                    return Math.Clamp(Math.Max(p0.SpeedPercent, p1.SpeedPercent), minSpeed, maxSpeed);

                var t = (tempC - p0.TempC) / (p1.TempC - p0.TempC);
                var interp = p0.SpeedPercent + t * (p1.SpeedPercent - p0.SpeedPercent);
                return Math.Clamp((int)Math.Round(interp, MidpointRounding.AwayFromZero), minSpeed, maxSpeed);
            }
        }

        return Math.Clamp(last.SpeedPercent, minSpeed, maxSpeed);
    }

    internal static int ApplyHysteresis(
        double currentTempC,
        double lastAppliedTempC,
        int lastAppliedSpeed,
        int desiredSpeed,
        int hysteresisC = CurveHysteresisC,
        int emergencyTempC = EmergencyTempC)
    {
        if (currentTempC >= emergencyTempC)
            return desiredSpeed;

        if (lastAppliedSpeed < 0 || double.IsNaN(lastAppliedTempC) || double.IsInfinity(lastAppliedTempC))
            return desiredSpeed;

        if (desiredSpeed == lastAppliedSpeed)
            return lastAppliedSpeed;

        return Math.Abs(currentTempC - lastAppliedTempC) >= Math.Max(0, hysteresisC)
            ? desiredSpeed
            : lastAppliedSpeed;
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= _processExitHandler;
        if (OperatingSystem.IsWindows())
            SystemEvents.PowerModeChanged -= _powerModeHandler;
        RestoreAuto();

        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ShutdownNvmlLocked();
        }
    }

    private void StartCurveLoopLocked()
    {
        _curveCts?.Dispose();
        _curveCts = new CancellationTokenSource();
        var ct = _curveCts.Token;
        _curveTask = Task.Run(() => RunCurveLoopAsync(ct), ct);
    }

    private void StopCurveLoop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _curveCts;
            _curveCts = null;
            _curveTask = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private async Task RunCurveLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(CurveTickInterval);
        var failedInARow = 0;
        string? lost = null;
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                lock (_sync)
                {
                    if (_disposed || _activeMode == FanControlMode.Auto || !_nvmlInitialized)
                        break;

                    var (okRange, dev, fanCount, minSpeed, maxSpeed, _) = GetPrimaryGpuAndBoundsLocked();
                    if (!okRange) continue;

                    if (_nvmlGetTemp!(dev, NvmlTemperatureGpu, out var rawTemp) != 0 || rawTemp > 130)
                        continue;

                    double currentTemp = rawTemp;
                    var (nextSpeed, emergency) = NextFanSpeed(
                        _activeMode,
                        currentTemp,
                        _emergencyActive,
                        _manualSpeedPercent,
                        _currentCurve,
                        _lastCurveAppliedTempC,
                        _lastCurveAppliedSpeed,
                        minSpeed,
                        maxSpeed);
                    _emergencyActive = emergency;

                    if (nextSpeed != _lastCurveAppliedSpeed)
                    {
                        var (setOk, setMsg) = SetManualSpeedAcrossFansLocked(dev, fanCount, nextSpeed);
                        if (ShouldGiveUp(setOk, ref failedInARow))
                        {
                            _activeMode = FanControlMode.Auto;
                            var restored = RestoreAutoOnHardwareLocked();
                            lost = UiText.Pick($"Fan hızı ayarlanamadı: {setMsg} {restored.Message}", $"The fan speed could not be set: {setMsg} {restored.Message}");
                        }
                        if (setOk)
                        {
                            _lastCurveAppliedSpeed = nextSpeed;
                            _lastCurveAppliedTempC = currentTemp;
                            if (_activeMode == FanControlMode.CustomCurve)
                                _targetSpeedPercent = nextSpeed;
                        }
                    }
                }

                if (lost is not null)
                {
                    OverrideLost?.Invoke(lost);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on mode switch or Dispose.
        }
    }

    private (bool Ok, IntPtr Device, int FanCount, int MinSpeed, int MaxSpeed, string Error) GetPrimaryGpuAndBoundsLocked()
    {
        if (_nvmlGetCount!(out var count) != 0 || count == 0)
            return (false, IntPtr.Zero, 0, DefaultMinSpeed, DefaultMaxSpeed, UiText.Pick("NVIDIA ekran kartı bulunamadı.", "No NVIDIA GPU detected."));

        if (_nvmlGetHandle!(0, out var dev) != 0 || dev == IntPtr.Zero)
            return (false, IntPtr.Zero, 0, DefaultMinSpeed, DefaultMaxSpeed, UiText.Pick("NVIDIA ekran kartına ulaşılamadı.", "Could not acquire NVIDIA GPU handle."));

        var fanCount = 1;
        if (_nvmlGetNumFans is not null && _nvmlGetNumFans(dev, out var rawFans) == 0 && rawFans > 0)
            fanCount = (int)Math.Min(rawFans, 8u);

        var minSpeed = DefaultMinSpeed;
        var maxSpeed = DefaultMaxSpeed;
        if (_nvmlGetMinMaxFanSpeed is not null &&
            _nvmlGetMinMaxFanSpeed(dev, out var rawMin, out var rawMax) == 0 &&
            rawMax >= rawMin && rawMax <= 100)
        {
            minSpeed = (int)rawMin;
            maxSpeed = (int)rawMax;
        }

        return (true, dev, fanCount, minSpeed, maxSpeed, string.Empty);
    }

    private (bool Success, string Message) SetManualSpeedAcrossFansLocked(IntPtr dev, int fanCount, int speedPercent)
    {
        if (_nvmlSetFanPolicy is null || _nvmlSetFanSpeedV2 is null)
            return (false, UiText.Pick("Bu NVIDIA sürücüsü fan hızını değiştirmeye izin vermiyor.", "GPU fan speed control exports are not supported by this NVIDIA driver."));

        for (uint fan = 0; fan < (uint)fanCount; fan++)
        {
            var rcPolicy = _nvmlSetFanPolicy(dev, fan, NvmlPolicyManual);
            if (rcPolicy != 0)
                return (false, FormatNvmlError("nvmlDeviceSetFanControlPolicy(Manual)", rcPolicy));

            var rcSpeed = _nvmlSetFanSpeedV2(dev, fan, (uint)speedPercent);
            if (rcSpeed != 0)
                return (false, FormatNvmlError("nvmlDeviceSetFanSpeed_v2", rcSpeed));
        }

        return (true, UiText.Pick($"Fan hızı %{speedPercent} yapıldı.", $"Fan speed set to {speedPercent}%."));
    }

    private FanControlResult RestoreAutoOnHardwareLocked()
    {
        if (!_nvmlInitialized)
            return new(false, UiText.Pick("NVIDIA kitaplığı (NVML) başlatılamadı.", "NVML not initialized."));

        var (okRange, dev, fanCount, _, _, devErr) = GetPrimaryGpuAndBoundsLocked();
        if (!okRange)
            return new(false, devErr);

        var restored = 0;
        var lastErr = string.Empty;

        for (uint fan = 0; fan < (uint)fanCount; fan++)
        {
            var fanOk = false;
            if (_nvmlSetDefaultFanSpeedV2 is not null)
            {
                var rcDef = _nvmlSetDefaultFanSpeedV2(dev, fan);
                if (rcDef == 0) fanOk = true;
                else lastErr = FormatNvmlError("nvmlDeviceSetDefaultFanSpeed_v2", rcDef);
            }

            if (_nvmlSetFanPolicy is not null)
            {
                var rcPol = _nvmlSetFanPolicy(dev, fan, NvmlPolicyAuto);
                if (rcPol == 0) fanOk = true;
                else lastErr = FormatNvmlError("nvmlDeviceSetFanControlPolicy(Auto)", rcPol);
            }

            if (fanOk) restored++;
        }

        _emergencyActive = false;
        // The marker stays while any fan may still be overridden, so the next start tries again.
        if (restored >= fanCount)
        {
            _hasModifiedFanPolicy = false;
            ClearOverrideMarker();
        }
        return RestoreOutcome(fanCount, restored, lastErr);
    }

    private bool EnsureNvmlLoaded(out string error)
    {
        if (_nvmlInitialized && _nvmlHandle != IntPtr.Zero)
        {
            error = string.Empty;
            return true;
        }

        var nvmlPath = Path.Combine(Environment.SystemDirectory, "nvml.dll");
        if (!File.Exists(nvmlPath))
        {
            error = UiText.Pick("NVIDIA ekran kartı sürücüsü bulunamadı. Fan kontrolü yalnızca NVIDIA kartlarda çalışır.", "No NVIDIA graphics driver found. Fan control works on NVIDIA cards only.");
            return false;
        }

        if (!NativeLibrary.TryLoad(nvmlPath, out var handle))
        {
            error = UiText.Pick("NVIDIA kitaplığı (NVML) yüklenemedi.", "Could not load NVIDIA NVML library.");
            return false;
        }

        try
        {
            if (!NativeLibrary.TryGetExport(handle, "nvmlInit_v2", out var initPtr) ||
                !NativeLibrary.TryGetExport(handle, "nvmlShutdown", out var shutdownPtr) ||
                !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetCount_v2", out var countPtr) ||
                !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetHandleByIndex_v2", out var handlePtr) ||
                !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetTemperature", out var tempPtr))
            {
                NativeLibrary.Free(handle);
                error = UiText.Pick("NVIDIA kitaplığında gerekli işlevler yok.", "Required core NVML exports missing.");
                return false;
            }

            _nvmlInit = Marshal.GetDelegateForFunctionPointer<NvmlNoArgFn>(initPtr);
            _nvmlShutdown = Marshal.GetDelegateForFunctionPointer<NvmlNoArgFn>(shutdownPtr);
            _nvmlGetCount = Marshal.GetDelegateForFunctionPointer<NvmlGetCountFn>(countPtr);
            _nvmlGetHandle = Marshal.GetDelegateForFunctionPointer<NvmlGetHandleFn>(handlePtr);
            _nvmlGetTemp = Marshal.GetDelegateForFunctionPointer<NvmlGetTempFn>(tempPtr);

            _nvmlGetName = TryBind<NvmlGetNameFn>(handle, "nvmlDeviceGetName");
            _nvmlGetNumFans = TryBind<NvmlGetNumFansFn>(handle, "nvmlDeviceGetNumFans");
            _nvmlGetMinMaxFanSpeed = TryBind<NvmlGetMinMaxFanSpeedFn>(handle, "nvmlDeviceGetMinMaxFanSpeed");
            _nvmlGetFanSpeedV2 = TryBind<NvmlGetFanSpeedV2Fn>(handle, "nvmlDeviceGetFanSpeed_v2");
            _nvmlGetFanSpeed = TryBind<NvmlGetFanSpeedFn>(handle, "nvmlDeviceGetFanSpeed");
            _nvmlGetFanSpeedRpm = TryBind<NvmlGetFanSpeedRpmFn>(handle, "nvmlDeviceGetFanSpeedRPM");
            _nvmlGetFanPolicy = TryBind<NvmlGetFanPolicyFn>(handle, "nvmlDeviceGetFanControlPolicy_v2");
            _nvmlSetFanPolicy = TryBind<NvmlSetFanPolicyFn>(handle, "nvmlDeviceSetFanControlPolicy");
            _nvmlSetFanSpeedV2 = TryBind<NvmlSetFanSpeedV2Fn>(handle, "nvmlDeviceSetFanSpeed_v2");
            _nvmlSetDefaultFanSpeedV2 = TryBind<NvmlSetDefaultFanSpeedV2Fn>(handle, "nvmlDeviceSetDefaultFanSpeed_v2");

            var initRc = _nvmlInit();
            if (initRc != 0)
            {
                NativeLibrary.Free(handle);
                error = FormatNvmlError("nvmlInit_v2", initRc);
                return false;
            }

            _nvmlHandle = handle;
            _nvmlInitialized = true;
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            NativeLibrary.Free(handle);
            error = UiText.Pick($"NVIDIA kitaplığı başlatılamadı: {ex.Message}", $"NVML initialization error: {ex.Message}");
            return false;
        }
    }

    private void ShutdownNvmlLocked()
    {
        if (_nvmlInitialized && _nvmlShutdown is not null)
        {
            try { _ = _nvmlShutdown(); } catch { }
        }
        _nvmlInitialized = false;

        if (_nvmlHandle != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_nvmlHandle); } catch { }
            _nvmlHandle = IntPtr.Zero;
        }
    }

    private string ReadGpuName(IntPtr dev)
    {
        if (_nvmlGetName is null) return "NVIDIA GPU";
        var buf = new byte[96];
        if (_nvmlGetName(dev, buf, (uint)buf.Length) != 0)
            return "NVIDIA GPU";
        var nul = Array.IndexOf(buf, (byte)0);
        var len = nul >= 0 ? nul : buf.Length;
        var name = Encoding.UTF8.GetString(buf, 0, len).Trim();
        return string.IsNullOrWhiteSpace(name) ? "NVIDIA GPU" : name;
    }

    private static TDelegate? TryBind<TDelegate>(IntPtr handle, string exportName) where TDelegate : Delegate =>
        NativeLibrary.TryGetExport(handle, exportName, out var ptr)
            ? Marshal.GetDelegateForFunctionPointer<TDelegate>(ptr)
            : null;

    private static IReadOnlyList<FanCurvePoint> NormalizeCurvePoints(IReadOnlyList<FanCurvePoint> points)
    {
        var byTemp = new Dictionary<int, int>();
        foreach (var pt in points)
        {
            var t = Math.Clamp(pt.TempC, 20, 100);
            var s = Math.Clamp(pt.SpeedPercent, 0, 100);
            byTemp[t] = s;
        }

        return byTemp
            .OrderBy(kv => kv.Key)
            .Select(kv => new FanCurvePoint(kv.Key, kv.Value))
            .ToList();
    }

    private static GpuFanTelemetry UnsupportedTelemetry(string note) =>
        new(
            Supported: false,
            GpuName: UiText.Pick("Desteklenen ekran kartı yok", "No supported graphics card"),
            FanCount: 0,
            CurrentSpeedPercent: null,
            CurrentRpm: null,
            GpuTempC: null,
            MinSpeedPercent: DefaultMinSpeed,
            MaxSpeedPercent: DefaultMaxSpeed,
            IsManualPolicy: false,
            ActiveMode: FanControlMode.Auto,
            TargetSpeedPercent: 0,
            StatusNote: note);

    private static string FormatNvmlError(string api, int code) => code switch
    {
        4 => UiText.Pick($"Fan ayarı için yönetici yetkisi gerekiyor ({api}).", $"{api}: Administrator privileges or supported driver permission required (NVML_ERROR_NO_PERMISSION)."),
        3 => UiText.Pick($"Bu ekran kartı ya da sürücü bunu desteklemiyor ({api}).", $"{api}: Not supported on this GPU/driver (NVML_ERROR_NOT_SUPPORTED)."),
        _ => UiText.Pick($"NVIDIA sürücüsü hata verdi ({api}, kod {code}).", $"{api} failed (NVML code {code}).")
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlFanSpeedInfo
    {
        internal uint Version;
        internal uint Fan;
        internal uint Speed;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlNoArgFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetCountFn(out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetHandleFn(uint index, out IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetNameFn(IntPtr device, byte[] name, uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetTempFn(IntPtr device, uint sensorType, out uint temp);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetNumFansFn(IntPtr device, out uint numFans);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetMinMaxFanSpeedFn(IntPtr device, out uint minSpeed, out uint maxSpeed);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetFanSpeedV2Fn(IntPtr device, uint fan, out uint speed);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetFanSpeedFn(IntPtr device, out uint speed);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetFanSpeedRpmFn(IntPtr device, ref NvmlFanSpeedInfo fanSpeed);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetFanPolicyFn(IntPtr device, uint fan, out uint policy);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlSetFanPolicyFn(IntPtr device, uint fan, uint policy);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlSetFanSpeedV2Fn(IntPtr device, uint fan, uint speed);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlSetDefaultFanSpeedV2Fn(IntPtr device, uint fan);
}
