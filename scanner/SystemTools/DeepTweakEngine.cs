using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal enum DeepTweakCategory
{
    CpuScheduler,
    GpuDisplay,
    NetworkLatency,
    StorageMemory,
    SafeServices,
    InputVisual
}

internal sealed record DeepTweakDefinition(
    string Id,
    DeepTweakCategory Category,
    string TitleEn,
    string TitleTr,
    string NoteEn,
    string NoteTr,
    string RiskLevel,
    bool InSafePreset,
    bool InGamingPreset,
    bool RequiresRestart);

internal sealed record DeepTweakState(
    DeepTweakDefinition Definition,
    bool IsApplied,
    string CurrentDetail,
    bool ByWindows = false); // already so without anybody having changed it, so there is nothing to take back

internal sealed record DeepTweakActionResult(
    bool Success,
    int AppliedCount,
    int SkippedCount,
    string Summary);

internal sealed record RegistryBackupEntry(
    bool LocalMachine,
    string SubKey,
    string ValueName,
    string ValueKind,
    bool Existed,
    string? PreviousValue);

internal sealed record CommandBackupEntry(
    string Kind,
    string Key,
    string PreviousValue,
    string? SchemeGuid = null); // power plan the value was read from; absent in older backups

internal sealed record DeepTweakBackupItem(
    string TweakId,
    DateTimeOffset SavedAt,
    List<RegistryBackupEntry> RegistryValues,
    List<CommandBackupEntry> CommandStates,
    List<RegistryBackupEntry>? AppliedValues = null); // what the tweak left behind, to notice later changes

internal sealed record DeepTweakBackupFile(
    DateTimeOffset UpdatedAt,
    Dictionary<string, DeepTweakBackupItem> Items);

internal interface IDeepTweakEnvironment
{
    ulong TotalPhysicalMemoryBytes { get; }
    (bool Exists, object? Value, RegistryValueKind Kind) ReadRegistry(bool localMachine, string subKey, string valueName);
    bool TryWriteRegistry(bool localMachine, string subKey, string valueName, object value, RegistryValueKind kind, out string? error);
    bool TryDeleteRegistryValue(bool localMachine, string subKey, string valueName, out string? error);
    IReadOnlyList<string> GetActiveTcpIpInterfaceSubKeys();
    int? ReadPowerAcIndex(Guid subgroupGuid, Guid settingGuid);

    /// <summary>What Windows itself uses for the setting on the kind of plan that is active. Null when it does not tell.</summary>
    int? ReadPowerAcDefault(Guid subgroupGuid, Guid settingGuid) => null;

    /// <summary>What the graphics driver runs now. Null when it does not tell.</summary>
    GpuSchedulingReading? ReadGpuScheduling() => null;
    (bool Success, string Detail) WritePowerAcIndex(Guid subgroupGuid, Guid settingGuid, int value);
    (bool Success, string Detail) WritePowerAcIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, int value);
    Guid? GetActivePowerScheme();
    (bool Success, string StdOut, string StdErr) RunSystemExe(string exeName, IReadOnlyList<string> args, int timeoutMs = 6000);
    bool ApplyMouseAccelerationLive(int threshold1, int threshold2, int speed);
    void ApplyVisualEffectsLive(bool animateWindows);

    /// <summary>Services belong to the environment, so a fake registry can never be paired with real services.</summary>
    IServiceControl Services { get; }
}

internal sealed partial class WindowsDeepTweakEnvironment : IDeepTweakEnvironment
{
    internal static readonly WindowsDeepTweakEnvironment Instance = new();

    public IServiceControl Services { get; } = new WindowsServiceControl();

    private const uint SpiSetAnimation = 0x0049;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;

    public ulong TotalPhysicalMemoryBytes
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return 0;
            var (_, total, _) = AutoOptimizerService.ReadMemoryStatus();
            return total;
        }
    }

    public (bool Exists, object? Value, RegistryValueKind Kind) ReadRegistry(bool localMachine, string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows())
            return (false, null, RegistryValueKind.Unknown);

        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKey);
            if (key is null) return (false, null, RegistryValueKind.Unknown);
            var val = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (val is null) return (false, null, RegistryValueKind.Unknown);
            return (true, val, key.GetValueKind(valueName));
        }
        catch
        {
            return (false, null, RegistryValueKind.Unknown);
        }
    }

    public bool TryWriteRegistry(bool localMachine, string subKey, string valueName, object value, RegistryValueKind kind, out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "Supported on Windows only.";
            return false;
        }

        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKey, writable: true) ?? root.CreateSubKey(subKey, writable: true);
            key.SetValue(valueName, value, kind);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            error = localMachine
                ? UiText.Pick($"HKLM\\{subKey}\\{valueName} yazılamadı: {ex.Message}", $"Failed to write HKLM\\{subKey}\\{valueName}: {ex.Message}")
                : UiText.Pick($"HKCU\\{subKey}\\{valueName} yazılamadı: {ex.Message}", $"Failed to write HKCU\\{subKey}\\{valueName}: {ex.Message}");
            return false;
        }
    }

    public bool TryDeleteRegistryValue(bool localMachine, string subKey, string valueName, out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "Supported on Windows only.";
            return false;
        }

        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKey, writable: true);
            if (key is null) return true;
            if (key.GetValue(valueName) is not null)
                key.DeleteValue(valueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            error = localMachine
                ? UiText.Pick($"HKLM\\{subKey}\\{valueName} silinemedi: {ex.Message}", $"Failed to delete HKLM\\{subKey}\\{valueName}: {ex.Message}")
                : UiText.Pick($"HKCU\\{subKey}\\{valueName} silinemedi: {ex.Message}", $"Failed to delete HKCU\\{subKey}\\{valueName}: {ex.Message}");
            return false;
        }
    }

    public IReadOnlyList<string> GetActiveTcpIpInterfaceSubKeys()
    {
        if (!OperatingSystem.IsWindows()) return [];
        const string rootPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
        var result = new List<string>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(rootPath);
            if (root is null) return result;

            foreach (var subName in root.GetSubKeyNames())
            {
                try
                {
                    using var nic = root.OpenSubKey(subName);
                    if (nic is null) continue;
                    var dhcpIp = nic.GetValue("DhcpIPAddress")?.ToString();
                    var staticIps = nic.GetValue("IPAddress") as string[];
                    var hasValidIp =
                        (!string.IsNullOrWhiteSpace(dhcpIp) && !string.Equals(dhcpIp, "0.0.0.0", StringComparison.Ordinal)) ||
                        (staticIps is not null && staticIps.Any(ip => !string.IsNullOrWhiteSpace(ip) && !string.Equals(ip, "0.0.0.0", StringComparison.Ordinal)));
                    if (hasValidIp)
                        result.Add($@"{rootPath}\{subName}");
                }
                catch
                {
                    // Skip unreadable interface subkey.
                }
            }
        }
        catch
        {
            // Ignore registry failure.
        }
        return result;
    }

    public (bool Success, string StdOut, string StdErr) RunSystemExe(string exeName, IReadOnlyList<string> args, int timeoutMs = 6000)
    {
        if (!OperatingSystem.IsWindows())
            return (false, string.Empty, "Supported on Windows only.");

        var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var exePath = Path.Combine(systemDir, exeName);
        if (!File.Exists(exePath))
            return (false, string.Empty, $"{exeName} not found in System32.");

        try
        {
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ToolOutput.Oem,
                StandardErrorEncoding = ToolOutput.Oem,
                WorkingDirectory = systemDir
            };
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, string.Empty, UiText.Pick($"{exeName} başlatılamadı.", $"Failed to start {exeName}."));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                return (false, string.Empty, $"{exeName} timed out.");
            }

            return (proc.ExitCode == 0, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            return (false, string.Empty, ex.Message);
        }
    }

    public int? ReadPowerAcIndex(Guid subgroupGuid, Guid settingGuid)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var schemePtr) != 0 || schemePtr == IntPtr.Zero)
                return null;
            try
            {
                var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
                var sub = subgroupGuid;
                var setting = settingGuid;
                var rc = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out var val);
                return rc == 0 ? unchecked((int)val) : null;
            }
            finally
            {
                _ = LocalFree(schemePtr);
            }
        }
        catch
        {
            return null;
        }
    }

    public GpuSchedulingReading? ReadGpuScheduling() => WindowsFacts.ReadGpuScheduling();

    // Every plan, copies too, is of one of three kinds; Windows keeps its defaults per kind.
    private static readonly Guid NoSubgroup = new("fea3413e-7e05-4911-9a71-700331f1c294");
    private static readonly Guid PlanKind = new("245d8541-3943-4422-b025-13a784f679b7");
    private static readonly Guid PowerSaverPlanGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    public int? ReadPowerAcDefault(Guid subgroupGuid, Guid settingGuid)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        Guid? model = ReadPowerAcIndex(NoSubgroup, PlanKind) switch
        {
            0 => PowerSaverPlanGuid,
            1 => PerformanceOptimizer.HighPerformancePlanGuid,
            2 => PerformanceOptimizer.BalancedPlanGuid,
            _ => null
        };
        if (model is not { } kind)
            return null;

        try
        {
            var sub = subgroupGuid;
            var setting = settingGuid;
            return PowerReadACDefaultIndex(IntPtr.Zero, ref kind, ref sub, ref setting, out var value) == 0 ? unchecked((int)value) : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    public Guid? GetActivePowerScheme()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var schemePtr) != 0 || schemePtr == IntPtr.Zero)
                return null;
            try
            {
                return Marshal.PtrToStructure<Guid>(schemePtr);
            }
            finally
            {
                _ = LocalFree(schemePtr);
            }
        }
        catch
        {
            return null;
        }
    }

    public (bool Success, string Detail) WritePowerAcIndex(Guid subgroupGuid, Guid settingGuid, int value) =>
        GetActivePowerScheme() is { } active
            ? WritePowerAcIndex(active, subgroupGuid, settingGuid, value)
            : (false, UiText.Pick("Etkin güç planı okunamadı.", "Unable to read active Windows power scheme."));

    public (bool Success, string Detail) WritePowerAcIndex(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, int value)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Supported on Windows only.");

        try
        {
            var scheme = schemeGuid;
            var sub = subgroupGuid;
            var setting = settingGuid;
            var rc = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, unchecked((uint)value));
            if (rc != 0)
                return (false, $"PowerWriteACValueIndex failed (0x{rc:X}).");

            // Re-apply only the plan in use; activating another one would switch the user's power plan.
            if (GetActivePowerScheme() != schemeGuid)
                return (true, $"AC index set to {value}");

            var rcActive = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            return rcActive == 0
                ? (true, $"AC index set to {value}")
                : (false, $"PowerSetActiveScheme failed (0x{rcActive:X}).");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public bool ApplyMouseAccelerationLive(int threshold1, int threshold2, int speed)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            var mouseParams = new[] { threshold1, threshold2, speed };
            return SystemParametersInfoW(SpiSetMouse, 0, mouseParams, SpifUpdateIniFile | SpifSendChange);
        }
        catch
        {
            return false;
        }
    }

    public void ApplyVisualEffectsLive(bool animateWindows)
    {
        if (!OperatingSystem.IsWindows()) return;
        var animation = new AnimationInfo { Size = (uint)Marshal.SizeOf<AnimationInfo>(), MinAnimate = animateWindows ? 1 : 0 };
        _ = SystemParametersInfoW(SpiSetAnimation, animation.Size, ref animation, SpifUpdateIniFile | SpifSendChange);
        // Makes the shell and open programs read the transparency setting again.
        _ = SendMessageTimeoutW(new IntPtr(0xFFFF), WmSettingChange, IntPtr.Zero, "ImmersiveColorSet", SmtoAbortIfHung, 1000, out _);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimationInfo
    {
        public uint Size;
        public int MinAnimate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref AnimationInfo pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint acValueIndex);

    [DllImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerReadACDefaultIndex(
        IntPtr rootPowerKey,
        ref Guid schemePersonalityGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint acDefaultIndex);

    [DllImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        uint acValueIndex);

    [DllImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);
}

internal sealed class DeepTweakEngine
{
    private const ulong SixteenGibBytes = 16UL * 1024UL * 1024UL * 1024UL;
    private const string SubProcessorGuid = "54533251-82be-4824-96c1-47b60b740d00";
    private const string CoreParkingGuid = "0cc5b647-c1df-4637-891a-dec35c318583";
    private const string UsbSubgroupGuid = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string UsbSuspendGuid = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
    private static readonly Guid SubProcessorGuidObj = new(SubProcessorGuid);
    private static readonly Guid CoreParkingGuidObj = new(CoreParkingGuid);
    private static readonly Guid UsbSubgroupGuidObj = new(UsbSubgroupGuid);
    private static readonly Guid UsbSuspendGuidObj = new(UsbSuspendGuid);
    private const int NtfsLastAccessUserDisabled = unchecked((int)0x80000001);
    private const int NtfsLastAccessSystemManaged = unchecked((int)0x80000002);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    internal static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "WinDefend", "Sense", "WdNisSvc", "mpssvc", "SecurityHealthService",
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "BITS", "CryptSvc", "TrustedInstaller",
        "Audiosrv", "AudioEndpointBuilder", "bthserv", "Spooler", "Dhcp", "Dnscache", "NlaSvc"
    };

    internal static readonly (string ServiceName, int TargetStart)[] TelemetrySlimServices =
    [
        ("DiagTrack", 4),
        ("dmwappushservice", 4),
        ("MapsBroker", 3),
        ("Fax", 3),
        ("RemoteRegistry", 4),
        ("RetailDemo", 4),
        ("WerSvc", 3)
    ];

    private static readonly IReadOnlyList<DeepTweakDefinition> Catalog =
    [
        new("cpu-priority-sep", DeepTweakCategory.CpuScheduler,
            "Foreground Scheduler Boost (Win32PrioritySeparation)",
            "Ön Plan Zamanlayıcı Hızlandırma (Win32PrioritySeparation)",
            "Sets Win32PrioritySeparation to 0x26. Desktop Windows already behaves this way by default, so it only helps if another tool changed the value.",
            "Win32PrioritySeparation değerini 0x26 yapar. Windows masaüstünde zaten böyle çalışır; yalnızca başka bir araç bu değeri değiştirdiyse işe yarar.",
            "Optional", InSafePreset: false, InGamingPreset: false, RequiresRestart: false),

        new("cpu-core-parking", DeepTweakCategory.CpuScheduler,
            "Disable CPU Core Parking (AC Power)",
            "CPU Çekirdek Park Etmeyi Kapat (Fişe Takılı)",
            "Sets AC processor minimum unparked cores to 100% via powercfg while leaving battery DC untouched.",
            "Pil (DC) ayarını bozmadan fişe takılıyken (AC) çekirdek park etmeyi kapatır; mikro takılmaları azaltır.",
            "Recommended", InSafePreset: false, InGamingPreset: true, RequiresRestart: false),

        new("cpu-mmcss-games", DeepTweakCategory.CpuScheduler,
            "MMCSS Multimedia & Games Priority",
            "MMCSS Multimedya ve Oyun Önceliği",
            "Sets SystemResponsiveness=10 and Multimedia\\Tasks\\Games GPU/CPU priority to High.",
            "SystemResponsiveness=10 ve Multimedia\\Tasks\\Games GPU/CPU zamanlayıcı önceliğini High yapar.",
            "Safe", InSafePreset: true, InGamingPreset: true, RequiresRestart: false),

        new("cpu-power-throttling", DeepTweakCategory.CpuScheduler,
            "Disable Windows Power Throttling",
            "Windows Güç Kısıtlamasını (Power Throttling) Kapat",
            "Sets PowerThrottlingOff=1 to keep background-adjacent audio/capture threads at full clock speed.",
            "PowerThrottlingOff=1 yaparak ses/kayıt/oyun yardımcı iş parçacıklarının saat hızının düşmesini önler.",
            "Recommended", InSafePreset: false, InGamingPreset: true, RequiresRestart: false),

        new("gpu-gamedvr-off", DeepTweakCategory.GpuDisplay,
            "Disable Xbox GameDVR Background Capture",
            "Xbox GameDVR Arka Plan Kaydını Kapat",
            "Disables background video capture hooks (AppCaptureEnabled=0, GameDVR_Enabled=0) to cut DWM latency.",
            "Arka plan video yakalama kancalarını (AppCaptureEnabled=0, GameDVR_Enabled=0) kapatarak gecikmeyi azaltır.",
            "Safe", InSafePreset: true, InGamingPreset: true, RequiresRestart: false),

        new("gpu-hags-on", DeepTweakCategory.GpuDisplay,
            "Hardware-Accelerated GPU Scheduling (HAGS)",
            "Donanım Hızlandırmalı GPU Zamanlama (HAGS)",
            "Enables HwSchMode=2 so WDDM 2.7+ GPUs schedule video memory directly with lower CPU overhead.",
            "HwSchMode=2 ile uyumlu GPU'ların bellek zamanlamasını doğrudan donanımda yapmasını sağlar.",
            "Safe", InSafePreset: true, InGamingPreset: true, RequiresRestart: true),

        new("gpu-mpo-off", DeepTweakCategory.GpuDisplay,
            "Disable Multi-Plane Overlay (MPO Troubleshooter)",
            "Multi-Plane Overlay (MPO) Kapat (Opsiyonel)",
            "Sets Dwm\\OverlayTestMode=5 to fix multi-monitor/VRR flicker on affected GPU drivers (optional).",
            "Bazı sürücülerde çoklu monitör/VRR titremesini gidermek için OverlayTestMode=5 ayarlar (opsiyonel).",
            "Optional", InSafePreset: false, InGamingPreset: false, RequiresRestart: true),

        new("net-throttling-off", DeepTweakCategory.NetworkLatency,
            "Disable Multimedia Network Throttling",
            "Multimedya Ağ Kısıtlamasını Kapat",
            "Sets NetworkThrottlingIndex=0xFFFFFFFF to prevent Windows multimedia timer packet throttling.",
            "Windows multimedya zamanlayıcısının ağ paketlerini kısıtlamasını engeller (NetworkThrottlingIndex=0xFFFFFFFF).",
            "Safe", InSafePreset: true, InGamingPreset: true, RequiresRestart: true),

        new("net-qos-zero", DeepTweakCategory.NetworkLatency,
            "Remove QoS Reserved Bandwidth Cap",
            "QoS Ayrılmış Bant Genişliği Sınırını Sıfırla",
            "Sets NonBestEffortLimit=0. Windows only holds bandwidth back while a program asks for QoS, so this does not make an ordinary connection faster.",
            "NonBestEffortLimit=0 yapar. Windows yalnızca QoS isteyen bir program çalışırken bant genişliği ayırır; bu ayar normal bir bağlantıyı hızlandırmaz.",
            "Optional", InSafePreset: false, InGamingPreset: false, RequiresRestart: false),

        new("net-nagle-off", DeepTweakCategory.NetworkLatency,
            "Disable Nagle's Algorithm (TCPNoDelay)",
            "Nagle Algoritmasını Kapat (TCPNoDelay)",
            "Sets TcpAckFrequency=1 and TCPNoDelay=1 on active IPv4 adapters to reduce small-packet TCP latency.",
            "Etkin IPv4 ağ bağdaştırıcılarında TcpAckFrequency=1 ve TCPNoDelay=1 ayarlayarak TCP gecikmesini düşürür.",
            "Recommended", InSafePreset: false, InGamingPreset: true, RequiresRestart: true),

        new("storage-ntfs-lastaccess", DeepTweakCategory.StorageMemory,
            "Disable NTFS Last-Access Timestamp Writes",
            "NTFS Son Erişim Zaman Damgası Yazımını Kapat",
            "Runs fsutil behavior set disablelastaccess 1 to eliminate extra SSD metadata writes on file reads.",
            "Dosya okumalarında gereksiz SSD metadata yazımlarını kaldırmak için disablelastaccess=1 uygular.",
            "Safe", InSafePreset: true, InGamingPreset: true, RequiresRestart: true),

        new("mem-disable-paging-exec", DeepTweakCategory.StorageMemory,
            "Keep Kernel Drivers in Physical RAM (>=16 GB)",
            "Çekirdek Sürücülerini Fiziksel RAM'de Tut (>=16 GB)",
            "Sets DisablePagingExecutive=1 on systems with >=16 GB RAM so kernel drivers are not paged to disk.",
            "16 GB ve üzeri RAM'li sistemlerde çekirdek kodunun diske sayfalama yapılmasını önler (DisablePagingExecutive=1).",
            "Recommended", InSafePreset: false, InGamingPreset: true, RequiresRestart: true),

        new("storage-hibernation-off", DeepTweakCategory.StorageMemory,
            "Disable Hibernation & Reclaim hiberfil.sys",
            "Hazırda Bekletmeyi Kapat ve hiberfil.sys Alanı Aç",
            "Runs powercfg -h off to reclaim gigabytes of SSD space (optional; disables Fast Startup/Hibernate).",
            "hiberfil.sys dosyasını silerek GB'larca SSD alanı kazandırır (opsiyonel; Hızlı Başlatma ve Hazırda Beklet kapanır).",
            "Optional", InSafePreset: false, InGamingPreset: false, RequiresRestart: false),

        new("svc-telemetry-slim", DeepTweakCategory.SafeServices,
            "Slim Non-Essential Telemetry & Legacy Services",
            "Gereksiz Telemetri ve Eski Servisleri Azalt",
            "Sets DiagTrack, dmwappushservice, RemoteRegistry, RetailDemo, MapsBroker, Fax, WerSvc to Manual/Disabled. Never touches Defender or Windows Update.",
            "DiagTrack, dmwappushservice, RemoteRegistry, RetailDemo, MapsBroker, Fax ve WerSvc servislerini güvenli şekilde sınırlar. Defender ve Windows Update'e dokunmaz.",
            "Safe", InSafePreset: true, InGamingPreset: true, RequiresRestart: false),

        new("svc-bg-uwp-off", DeepTweakCategory.SafeServices,
            "Disable Background UWP Store Apps",
            "Arka Plan UWP Mağaza Uygulamalarını Kapat",
            "Stops Store apps from running in the background. Apps such as WhatsApp or Mail may then show no notifications while closed.",
            "Mağaza uygulamalarının arka planda çalışmasını durdurur. WhatsApp ve Posta gibi uygulamalar kapalıyken bildirim göstermeyebilir.",
            "Optional", InSafePreset: false, InGamingPreset: false, RequiresRestart: false),

        new("svc-sysmain-manual", DeepTweakCategory.SafeServices,
            "Set SysMain (Superfetch) to Manual for NVMe SSDs",
            "NVMe SSD İçin SysMain (Superfetch) Servisini Elle Yap",
            "Sets SysMain Start=3 (Manual) to stop background disk pre-caching spikes on fast NVMe SSDs (optional).",
            "Hızlı NVMe SSD'lerde SysMain arka plan disk okuma/yazma sıçramalarını durdurur (opsiyonel).",
            "Optional", InSafePreset: false, InGamingPreset: false, RequiresRestart: false),

        new("input-usb-suspend-off", DeepTweakCategory.InputVisual,
            "Disable USB Selective Suspend (AC Power)",
            "USB Seçici Askıya Almayı Kapat (AC Güç)",
            "Disables AC USB hub sleep via powercfg so mice, keyboards, and USB DACs never hitch waking from idle.",
            "Fare, klavye ve USB ses aygıtlarının uyku sonrası gecikme yaşamasını önler.",
            "Recommended", InSafePreset: false, InGamingPreset: true, RequiresRestart: false),

        new("input-raw-mouse", DeepTweakCategory.InputVisual,
            "Raw 1:1 Mouse Input (Disable Pointer Acceleration)",
            "Ham 1:1 Fare Girişi (İşaretçi Hassasiyetini Artır Kapalı)",
            "Sets MouseSpeed=0, MouseThreshold1=0, MouseThreshold2=0 and applies immediately via SystemParametersInfo.",
            "Doğrusal olmayan fare ivmesini kapatarak tutarlı 1:1 imleç/nişan tepkisi sağlar.",
            "Recommended", InSafePreset: false, InGamingPreset: true, RequiresRestart: false),

        new("visual-animations-slim", DeepTweakCategory.InputVisual,
            "Slim Window Animations & Transparency (Keep ClearType)",
            "Pencere Animasyonlarını ve Saydamlığı Azalt (ClearType Korunur)",
            "Disables window transparency & minimize/maximize animations while keeping ClearType font smoothing crisp.",
            "ClearType yazı netliğini bozmadan pencere animasyonlarını ve saydamlık yükünü azaltır.",
            "Safe", InSafePreset: true, InGamingPreset: true, RequiresRestart: false)
    ];

    private readonly IDeepTweakEnvironment _env;

    internal string BackupPath { get; }

    internal DeepTweakEngine(string? backupPath = null, IDeepTweakEnvironment? environment = null)
    {
        BackupPath = string.IsNullOrWhiteSpace(backupPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "deep-tweaks-backup.json")
            : backupPath;
        _env = environment ?? WindowsDeepTweakEnvironment.Instance;
    }

    internal static IReadOnlyList<DeepTweakDefinition> GetCatalog() => Catalog;

    internal bool HasBackup()
    {
        var file = ReadBackupFile();
        return file is not null && file.Items.Count > 0;
    }

    internal List<DeepTweakState> ReadAllStates()
    {
        var list = new List<DeepTweakState>(Catalog.Count);
        foreach (var def in Catalog)
            list.Add(ReadTweakState(def));
        return list;
    }

    internal DeepTweakActionResult ApplyTweak(string id)
    {
        var def = FindDefinition(id);
        if (def is null)
            return new(false, 0, 1, UiText.Pick($"Bilinmeyen ayar: '{id}'.", $"Unknown tweak ID '{id}'."));

        if (def.Id == "mem-disable-paging-exec" && _env.TotalPhysicalMemoryBytes < SixteenGibBytes)
        {
            var gb = Math.Round(_env.TotalPhysicalMemoryBytes / (1024.0 * 1024.0 * 1024.0), 1);
            return new(false, 0, 1, UiText.Pick($"'{def.TitleTr}' atlandı: en az 16 GB RAM gerekir (bu bilgisayarda {gb:0.0} GB).", $"Skipped '{def.TitleEn}': requires >= 16 GB physical RAM (detected {gb:0.0} GB)."));
        }

        if (def.Id == "gpu-hags-on" && _env.ReadGpuScheduling() is { Supported: false })
        {
            return new(false, 0, 1, UiText.Pick($"'{def.TitleTr}' atlandı: ekran kartı ya da sürücüsü desteklemiyor.", $"Skipped '{def.TitleEn}': the graphics card or its driver does not support it."));
        }

        var already = ReadTweakState(def).IsApplied;
        if (already && ReadBackupFile()?.Items.ContainsKey(def.Id) != true)
        {
            // No backup on purpose: it would hold the tweaked values and a revert would change nothing.
            return new(true, 0, 0, UiText.Pick($"'{def.TitleTr}' zaten ayarlıydı; bir şey değiştirilmedi.", $"'{def.TitleEn}' was already set; nothing was changed."));
        }

        if (!already && UnreadablePowerValue(def))
            return new(false, 0, 1, UiText.Pick($"'{def.TitleTr}' uygulanmadı: şu anki güç ayarı okunamadığı için geri alınamazdı.", $"'{def.TitleEn}' was not applied: the current power setting cannot be read, so it could not be undone."));

        EnsureBackupCaptured(def);
        var (ok, detail) = ApplyTweakCore(def);
        if (ok && !ReadTweakState(def).IsApplied)
            (ok, detail) = (false, UiText.Pick("Windows değişikliği tutmadı.", "Windows did not keep the change."));
        RecordAppliedValues(def);

        if (!ok)
            return new(false, 0, 1, UiText.Pick($"'{def.TitleTr}' uygulanamadı: {detail} Değişen bir şey varsa 'Geri al' ile eski haline döner.", $"'{def.TitleEn}' could not be applied: {detail} Whatever did change can be undone with Restore."));

        var restart = def.RequiresRestart ? UiText.Pick(" Bilgisayarı yeniden başlatınca etkili olur.", " Takes effect after a restart.") : string.Empty;
        return new(true, 1, 0, UiText.Pick($"'{def.TitleTr}' uygulandı: {detail}.{restart}", $"'{def.TitleEn}' applied: {detail}.{restart}"));
    }

    private bool UnreadablePowerValue(DeepTweakDefinition def) => def.Id switch
    {
        "cpu-core-parking" => QueryPowerCfgAcIndex(SubProcessorGuid, CoreParkingGuid) is null,
        "input-usb-suspend-off" => QueryPowerCfgAcIndex(UsbSubgroupGuid, UsbSuspendGuid) is null,
        _ => false
    };

    private void RecordAppliedValues(DeepTweakDefinition def)
    {
        var file = ReadBackupFile();
        if (file is null || !file.Items.TryGetValue(def.Id, out var item)) return;
        file.Items[def.Id] = item with { AppliedValues = CaptureBackupForTweak(def).RegistryValues };
        WriteBackupFile(file);
    }

    internal DeepTweakActionResult RevertTweak(string id)
    {
        var def = FindDefinition(id);
        if (def is null)
            return new(false, 0, 1, UiText.Pick($"Bilinmeyen ayar: '{id}'.", $"Unknown tweak ID '{id}'."));

        var restart = def.RequiresRestart ? UiText.Pick(" Bilgisayarı yeniden başlatınca etkili olur.", " Takes effect after a restart.") : string.Empty;
        var backupFile = ReadBackupFile();
        if (backupFile is not null && backupFile.Items.TryGetValue(def.Id, out var backupItem))
        {
            var (ok, msg) = RestoreBackupItem(backupItem);
            if (ok)
            {
                backupFile.Items.Remove(def.Id);
                WriteBackupFile(backupFile);
                return new(true, 1, 0, UiText.Pick($"'{def.TitleTr}' önceki değerlerine döndü.{restart}", $"'{def.TitleEn}' is back to its earlier values.{restart}"));
            }
            return new(false, 0, 1, UiText.Pick($"'{def.TitleTr}' tam olarak geri alınamadı: {msg}", $"Could not fully revert '{def.TitleEn}': {msg}"));
        }

        if (ReadTweakState(def).ByWindows)
        {
            return new(true, 0, 0, UiText.Pick(
                $"'{def.TitleTr}' bu bilgisayarda Windows'un kendi ayarı. Uygulama bir şey değiştirmediği için geri alınacak bir şey yok.",
                $"'{def.TitleEn}' is how Windows itself is set on this PC. The app changed nothing, so there is nothing to undo."));
        }

        var (defOk, defMsg) = RevertToWindowsDefaultCore(def);
        if (defOk && ReadTweakState(def) is { IsApplied: true, ByWindows: false })
            (defOk, defMsg) = (false, UiText.Pick("Windows değişikliği tutmadı.", "Windows did not keep the change."));
        return defOk
            ? new(true, 1, 0, UiText.Pick($"'{def.TitleTr}' için yedek yoktu; Windows varsayılanına döndürüldü.{restart}", $"There was no backup for '{def.TitleEn}'; it was set to the Windows default.{restart}"))
            : new(false, 0, 1, UiText.Pick($"'{def.TitleTr}' geri alınamadı: {defMsg}", $"Failed to revert '{def.TitleEn}': {defMsg}"));
    }

    internal DeepTweakActionResult ApplyPreset(string presetName)
    {
        var normalized = (presetName ?? string.Empty).Trim().ToLowerInvariant();
        IReadOnlyList<DeepTweakDefinition> targets = normalized switch
        {
            "safe" => Catalog.Where(d => d.InSafePreset).ToList(),
            "gaming" => Catalog.Where(d => d.InGamingPreset).ToList(),
            _ => []
        };

        if (targets.Count == 0)
            return new(false, 0, 0, UiText.Pick($"Bilinmeyen profil: '{presetName}'.", $"Unknown preset '{presetName}'."));

        var applied = 0;
        var already = 0;
        var restart = false;
        var notes = new List<string>();

        foreach (var def in targets)
        {
            var res = ApplyTweak(def.Id);
            if (!res.Success) notes.Add(res.Summary);
            else if (res.AppliedCount == 0) already++;
            else
            {
                applied++;
                restart |= def.RequiresRestart;
            }
        }

        var summary = UiText.Pick(
            $"{applied} ayar uygulandı, {already} tanesi zaten ayarlıydı, {notes.Count} tanesi uygulanamadı.",
            $"{applied} settings applied, {already} were already set, {notes.Count} could not be applied.");
        if (restart)
            summary += " " + UiText.Pick("Bazıları bilgisayarı yeniden başlatınca etkili olur.", "Some take effect after a restart.");
        if (notes.Count > 0)
            summary += " " + string.Join(" ", notes);

        return new(applied + already > 0 || notes.Count == 0, applied, notes.Count, summary);
    }

    internal DeepTweakActionResult RestoreAllBackups()
    {
        var backupFile = ReadBackupFile();
        if (backupFile is null || backupFile.Items.Count == 0)
            return new(false, 0, 0, UiText.Pick("Kayıtlı ince ayar yedeği yok.", "No saved deep-tweak backups found."));

        var restored = 0;
        var restart = false;
        var notes = new List<string>();

        foreach (var (id, item) in backupFile.Items.ToList())
        {
            var (ok, message) = RestoreBackupItem(item);
            var def = FindDefinition(id);
            if (ok)
            {
                restored++;
                restart |= def?.RequiresRestart == true;
                backupFile.Items.Remove(id);
            }
            else
            {
                notes.Add($"'{(def is null ? id : UiText.Pick(def.TitleTr, def.TitleEn))}': {message}");
            }
        }

        WriteBackupFile(backupFile);

        var summary = UiText.Pick($"{restored} ayar önceki değerlerine döndü.", $"{restored} settings are back to their earlier values.");
        if (restart)
            summary += " " + UiText.Pick("Bazıları bilgisayarı yeniden başlatınca etkili olur.", "Some take effect after a restart.");
        if (notes.Count > 0)
            summary += " " + UiText.Pick($"{notes.Count} ayar geri alınamadı, yedekleri duruyor: ", $"{notes.Count} could not be restored, their backups are kept: ") + string.Join(" ", notes);

        return new(notes.Count == 0 && restored > 0, restored, notes.Count, summary);
    }

    internal DeepTweakBackupFile? ReadBackupFile()
    {
        try
        {
            if (!File.Exists(BackupPath)) return null;
            using var stream = File.OpenRead(BackupPath);
            return JsonSerializer.Deserialize<DeepTweakBackupFile>(stream, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void WriteBackupFile(DeepTweakBackupFile data)
    {
        var dir = Path.GetDirectoryName(BackupPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = BackupPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data with { UpdatedAt = DateTimeOffset.UtcNow }, JsonOptions);
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, BackupPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
        }
    }

    private void EnsureBackupCaptured(DeepTweakDefinition def)
    {
        var file = ReadBackupFile() ?? new DeepTweakBackupFile(DateTimeOffset.UtcNow, new(StringComparer.OrdinalIgnoreCase));
        if (file.Items.TryGetValue(def.Id, out var existing))
        {
            existing = KeepNewerUserValues(def, file, existing);
            CaptureAdditionalPowerScheme(def, file, existing);
            return;
        }

        var item = CaptureBackupForTweak(def);
        file.Items[def.Id] = item;
        WriteBackupFile(file);
    }

    // A value that no longer is what the tweak left behind was changed by the user or Windows since:
    // that is the value a revert has to bring back.
    private DeepTweakBackupItem KeepNewerUserValues(DeepTweakDefinition def, DeepTweakBackupFile file, DeepTweakBackupItem existing)
    {
        if (existing.AppliedValues is not { } applied) return existing;

        static bool SameSlot(RegistryBackupEntry a, RegistryBackupEntry b) =>
            a.LocalMachine == b.LocalMachine &&
            string.Equals(a.SubKey, b.SubKey, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.ValueName, b.ValueName, StringComparison.OrdinalIgnoreCase);

        var values = existing.RegistryValues.ToList();
        foreach (var now in CaptureBackupForTweak(def).RegistryValues)
        {
            var left = applied.FirstOrDefault(a => SameSlot(a, now));
            if (left is not null && left.Existed == now.Existed && left.PreviousValue == now.PreviousValue) continue;

            var index = values.FindIndex(v => SameSlot(v, now));
            if (index < 0) values.Add(now);        // a network adapter that was not there before
            else if (left is not null) values[index] = now;
        }

        var merged = existing with { RegistryValues = values };
        file.Items[def.Id] = merged;
        WriteBackupFile(file);
        return merged;
    }

    // Re-applying after the user switched power plans changes that plan too, so remember its value as well.
    private void CaptureAdditionalPowerScheme(DeepTweakDefinition def, DeepTweakBackupFile file, DeepTweakBackupItem existing)
    {
        var scheme = _env.GetActivePowerScheme()?.ToString("D");
        var recorded = existing.CommandStates.Where(c => c.Kind == "powercfg-ac" && c.SchemeGuid is not null).ToList();
        if (scheme is null || recorded.Count == 0 ||
            recorded.Any(c => string.Equals(c.SchemeGuid, scheme, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        existing.CommandStates.AddRange(CaptureBackupForTweak(def).CommandStates.Where(c => c.Kind == "powercfg-ac"));
        WriteBackupFile(file);
    }

    private DeepTweakBackupItem CaptureBackupForTweak(DeepTweakDefinition def)
    {
        var regEntries = new List<RegistryBackupEntry>();
        var cmdEntries = new List<CommandBackupEntry>();

        void SnapshotReg(bool lm, string subKey, string valName)
        {
            var (exists, val, kind) = _env.ReadRegistry(lm, subKey, valName);
            regEntries.Add(new RegistryBackupEntry(
                lm,
                subKey,
                valName,
                kind.ToString(),
                exists,
                exists ? FormatRegistryValue(val, kind) : null));
        }

        switch (def.Id)
        {
            case "cpu-priority-sep":
                SnapshotReg(true, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation");
                break;
            case "cpu-core-parking":
                cmdEntries.Add(new("powercfg-ac", $"{SubProcessorGuid}|{CoreParkingGuid}",
                    QueryPowerCfgAcIndex(SubProcessorGuid, CoreParkingGuid)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                    _env.GetActivePowerScheme()?.ToString("D")));
                break;
            case "cpu-mmcss-games":
                SnapshotReg(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness");
                SnapshotReg(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority");
                SnapshotReg(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority");
                SnapshotReg(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category");
                SnapshotReg(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "SFIO Priority");
                break;
            case "cpu-power-throttling":
                SnapshotReg(true, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff");
                break;
            case "gpu-gamedvr-off":
                SnapshotReg(false, @"System\GameConfigStore", "GameDVR_Enabled");
                SnapshotReg(false, @"System\GameConfigStore", "GameDVR_FSEBehaviorMode");
                SnapshotReg(false, @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled");
                break;
            case "gpu-hags-on":
                SnapshotReg(true, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
                break;
            case "gpu-mpo-off":
                SnapshotReg(true, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode");
                break;
            case "net-throttling-off":
                SnapshotReg(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex");
                break;
            case "net-qos-zero":
                SnapshotReg(true, @"SOFTWARE\Policies\Microsoft\Windows\Psched", "NonBestEffortLimit");
                break;
            case "net-nagle-off":
                foreach (var iface in _env.GetActiveTcpIpInterfaceSubKeys())
                {
                    SnapshotReg(true, iface, "TcpAckFrequency");
                    SnapshotReg(true, iface, "TCPNoDelay");
                }
                break;
            case "storage-ntfs-lastaccess":
                SnapshotReg(true, @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate");
                break;
            case "mem-disable-paging-exec":
                SnapshotReg(true, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisablePagingExecutive");
                break;
            case "storage-hibernation-off":
            {
                var enabled = ReadHibernationEnabled();
                cmdEntries.Add(new("powercfg-hibernate", "hibernate", enabled ? "on" : "off"));
                break;
            }
            case "svc-telemetry-slim":
                foreach (var (svc, _) in TelemetrySlimServices)
                {
                    SnapshotReg(true, ServicesSubKey + svc, "Start");
                    SnapshotReg(true, ServicesSubKey + svc, DelayedStart);
                    cmdEntries.Add(new("service-running", svc, _env.Services.IsRunning(svc) == true ? "1" : "0"));
                }
                break;
            case "svc-bg-uwp-off":
                SnapshotReg(false, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled");
                SnapshotReg(false, @"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle");
                break;
            case "svc-sysmain-manual":
                SnapshotReg(true, ServicesSubKey + "SysMain", "Start");
                SnapshotReg(true, ServicesSubKey + "SysMain", DelayedStart);
                cmdEntries.Add(new("service-running", "SysMain", _env.Services.IsRunning("SysMain") == true ? "1" : "0"));
                break;
            case "input-usb-suspend-off":
                cmdEntries.Add(new("powercfg-ac", $"{UsbSubgroupGuid}|{UsbSuspendGuid}",
                    QueryPowerCfgAcIndex(UsbSubgroupGuid, UsbSuspendGuid)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                    _env.GetActivePowerScheme()?.ToString("D")));
                break;
            case "input-raw-mouse":
                SnapshotReg(false, @"Control Panel\Mouse", "MouseSpeed");
                SnapshotReg(false, @"Control Panel\Mouse", "MouseThreshold1");
                SnapshotReg(false, @"Control Panel\Mouse", "MouseThreshold2");
                break;
            case "visual-animations-slim":
                SnapshotReg(false, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency");
                SnapshotReg(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting");
                SnapshotReg(false, @"Control Panel\Desktop\WindowMetrics", "MinAnimate");
                break;
        }

        return new DeepTweakBackupItem(def.Id, DateTimeOffset.UtcNow, regEntries, cmdEntries);
    }

    private (bool Success, string Detail) ApplyTweakCore(DeepTweakDefinition def)
    {
        bool WriteDword(bool lm, string subKey, string valName, int val, List<string> errors)
        {
            if (_env.TryWriteRegistry(lm, subKey, valName, val, RegistryValueKind.DWord, out var err))
                return true;
            if (!string.IsNullOrWhiteSpace(err)) errors.Add(err);
            return false;
        }

        bool WriteString(bool lm, string subKey, string valName, string val, List<string> errors)
        {
            if (_env.TryWriteRegistry(lm, subKey, valName, val, RegistryValueKind.String, out var err))
                return true;
            if (!string.IsNullOrWhiteSpace(err)) errors.Add(err);
            return false;
        }

        var errors = new List<string>();
        switch (def.Id)
        {
            case "cpu-priority-sep":
                return WriteDword(true, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 0x26, errors)
                    ? (true, "Win32PrioritySeparation = 0x26")
                    : (false, string.Join("; ", errors));

            case "cpu-core-parking":
                return SetPowerCfgAcIndex(SubProcessorGuid, CoreParkingGuid, 100);

            case "cpu-mmcss-games":
            {
                const string mmcss = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
                const string games = mmcss + @"\Tasks\Games";
                var ok = WriteDword(true, mmcss, "SystemResponsiveness", 10, errors)
                      & WriteDword(true, games, "GPU Priority", 8, errors)
                      & WriteDword(true, games, "Priority", 6, errors)
                      & WriteString(true, games, "Scheduling Category", "High", errors)
                      & WriteString(true, games, "SFIO Priority", "High", errors);
                return ok ? (true, UiText.Pick("MMCSS oyun önceliği yüksek", "MMCSS Games High Priority")) : (false, string.Join("; ", errors));
            }

            case "cpu-power-throttling":
                return WriteDword(true, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1, errors)
                    ? (true, "PowerThrottlingOff = 1")
                    : (false, string.Join("; ", errors));

            case "gpu-gamedvr-off":
            {
                var ok = WriteDword(false, @"System\GameConfigStore", "GameDVR_Enabled", 0, errors)
                      & WriteDword(false, @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", 2, errors)
                      & WriteDword(false, @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, errors);
                return ok ? (true, "GameDVR disabled") : (false, string.Join("; ", errors));
            }

            case "gpu-hags-on":
                return WriteDword(true, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, errors)
                    ? (true, UiText.Pick("HwSchMode = 2 (yeniden başlatma gerekli)", "HwSchMode = 2 (reboot required)"))
                    : (false, string.Join("; ", errors));

            case "gpu-mpo-off":
                return WriteDword(true, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5, errors)
                    ? (true, UiText.Pick("OverlayTestMode = 5 (yeniden başlatma gerekli)", "OverlayTestMode = 5 (reboot required)"))
                    : (false, string.Join("; ", errors));

            case "net-throttling-off":
                return WriteDword(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), errors)
                    ? (true, "NetworkThrottlingIndex = 0xFFFFFFFF")
                    : (false, string.Join("; ", errors));

            case "net-qos-zero":
                return WriteDword(true, @"SOFTWARE\Policies\Microsoft\Windows\Psched", "NonBestEffortLimit", 0, errors)
                    ? (true, "NonBestEffortLimit = 0")
                    : (false, string.Join("; ", errors));

            case "net-nagle-off":
            {
                var ifaces = _env.GetActiveTcpIpInterfaceSubKeys();
                if (ifaces.Count == 0)
                    return (false, UiText.Pick("Etkin IPv4 ağ bağdaştırıcısı yok.", "No active IPv4 network interface found."));
                var ok = true;
                foreach (var iface in ifaces)
                {
                    ok &= WriteDword(true, iface, "TcpAckFrequency", 1, errors);
                    ok &= WriteDword(true, iface, "TCPNoDelay", 1, errors);
                }
                return ok ? (true, UiText.Pick($"{ifaces.Count} etkin IPv4 bağdaştırıcısına uygulandı", $"Applied to {ifaces.Count} active IPv4 adapter(s)")) : (false, string.Join("; ", errors));
            }

            case "storage-ntfs-lastaccess":
            {
                if (WriteDword(true, @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate", NtfsLastAccessUserDisabled, errors))
                    return (true, "NtfsDisableLastAccessUpdate = 0x80000001");

                var (ok, _, err) = _env.RunSystemExe("fsutil.exe", ["behavior", "set", "disablelastaccess", "1"]);
                return ok ? (true, "NTFS disablelastaccess = 1") : (false, string.IsNullOrWhiteSpace(err) ? string.Join("; ", errors) : err.Trim());
            }

            case "mem-disable-paging-exec":
                return WriteDword(true, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisablePagingExecutive", 1, errors)
                    ? (true, UiText.Pick("DisablePagingExecutive = 1 (yeniden başlatma gerekli)", "DisablePagingExecutive = 1 (reboot required)"))
                    : (false, string.Join("; ", errors));

            case "storage-hibernation-off":
            {
                var (ok, _, err) = _env.RunSystemExe("powercfg.exe", ["-h", "off"]);
                return ok ? (true, UiText.Pick("Hazırda bekletme kapatıldı (hiberfil.sys silindi)", "Hibernation disabled (hiberfil.sys removed)")) : (false, string.IsNullOrWhiteSpace(err) ? "powercfg -h off failed." : err.Trim());
            }

            case "svc-telemetry-slim":
                return SlimServices(TelemetrySlimServices);

            case "svc-bg-uwp-off":
            {
                var ok = WriteDword(false, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, errors)
                      & WriteDword(false, @"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", 0, errors);
                return ok ? (true, UiText.Pick("Mağaza uygulamalarının arka planda çalışması kapatıldı", "Background UWP apps disabled")) : (false, string.Join("; ", errors));
            }

            case "svc-sysmain-manual":
                return SlimServices([("SysMain", 3)]);

            case "input-usb-suspend-off":
                return SetPowerCfgAcIndex(UsbSubgroupGuid, UsbSuspendGuid, 0);

            case "input-raw-mouse":
            {
                var ok = WriteString(false, @"Control Panel\Mouse", "MouseSpeed", "0", errors)
                      & WriteString(false, @"Control Panel\Mouse", "MouseThreshold1", "0", errors)
                      & WriteString(false, @"Control Panel\Mouse", "MouseThreshold2", "0", errors);
                _ = _env.ApplyMouseAccelerationLive(0, 0, 0);
                return ok ? (true, UiText.Pick("Fare hızlandırması kapatıldı (1:1)", "Raw 1:1 mouse input applied")) : (false, string.Join("; ", errors));
            }

            case "visual-animations-slim":
            {
                var ok = WriteDword(false, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, errors)
                      & WriteDword(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 3, errors)
                      & WriteString(false, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0", errors);
                _env.ApplyVisualEffectsLive(animateWindows: false);
                return ok ? (true, UiText.Pick("Animasyon ve saydamlık azaltıldı (ClearType açık)", "Animations & transparency slimmed (ClearType kept)")) : (false, string.Join("; ", errors));
            }

            default:
                return (false, "Unsupported tweak ID.");
        }
    }

    /// <summary>Sets the start type and stops the service now. A service is never moved to a less restricted type.</summary>
    private (bool Success, string Detail) SlimServices(IReadOnlyList<(string ServiceName, int TargetStart)> targets)
    {
        var services = _env.Services;
        var installed = 0;
        var stopped = 0;
        var failed = new List<string>();
        var stillRunning = new List<string>();

        foreach (var (name, target) in targets)
        {
            if (ProtectedServices.Contains(name) || services.StartType(name) is not { } current) continue;
            installed++;
            if (current < target && services.SetStart(name, target) is { Ok: false } set)
            {
                failed.Add($"{name}: {set.Error}");
                continue;
            }

            if (services.IsRunning(name) != true) continue;
            if (services.Stop(name).Ok) stopped++;
            else stillRunning.Add(name);
        }

        if (installed == 0)
            return (false, UiText.Pick("Bu hizmetler bu bilgisayarda yok.", "These services are not on this PC."));

        var detail = UiText.Pick($"{installed - failed.Count} hizmet ayarlandı, {stopped} tanesi durduruldu", $"{installed - failed.Count} services set, {stopped} stopped");
        if (stillRunning.Count > 0)
            detail += UiText.Pick($"; {string.Join(", ", stillRunning)} şimdi durmadı, yeniden başlatınca devre dışı kalır", $"; {string.Join(", ", stillRunning)} did not stop now and stays off after a restart");
        if (failed.Count > 0)
            return (false, detail + ". " + string.Join("; ", failed));
        return (true, detail);
    }

    private const string ServicesSubKey = @"SYSTEM\CurrentControlSet\Services\";

    private const string DelayedStart = "DelayedAutostart";

    private static bool IsServiceStart(RegistryBackupEntry entry) => IsServiceValue(entry, "Start");

    private static bool IsServiceValue(RegistryBackupEntry entry, string valueName) =>
        entry.LocalMachine && entry.ValueName == valueName &&
        entry.SubKey.StartsWith(ServicesSubKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Through the service manager, so that it applies now. A service that did not exist is left alone.
    /// Backups from before 1.5 do not say whether the start was delayed; then what the service has now is kept.
    /// </summary>
    private (bool Ok, string Error) RestoreService(RegistryBackupEntry start, RegistryBackupEntry? delayed)
    {
        if (!start.Existed || !int.TryParse(start.PreviousValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var type))
            return (true, string.Empty);

        var set = _env.Services.SetStart(start.SubKey[ServicesSubKey.Length..], type, delayed is null ? null : delayed.Existed && delayed.PreviousValue == "1");
        if (!set.Ok || delayed is null || Restored(delayed)) return set;

        // "Off" and "not there" mean the same to Windows; this only puts the value back as it was written.
        string? error;
        var ok = delayed.Existed && int.TryParse(delayed.PreviousValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var flag)
            ? _env.TryWriteRegistry(true, delayed.SubKey, delayed.ValueName, flag, RegistryValueKind.DWord, out error)
            : _env.TryDeleteRegistryValue(true, delayed.SubKey, delayed.ValueName, out error);
        return (ok, error ?? string.Empty);
    }

    private bool Restored(RegistryBackupEntry entry)
    {
        var (exists, value, kind) = _env.ReadRegistry(entry.LocalMachine, entry.SubKey, entry.ValueName);
        return !entry.Existed || entry.PreviousValue is null
            ? !exists
            : exists && FormatRegistryValue(value, kind) == entry.PreviousValue;
    }

    /// <summary>
    /// The backup file can be edited by any program of the user, so it may only name the values
    /// the tweak itself changes. Otherwise a restore could write anywhere in the registry.
    /// </summary>
    private bool HasOnlyOwnValues(DeepTweakBackupItem item)
    {
        if (FindDefinition(item.TweakId) is not { } def || item.RegistryValues is null || item.CommandStates is null) return false;
        var own = CaptureBackupForTweak(def);
        return item.RegistryValues.All(r =>
                   own.RegistryValues.Any(o => o.LocalMachine == r.LocalMachine && Same(o.SubKey, r.SubKey) && Same(o.ValueName, r.ValueName)) ||
                   (def.Id == "net-nagle-off" && IsNagleValue(r))) &&
               item.CommandStates.All(c => own.CommandStates.Any(o => o.Kind == c.Kind && Same(o.Key, c.Key)));

        static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // The adapter of the backup may be unplugged by now.
        static bool IsNagleValue(RegistryBackupEntry r) =>
            r.LocalMachine && r.SubKey is not null &&
            r.SubKey.StartsWith(TcpInterfacesSubKey, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(r.SubKey[TcpInterfacesSubKey.Length..], "B", out _) &&
            (Same(r.ValueName, "TcpAckFrequency") || Same(r.ValueName, "TCPNoDelay"));
    }

    private const string TcpInterfacesSubKey = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";

    private (bool Success, string Detail) RestoreBackupItem(DeepTweakBackupItem item)
    {
        if (!HasOnlyOwnValues(item))
        {
            return (false, UiText.Pick(
                "yedekte bu ayara ait olmayan bir kayıt var; hiçbir şey değiştirilmedi",
                "the backup holds an entry that does not belong to this tweak; nothing was changed"));
        }

        var okAll = true;
        var errors = new List<string>();

        foreach (var reg in item.RegistryValues)
        {
            if (IsServiceStart(reg))
            {
                var delayed = item.RegistryValues.FirstOrDefault(r => IsServiceValue(r, DelayedStart) && r.SubKey == reg.SubKey);
                if (RestoreService(reg, delayed) is { Ok: false } set)
                {
                    okAll = false;
                    errors.Add($"{reg.SubKey[ServicesSubKey.Length..]}: {set.Error}");
                }
                continue;
            }
            if (IsServiceValue(reg, DelayedStart)) continue; // goes with "Start"

            if (!reg.Existed || reg.PreviousValue is null)
            {
                if (!_env.TryDeleteRegistryValue(reg.LocalMachine, reg.SubKey, reg.ValueName, out var err))
                {
                    okAll = false;
                    if (!string.IsNullOrWhiteSpace(err)) errors.Add(err);
                }
                continue;
            }

            var kind = Enum.TryParse<RegistryValueKind>(reg.ValueKind, out var parsedKind)
                ? parsedKind
                : RegistryValueKind.DWord;

            object restoredVal = kind == RegistryValueKind.DWord && int.TryParse(reg.PreviousValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv)
                ? iv
                : reg.PreviousValue;

            if (!_env.TryWriteRegistry(reg.LocalMachine, reg.SubKey, reg.ValueName, restoredVal, kind, out var wErr))
            {
                okAll = false;
                if (!string.IsNullOrWhiteSpace(wErr)) errors.Add(wErr);
            }
        }

        if (item.TweakId == "input-raw-mouse" && okAll)
        {
            var t1 = ReadMouseInt(item.RegistryValues, "MouseThreshold1", 6);
            var t2 = ReadMouseInt(item.RegistryValues, "MouseThreshold2", 10);
            var sp = ReadMouseInt(item.RegistryValues, "MouseSpeed", 1);
            _ = _env.ApplyMouseAccelerationLive(t1, t2, sp);
        }

        foreach (var cmd in item.CommandStates)
        {
            if (cmd.Kind == "service-running")
            {
                if (cmd.PreviousValue == "1" && _env.Services.IsRunning(cmd.Key) != true &&
                    _env.Services.Start(cmd.Key) is { Ok: false } start)
                {
                    okAll = false;
                    errors.Add($"{cmd.Key}: {start.Error}");
                }
            }
            else if (cmd.Kind == "powercfg-ac")
            {
                var parts = cmd.Key.Split('|');
                if (parts.Length == 2 && int.TryParse(cmd.PreviousValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
                {
                    var (cmdOk, cmdMsg) = Guid.TryParse(cmd.SchemeGuid, out var scheme)
                        ? SetPowerCfgAcIndex(scheme, parts[0], parts[1], idx)
                        : SetPowerCfgAcIndex(parts[0], parts[1], idx);
                    if (!cmdOk) { okAll = false; errors.Add(cmdMsg); }
                }
            }
            else if (cmd.Kind == "fsutil-lastaccess")
            {
                var mode = cmd.PreviousValue is "0" or "1" or "2" or "3" ? cmd.PreviousValue : "2";
                var (cmdOk, _, cmdErr) = _env.RunSystemExe("fsutil.exe", ["behavior", "set", "disablelastaccess", mode]);
                if (!cmdOk) { okAll = false; errors.Add(cmdErr); }
            }
            else if (cmd.Kind == "powercfg-hibernate")
            {
                var flag = string.Equals(cmd.PreviousValue, "on", StringComparison.OrdinalIgnoreCase) ? "on" : "off";
                var (cmdOk, _, cmdErr) = _env.RunSystemExe("powercfg.exe", ["-h", flag]);
                if (!cmdOk) { okAll = false; errors.Add(cmdErr); }
            }
        }

        var unchanged = item.RegistryValues.Where(r => !(IsServiceStart(r) && !r.Existed) && !Restored(r)).Select(r => r.ValueName).ToList();
        if (unchanged.Count > 0)
        {
            okAll = false;
            errors.Add(UiText.Pick($"Geri dönmeyen değerler: {string.Join(", ", unchanged)}", $"Values that did not come back: {string.Join(", ", unchanged)}"));
        }

        if (item.TweakId == "visual-animations-slim" && okAll)
        {
            var animate = item.RegistryValues.FirstOrDefault(r => r.ValueName == "MinAnimate");
            _env.ApplyVisualEffectsLive(animate?.PreviousValue != "0");
        }

        return okAll ? (true, UiText.Pick("Eski değerler geri yüklendi", "Restored original values")) : (false, string.Join("; ", errors));
    }

    private static readonly (string ServiceName, int DefaultStart)[] TelemetryDefaultServices =
    [
        ("DiagTrack", 2),
        ("dmwappushservice", 3),
        ("MapsBroker", 2),
        ("Fax", 3),
        ("RemoteRegistry", 4),
        ("RetailDemo", 3),
        ("WerSvc", 3)
    ];

    private Func<string?> Dword(bool lm, string subKey, string name, int value) => () =>
        _env.TryWriteRegistry(lm, subKey, name, value, RegistryValueKind.DWord, out var error) ? null : error ?? name;

    private Func<string?> Text(bool lm, string subKey, string name, string value) => () =>
        _env.TryWriteRegistry(lm, subKey, name, value, RegistryValueKind.String, out var error) ? null : error ?? name;

    private Func<string?> Removed(bool lm, string subKey, string name) => () =>
        _env.TryDeleteRegistryValue(lm, subKey, name, out var error) ? null : error ?? name;

    private static (bool Success, string Detail) Defaults(params Func<string?>[] changes)
    {
        var errors = changes.Select(change => change()).Where(error => error is not null).ToList();
        return (errors.Count == 0, string.Join("; ", errors));
    }

    private (bool Success, string Detail) RevertToWindowsDefaultCore(DeepTweakDefinition def)
    {
        var errors = new List<string>();
        switch (def.Id)
        {
            case "cpu-priority-sep":
                return _env.TryWriteRegistry(true, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 2, RegistryValueKind.DWord, out var e1)
                    ? (true, "Win32PrioritySeparation = 2") : (false, e1 ?? "Failed");
            case "cpu-core-parking":
                return ReadPowerDefault(SubProcessorGuid, CoreParkingGuid) is { } parking
                    ? SetPowerCfgAcIndex(SubProcessorGuid, CoreParkingGuid, parking)
                    : (false, UiText.Pick("Windows'un varsayılan değeri okunamadı.", "The Windows default could not be read."));
            case "cpu-power-throttling":
                return _env.TryDeleteRegistryValue(true, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", out var e2)
                    ? (true, "PowerThrottlingOff removed") : (false, e2 ?? "Failed");
            case "gpu-mpo-off":
                return _env.TryDeleteRegistryValue(true, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", out var e3)
                    ? (true, "OverlayTestMode removed") : (false, e3 ?? "Failed");
            case "net-throttling-off":
                return _env.TryWriteRegistry(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", 10, RegistryValueKind.DWord, out var e4)
                    ? (true, "NetworkThrottlingIndex = 10") : (false, e4 ?? "Failed");
            case "net-qos-zero":
                return _env.TryDeleteRegistryValue(true, @"SOFTWARE\Policies\Microsoft\Windows\Psched", "NonBestEffortLimit", out var e5)
                    ? (true, "NonBestEffortLimit removed") : (false, e5 ?? "Failed");
            case "storage-ntfs-lastaccess":
            {
                if (_env.TryWriteRegistry(true, @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate", NtfsLastAccessSystemManaged, RegistryValueKind.DWord, out var regErr))
                    return (true, "NtfsDisableLastAccessUpdate = 0x80000002");

                var (ok, _, err) = _env.RunSystemExe("fsutil.exe", ["behavior", "set", "disablelastaccess", "2"]);
                return ok ? (true, "disablelastaccess = 2") : (false, string.IsNullOrWhiteSpace(err) ? (regErr ?? "Failed") : err);
            }
            case "mem-disable-paging-exec":
                return _env.TryWriteRegistry(true, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisablePagingExecutive", 0, RegistryValueKind.DWord, out var e6)
                    ? (true, "DisablePagingExecutive = 0") : (false, e6 ?? "Failed");
            case "storage-hibernation-off":
            {
                var (ok, _, err) = _env.RunSystemExe("powercfg.exe", ["-h", "on"]);
                return ok ? (true, "Hibernation enabled") : (false, err);
            }
            case "svc-sysmain-manual":
            {
                // Through the service manager, and started: otherwise it would stay off until the next restart.
                var set = _env.Services.SetStart("SysMain", 2);
                if (!set.Ok) return (false, $"SysMain: {set.Error}");
                var started = _env.Services.Start("SysMain");
                return started.Ok ? (true, "SysMain = Automatic (2)") : (false, $"SysMain: {started.Error}");
            }
            case "input-usb-suspend-off":
                return SetPowerCfgAcIndex(UsbSubgroupGuid, UsbSuspendGuid, 1);
            case "input-raw-mouse":
            {
                var ok = _env.TryWriteRegistry(false, @"Control Panel\Mouse", "MouseSpeed", "1", RegistryValueKind.String, out var m1)
                      & _env.TryWriteRegistry(false, @"Control Panel\Mouse", "MouseThreshold1", "6", RegistryValueKind.String, out var m2)
                      & _env.TryWriteRegistry(false, @"Control Panel\Mouse", "MouseThreshold2", "10", RegistryValueKind.String, out var m3);
                _ = _env.ApplyMouseAccelerationLive(6, 10, 1);
                if (!ok) errors.AddRange(new[] { m1, m2, m3 }.Where(s => !string.IsNullOrWhiteSpace(s))!);
                return ok ? (true, UiText.Pick("Windows'un varsayılan fare ayarı geri yüklendi", "Default Windows mouse curve restored")) : (false, string.Join("; ", errors));
            }
            case "cpu-mmcss-games":
            {
                const string mmcss = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
                const string games = mmcss + @"\Tasks\Games";
                return Defaults(
                    Dword(true, mmcss, "SystemResponsiveness", 20),
                    Dword(true, games, "GPU Priority", 8),
                    Dword(true, games, "Priority", 2),
                    Text(true, games, "Scheduling Category", "Medium"),
                    Text(true, games, "SFIO Priority", "Normal"));
            }
            case "gpu-gamedvr-off":
                return Defaults(
                    Dword(false, @"System\GameConfigStore", "GameDVR_Enabled", 1),
                    Removed(false, @"System\GameConfigStore", "GameDVR_FSEBehaviorMode"),
                    Dword(false, @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 1));
            case "gpu-hags-on":
                return Defaults(Removed(true, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"));
            case "net-nagle-off":
                return Defaults(_env.GetActiveTcpIpInterfaceSubKeys()
                    .SelectMany(i => new[] { Removed(true, i, "TcpAckFrequency"), Removed(true, i, "TCPNoDelay") })
                    .ToArray());
            case "svc-telemetry-slim":
            {
                var failed = new List<string>();
                foreach (var (name, start) in TelemetryDefaultServices)
                {
                    if (_env.Services.StartType(name) is null) continue;
                    if (_env.Services.SetStart(name, start) is { Ok: false } set) failed.Add($"{name}: {set.Error}");
                }
                return failed.Count == 0 ? (true, string.Empty) : (false, string.Join("; ", failed));
            }
            case "svc-bg-uwp-off":
                return Defaults(
                    Removed(false, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled"),
                    Removed(false, @"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle"));
            case "visual-animations-slim":
            {
                var result = Defaults(
                    Dword(false, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1),
                    Dword(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 0),
                    Text(false, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "1"));
                _env.ApplyVisualEffectsLive(animateWindows: true);
                return result;
            }
            default:
                return (false, UiText.Pick("Bu ayarın yedeği yok.", "No backup found for this tweak."));
        }
    }

    private DeepTweakState ReadTweakState(DeepTweakDefinition def)
    {
        switch (def.Id)
        {
            case "cpu-priority-sep":
            {
                var v = ReadDwordOrNull(true, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation");
                return new(def, v is 0x26 or 0x2A, v is null ? "Default" : $"0x{v.Value:X}");
            }
            case "cpu-core-parking":
            {
                var ac = QueryPowerCfgAcIndex(SubProcessorGuid, CoreParkingGuid);
                var byWindows = ac == 100 && !HasBackupFor(def.Id) && ReadPowerDefault(SubProcessorGuid, CoreParkingGuid) == 100;
                return new(def, ac == 100, ac is null ? "AC Default" : UiText.Pick($"Prizde çekirdeklerin en az %{ac} kadarı açık", $"At least {ac}% of the cores stay on (AC)"), byWindows);
            }
            case "cpu-mmcss-games":
            {
                var sr = ReadDwordOrNull(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness");
                var pri = ReadDwordOrNull(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority");
                return new(def, sr is <= 10 && pri >= 6, $"SystemResponsiveness={sr?.ToString() ?? "default"}, Priority={pri?.ToString() ?? "default"}");
            }
            case "cpu-power-throttling":
            {
                var v = ReadDwordOrNull(true, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff");
                return new(def, v == 1, v == 1 ? "Disabled (Off=1)" : "Default");
            }
            case "gpu-gamedvr-off":
            {
                var cap = ReadDwordOrNull(false, @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled");
                var dvr = ReadDwordOrNull(false, @"System\GameConfigStore", "GameDVR_Enabled");
                return new(def, cap == 0 && dvr == 0, $"AppCapture={cap?.ToString() ?? "1"}, GameDVR={dvr?.ToString() ?? "1"}");
            }
            case "gpu-hags-on":
            {
                var hags = HagsState.Resolve(ReadDwordOrNull(true, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"), _env.ReadGpuScheduling());
                return new(def, hags.Enabled == true, ShellHelpers.DescribeHags(hags), hags.ByWindows);
            }
            case "gpu-mpo-off":
            {
                var v = ReadDwordOrNull(true, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode");
                return new(def, v == 5, v == 5 ? UiText.Pick("MPO kapalı (5)", "MPO Disabled (5)") : UiText.Pick("MPO açık (varsayılan)", "MPO Active (Default)"));
            }
            case "net-throttling-off":
            {
                var v = ReadDwordOrNull(true, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex");
                return new(def, v == unchecked((int)0xFFFFFFFF), v is null ? "Default (10)" : $"0x{unchecked((uint)v.Value):X8}");
            }
            case "net-qos-zero":
            {
                var v = ReadDwordOrNull(true, @"SOFTWARE\Policies\Microsoft\Windows\Psched", "NonBestEffortLimit");
                return new(def, v == 0, v is null ? "Default (20%)" : $"{v}%");
            }
            case "net-nagle-off":
            {
                var ifaces = _env.GetActiveTcpIpInterfaceSubKeys();
                if (ifaces.Count == 0) return new(def, false, UiText.Pick("Etkin IPv4 bağdaştırıcısı yok", "No active IPv4 NIC"));
                var allApplied = ifaces.All(i =>
                    ReadDwordOrNull(true, i, "TcpAckFrequency") == 1 &&
                    ReadDwordOrNull(true, i, "TCPNoDelay") == 1);
                return new(def, allApplied, allApplied ? $"Enabled on {ifaces.Count} NIC(s)" : "Default");
            }
            case "storage-ntfs-lastaccess":
            {
                var v = ReadDwordOrNull(true, @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate");
                var mode = v is null ? 2 : (v.Value & 0x3);
                var disabled = mode == 1;
                var detail = mode switch
                {
                    1 => "Disabled (0x80000001)",
                    3 => UiText.Pick("Sistem yönetiyor (kapalı)", "System Managed (Disabled)"),
                    0 => "Enabled (0)",
                    _ => "System Managed (2)"
                };
                return new(def, disabled, detail);
            }
            case "mem-disable-paging-exec":
            {
                var v = ReadDwordOrNull(true, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisablePagingExecutive");
                return new(def, v == 1, v == 1 ? "Locked in RAM (1)" : "Default (0)");
            }
            case "storage-hibernation-off":
            {
                var enabled = ReadHibernationEnabled();
                return new(def, !enabled, enabled ? "Hibernation Enabled (1)" : "Hibernation Off (0)");
            }
            case "svc-telemetry-slim":
            {
                var starts = TelemetrySlimServices
                    .Select(s => (Current: _env.Services.StartType(s.ServiceName), s.TargetStart))
                    .Where(s => s.Current is not null)
                    .ToList();
                var limited = starts.Count(s => s.Current >= s.TargetStart);
                return new(def, starts.Count > 0 && limited == starts.Count,
                    UiText.Pick($"{starts.Count} hizmetten {limited} tanesi sınırlı", $"{limited} of {starts.Count} services limited"));
            }
            case "svc-bg-uwp-off":
            {
                var g = ReadDwordOrNull(false, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled");
                return new(def, g == 1, g == 1 ? "Disabled (1)" : "Allowed (Default)");
            }
            case "svc-sysmain-manual":
            {
                var s = ReadDwordOrNull(true, @"SYSTEM\CurrentControlSet\Services\SysMain", "Start");
                return new(def, s is 3 or 4, s switch { 2 => "Automatic (2)", 3 => "Manual (3)", 4 => "Disabled (4)", _ => "Default" });
            }
            case "input-usb-suspend-off":
            {
                var ac = QueryPowerCfgAcIndex(UsbSubgroupGuid, UsbSuspendGuid);
                return new(def, ac == 0, ac is null ? "AC Default" : ac == 0 ? "Disabled on AC (0)" : $"Enabled on AC ({ac})");
            }
            case "input-raw-mouse":
            {
                var (_, ms, _) = _env.ReadRegistry(false, @"Control Panel\Mouse", "MouseSpeed");
                var isRaw = string.Equals(ms?.ToString()?.Trim(), "0", StringComparison.Ordinal);
                return new(def, isRaw, isRaw ? "Raw 1:1 (MouseSpeed=0)" : $"MouseSpeed={ms ?? "1"}");
            }
            case "visual-animations-slim":
            {
                var tr = ReadDwordOrNull(false, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency");
                var (_, ma, _) = _env.ReadRegistry(false, @"Control Panel\Desktop\WindowMetrics", "MinAnimate");
                var slim = tr == 0 && string.Equals(ma?.ToString()?.Trim(), "0", StringComparison.Ordinal);
                return new(def, slim, slim ? "Slimmed" : "Default Visuals");
            }
            default:
                return new(def, false, "Unknown");
        }
    }

    private int? ReadDwordOrNull(bool localMachine, string subKey, string valueName)
    {
        var (exists, val, _) = _env.ReadRegistry(localMachine, subKey, valueName);
        return exists && TryToInt(val, out var i) ? i : null;
    }

    private bool ReadHibernationEnabled() =>
        WindowsFacts.ReadHibernationEnabled(name => ReadDwordOrNull(true, @"SYSTEM\CurrentControlSet\Control\Power", name));

    private bool HasBackupFor(string id) => ReadBackupFile()?.Items.ContainsKey(id) == true;

    private int? ReadPowerDefault(string subgroupGuid, string settingGuid) =>
        Guid.TryParse(subgroupGuid, out var sub) && Guid.TryParse(settingGuid, out var setting)
            ? _env.ReadPowerAcDefault(sub, setting)
            : null;

    private (bool Success, string Detail) SetPowerCfgAcIndex(string subgroupGuid, string settingGuid, int value)
    {
        if (Guid.TryParse(subgroupGuid, out var sub) && Guid.TryParse(settingGuid, out var setting))
        {
            var (ok, detail) = _env.WritePowerAcIndex(sub, setting, value);
            if (ok) return (true, detail);
        }

        var (ok1, _, err1) = _env.RunSystemExe("powercfg.exe", ["-setacvalueindex", "SCHEME_CURRENT", subgroupGuid, settingGuid, value.ToString(CultureInfo.InvariantCulture)]);
        if (!ok1)
            return (false, string.IsNullOrWhiteSpace(err1) ? UiText.Pick("Fişe takılıyken geçerli güç ayarı değiştirilemedi.", "Failed to update AC power index.") : err1.Trim());

        var (ok2, _, err2) = _env.RunSystemExe("powercfg.exe", ["-setactive", "SCHEME_CURRENT"]);
        return ok2
            ? (true, $"AC index set to {value}")
            : (false, string.IsNullOrWhiteSpace(err2) ? UiText.Pick("Güç planı etkinleştirilemedi.", "Failed to activate power scheme.") : err2.Trim());
    }

    private (bool Success, string Detail) SetPowerCfgAcIndex(Guid scheme, string subgroupGuid, string settingGuid, int value)
    {
        if (Guid.TryParse(subgroupGuid, out var sub) && Guid.TryParse(settingGuid, out var setting))
        {
            var (ok, detail) = _env.WritePowerAcIndex(scheme, sub, setting, value);
            if (ok) return (true, detail);
        }

        var target = scheme.ToString("D");
        var (ok1, _, err1) = _env.RunSystemExe("powercfg.exe", ["-setacvalueindex", target, subgroupGuid, settingGuid, value.ToString(CultureInfo.InvariantCulture)]);
        if (!ok1)
            return (false, string.IsNullOrWhiteSpace(err1) ? UiText.Pick("Fişe takılıyken geçerli güç ayarı değiştirilemedi.", "Failed to update AC power index.") : err1.Trim());

        if (_env.GetActivePowerScheme() != scheme)
            return (true, $"AC index set to {value}");

        var (ok2, _, err2) = _env.RunSystemExe("powercfg.exe", ["-setactive", target]);
        return ok2
            ? (true, $"AC index set to {value}")
            : (false, string.IsNullOrWhiteSpace(err2) ? UiText.Pick("Güç planı etkinleştirilemedi.", "Failed to activate power scheme.") : err2.Trim());
    }

    private int? QueryPowerCfgAcIndex(string subgroupGuid, string settingGuid)
    {
        if (Guid.TryParse(subgroupGuid, out var sub) && Guid.TryParse(settingGuid, out var setting))
            return _env.ReadPowerAcIndex(sub, setting);
        return null;
    }

    private static DeepTweakDefinition? FindDefinition(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : Catalog.FirstOrDefault(d => string.Equals(d.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    private static int ReadMouseInt(List<RegistryBackupEntry> entries, string name, int fallback)
    {
        var match = entries.FirstOrDefault(e => string.Equals(e.ValueName, name, StringComparison.OrdinalIgnoreCase));
        return match is not null && int.TryParse(match.PreviousValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private static bool TryToInt(object? val, out int result)
    {
        result = 0;
        if (val is null) return false;
        if (val is int i) { result = i; return true; }
        try { result = Convert.ToInt32(val, CultureInfo.InvariantCulture); return true; }
        catch { return false; }
    }

    private static string FormatRegistryValue(object? val, RegistryValueKind kind)
    {
        if (val is null) return string.Empty;
        return kind == RegistryValueKind.DWord && TryToInt(val, out var i)
            ? i.ToString(CultureInfo.InvariantCulture)
            : val.ToString() ?? string.Empty;
    }
}
