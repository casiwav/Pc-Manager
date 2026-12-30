using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record TpmReading(bool? Present, string? Version);

internal sealed record DeviceGuardReading(bool VbsRunning, bool MemoryIntegrityRunning);

/// <summary>What the graphics driver reports about hardware-accelerated GPU scheduling right now.</summary>
internal sealed record GpuSchedulingReading(bool Supported, bool Enabled);

/// <param name="Enabled">What is set: the user's choice, else what the driver does by itself. Null when nothing tells.</param>
/// <param name="Supported">False when no graphics card can do it.</param>
/// <param name="RestartPending">The choice differs from what runs now.</param>
/// <param name="ByWindows">On without anybody having set it.</param>
internal sealed record HagsState(bool? Enabled, bool? Supported, bool RestartPending, bool ByWindows)
{
    internal static HagsState Resolve(int? hwSchMode, GpuSchedulingReading? driver)
    {
        bool? chosen = hwSchMode switch { 2 => true, 1 => false, _ => null };
        if (driver is { Supported: false }) return new(false, false, false, false);
        return new(
            chosen ?? driver?.Enabled,
            driver?.Supported,
            chosen is { } wanted && driver is not null && wanted != driver.Enabled,
            chosen is null && driver is { Enabled: true });
    }
}

/// <summary>
/// Facts that several pages show. Each has one reader that asks Windows itself, so two pages cannot disagree.
/// </summary>
internal static class WindowsFacts
{
    private const uint TpmNotFound = 0x8028400F;

    internal static TpmReading ReadTpm()
    {
        if (!OperatingSystem.IsWindows()) return new(null, null);
        try
        {
            var info = new TpmDeviceInfo { StructVersion = 1 };
            var code = Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<TpmDeviceInfo>(), ref info);
            return ResolveTpm(code, info.TpmVersion);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new(null, null);
        }
    }

    /// <summary>Only the "no TPM" answer means there is none; any other error leaves it unknown.</summary>
    internal static TpmReading ResolveTpm(uint code, uint version) => code switch
    {
        0 => new(true, version switch { 1 => "1.2", 2 => "2.0", _ => null }),
        TpmNotFound => new(false, null),
        _ => new(null, null)
    };

    /// <summary>What runs now, not what the registry asks for at the next start. Null when Windows does not tell.</summary>
    internal static DeviceGuardReading? ReadDeviceGuard()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"\\.\root\Microsoft\Windows\DeviceGuard",
                "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard");
            searcher.Options.Timeout = TimeSpan.FromSeconds(3);
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    const uint memoryIntegrity = 2;
                    return new(
                        Convert.ToInt32(item["VirtualizationBasedSecurityStatus"] ?? 0) == 2,
                        item["SecurityServicesRunning"] is uint[] running && running.Contains(memoryIntegrity));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>Defender's own answer, the one Windows Security shows. Null when Defender does not answer.</summary>
    internal static bool? ReadDefenderRealTime()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"\\.\root\Microsoft\Windows\Defender", "SELECT RealTimeProtectionEnabled FROM MSFT_MpComputerStatus");
            searcher.Options.Timeout = TimeSpan.FromSeconds(3);
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                    return item["RealTimeProtectionEnabled"] as bool?;
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>The setting powercfg writes, the same in every language of Windows.</summary>
    internal static bool ReadHibernationEnabled(Func<string, int?>? readPowerValue = null)
    {
        readPowerValue ??= ReadPowerValue;
        if ((readPowerValue("HibernateEnabled") ?? readPowerValue("HibernateEnabledDefault")) is { } value)
            return value != 0;

        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
        return !string.IsNullOrWhiteSpace(systemDrive) && File.Exists(Path.Combine(systemDrive, "hiberfil.sys"));
    }

    private static int? ReadPowerValue(string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
            return key?.GetValue(name) as int?;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Text from the registry. Windows ends it at the first NUL, and some installers write one (and more after it).
    /// </summary>
    internal static string? RegistryText(object? value)
    {
        var text = value?.ToString();
        var end = text?.IndexOf('\0') ?? -1;
        return (end >= 0 ? text![..end] : text)?.Trim();
    }

    /// <summary>Null when the driver interface does not answer (Windows older than 10 2004).</summary>
    internal static GpuSchedulingReading? ReadGpuScheduling()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var list = new AdapterList { Count = MaxAdapters, Adapters = new AdapterInfo[MaxAdapters] };
            if (D3DKMTEnumAdapters(ref list) != 0) return null;

            var answered = false;
            var supported = false;
            var enabled = false;
            foreach (var adapter in list.Adapters.Take((int)Math.Min(list.Count, MaxAdapters)))
            {
                if (ReadSchedulingCaps(adapter.Handle) is { } caps)
                {
                    answered = true;
                    supported |= (caps & 1) != 0;
                    enabled |= (caps & 3) == 3;
                }
                var close = adapter.Handle;
                _ = D3DKMTCloseAdapter(ref close);
            }
            return answered ? new(supported, enabled) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static int? ReadSchedulingCaps(uint adapter)
    {
        const int wddm27Caps = 70;
        var data = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(data, 0);
            var query = new AdapterQuery { Adapter = adapter, Type = wddm27Caps, Data = data, Size = sizeof(int) };
            return D3DKMTQueryAdapterInfo(ref query) == 0 ? Marshal.ReadInt32(data) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    private const int MaxAdapters = 16;

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo
    {
        public uint Handle;
        public uint LuidLow;
        public int LuidHigh;
        public uint Sources;
        public int PrecisePresent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterList
    {
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = MaxAdapters)]
        public AdapterInfo[] Adapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterQuery
    {
        public uint Adapter;
        public int Type;
        public IntPtr Data;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TpmDeviceInfo
    {
        public uint StructVersion;
        public uint TpmVersion;
        public uint TpmInterfaceType;
        public uint TpmImpRevision;
    }

    [DllImport("tbs.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Tbsi_GetDeviceInfo(uint size, ref TpmDeviceInfo info);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DKMTEnumAdapters(ref AdapterList list);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DKMTCloseAdapter(ref uint adapter);
}
