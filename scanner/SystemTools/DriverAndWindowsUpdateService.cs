using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record InstalledDriverUpdateEntry(
    string DeviceName,
    string DeviceClass,
    string Manufacturer,
    string DriverVersion,
    string DriverDateText,
    int AgeDays,
    bool IsOutdated,
    string StatusLabel,
    string OfficialDownloadUrl);

internal sealed record PendingWindowsUpdateEntry(
    string Title,
    string KbArticle,
    double SizeMb,
    bool IsMandatory,
    bool IsDriver = false)
{
    // Windows reports the total of every file an update could need, for every PC. For some updates that is 90 GB,
    // while the real download is a few hundred MB, so a size like that says nothing.
    private const double LargestBelievableMb = 20 * 1024;

    internal string SizeText => SizeMb is <= 0 or > LargestBelievableMb
        ? UiText.Pick("Bilinmiyor", "Unknown")
        : UiText.Pick($"En çok {ShellHelpers.FormatBytes((long)(SizeMb * 1024 * 1024))}", $"Up to {ShellHelpers.FormatBytes((long)(SizeMb * 1024 * 1024))}");

    internal string DisplayTitle => IsDriver ? UiText.Pick($"Sürücü: {Title}", $"Driver: {Title}") : Title;
}

internal sealed record WindowsUpdateCheckResult(
    bool Success,
    int PendingCount,
    IReadOnlyList<PendingWindowsUpdateEntry> Updates,
    string Summary);

internal sealed class DriverAndWindowsUpdateService
{
    internal const string FallbackWindowsOptionalUpdatesUrl = "ms-settings:windowsupdate-optionalupdates";
    internal const string WindowsUpdateActionUrl = "ms-settings:windowsupdate-action";
    internal const int OutdatedDriverThresholdDays = 180;

    private static readonly HashSet<string> KeyDeviceClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Display",
        "Net",
        "MEDIA",
        "System",
        "SCSIAdapter",
        "USB",
        "Bluetooth",
        "HIDClass",
        "SecurityDevices",
        "AudioProcessingObject",
        "Camera",
        "Image",
        "HDC"
    };

    private static readonly (string Keyword, string Url)[] VendorDownloadUrls =
    [
        ("nvidia", "https://www.nvidia.com/Download/index.aspx"),
        ("geforce", "https://www.nvidia.com/Download/index.aspx"),
        ("amd", "https://www.amd.com/en/support/download/drivers.html"),
        ("radeon", "https://www.amd.com/en/support/download/drivers.html"),
        ("advanced micro devices", "https://www.amd.com/en/support/download/drivers.html"),
        ("intel", "https://www.intel.com/content/www/us/en/download-center/home.html"),
        ("realtek", "https://www.realtek.com/Download/Index"),
        ("asus", "https://www.asus.com/support/download-center/"),
        ("asustek", "https://www.asus.com/support/download-center/"),
        ("msi", "https://www.msi.com/support/download"),
        ("micro-star", "https://www.msi.com/support/download"),
        ("gigabyte", "https://www.gigabyte.com/Support/Consumer/Download"),
        ("lenovo", "https://pcsupport.lenovo.com/"),
        ("hp", "https://support.hp.com/drivers"),
        ("hewlett-packard", "https://support.hp.com/drivers"),
        ("dell", "https://www.dell.com/support/home/en-us?app=drivers"),
        ("logitech", "https://support.logi.com/"),
        ("razer", "https://www.razer.com/synapse-4"),
        ("steelseries", "https://steelseries.com/gg")
    ];

    internal Task<IReadOnlyList<InstalledDriverUpdateEntry>> ScanInstalledDriversAsync(CancellationToken ct = default) =>
        Task.Run(() => ScanInstalledDriversCore(ct), ct);

    internal static string GetOfficialVendorUrl(string? manufacturer, string? deviceName)
    {
        var combined = $"{manufacturer ?? string.Empty} {deviceName ?? string.Empty}".Trim();
        if (string.IsNullOrWhiteSpace(combined))
            return FallbackWindowsOptionalUpdatesUrl;

        foreach (var (keyword, url) in VendorDownloadUrls)
        {
            if (combined.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                return url;
        }

        return FallbackWindowsOptionalUpdatesUrl;
    }

    internal static (string DateText, int AgeDays, bool IsOutdated) ParseWmiDriverDate(string? wmiDate, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(wmiDate))
            return ("Unknown", 0, false);

        var trimmed = wmiDate.Trim();
        DateTimeOffset parsed;

        if (trimmed.Length >= 8 &&
            DateTime.TryParseExact(
                trimmed[..8],
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var dt))
        {
            parsed = new DateTimeOffset(dt, TimeSpan.Zero);
        }
        else if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            parsed = dto.ToUniversalTime();
        }
        else
        {
            return ("Unknown", 0, false);
        }

        // Some makers write a fixed early date (Intel: 1968-07-18) that says nothing about the driver's age.
        if (parsed.Year < 2000)
            return ("Unknown", 0, false);

        var reference = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var ageDays = Math.Max(0, (int)Math.Floor((reference - parsed).TotalDays));
        var isOutdated = ageDays > OutdatedDriverThresholdDays;
        return (parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ageDays, isOutdated);
    }

    internal static bool IsAllowedOfficialUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        var trimmed = url.Trim();
        if (trimmed.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            // Only allow safe Windows Settings URIs without whitespace/quotes/shell metacharacters.
            return !trimmed.Any(char.IsWhiteSpace) && !trimmed.Contains('"') && !trimmed.Contains('&');
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                   !string.IsNullOrWhiteSpace(uri.Host);
        }

        return false;
    }

    internal static bool OpenOfficialUrl(string? url, Func<string, bool>? openAsUser = null)
    {
        if (!IsAllowedOfficialUrl(url))
            return false;

        return UI.ShellHelpers.OpenAddress(url!.Trim(), openAsUser);
    }

    internal Task<WindowsUpdateCheckResult> CheckWindowsUpdatesAsync(CancellationToken ct = default) =>
        Task.Run(() => CheckWindowsUpdatesCore(ct), ct);

    internal static bool StartWindowsUpdate(out string message)
    {
        if (!OperatingSystem.IsWindows())
        {
            message = "Windows Update is only supported on Windows.";
            return false;
        }

        var usoPath = Path.Combine(Environment.SystemDirectory, "UsoClient.exe");
        var scanStarted = false;

        if (File.Exists(usoPath))
        {
            try
            {
                var psi = new ProcessStartInfo(usoPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.SystemDirectory
                };
                psi.ArgumentList.Add("StartInteractiveScan");
                using var proc = Process.Start(psi);
                scanStarted = proc is not null;
            }
            catch (Exception ex) when (ex is Win32Exception or IOException)
            {
                scanStarted = false;
            }
        }

        var settingsOpened = OpenOfficialUrl(WindowsUpdateActionUrl);
        if (scanStarted || settingsOpened)
        {
            message = !settingsOpened
                ? UiText.Pick("Güncelleme denetimi istendi ama Ayarlar açılamadı.", "A Windows Update scan was requested, but Settings could not be opened.")
                : scanStarted
                    ? UiText.Pick("Güncelleme denetimi istendi ve Ayarlar açıldı.", "A Windows Update scan was requested and Settings opened.")
                    : UiText.Pick("Windows Update ayarları açıldı.", "Opened Windows Update Settings.");
            return true;
        }

        message = UiText.Pick("Windows Update açılamadı.", "Unable to launch Windows Update.");
        return false;
    }

    private static IReadOnlyList<InstalledDriverUpdateEntry> ScanInstalledDriversCore(CancellationToken ct)
    {
        var results = new List<InstalledDriverUpdateEntry>();
        if (!OperatingSystem.IsWindows())
            return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A WMI failure is not caught here: an empty list would read as "no drivers".
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\cimv2",
                "SELECT DeviceName, DeviceClass, Manufacturer, DriverProviderName, DriverVersion, DriverDate, InfName FROM Win32_PnPSignedDriver");

            foreach (ManagementObject obj in searcher.Get())
            {
                ct.ThrowIfCancellationRequested();

                var deviceClass = obj["DeviceClass"]?.ToString()?.Trim() ?? string.Empty;
                if (!KeyDeviceClasses.Contains(deviceClass))
                    continue;

                var deviceName = obj["DeviceName"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(deviceName))
                    continue;

                var infName = obj["InfName"]?.ToString()?.Trim() ?? string.Empty;
                var provider = obj["DriverProviderName"]?.ToString()?.Trim() ?? string.Empty;
                var manufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? string.Empty;

                // Skip generic inbox Microsoft drivers unless they are oem*.inf packages.
                var isInboxMicrosoft =
                    !infName.StartsWith("oem", StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(provider, "Microsoft", StringComparison.OrdinalIgnoreCase) ||
                     manufacturer.StartsWith("(Standard", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(manufacturer, "Microsoft", StringComparison.OrdinalIgnoreCase));

                if (isInboxMicrosoft)
                    continue;

                var version = obj["DriverVersion"]?.ToString()?.Trim() ?? "Unknown";
                var dedupKey = $"{deviceName}|{version}|{deviceClass}";
                if (!seen.Add(dedupKey))
                    continue;

                // Who made the driver, as Device Manager shows it. "Manufacturer" is the maker of the hardware, or just "Microsoft".
                var effectiveMfr = !string.IsNullOrWhiteSpace(provider)
                    ? provider
                    : (!string.IsNullOrWhiteSpace(manufacturer) ? manufacturer : "Unknown");

                var (dateText, ageDays, isOutdated) = ParseWmiDriverDate(obj["DriverDate"]?.ToString());
                var statusLabel = dateText == "Unknown"
                    ? UiText.Pick("Tarih bilinmiyor", "Unknown date")
                    : (isOutdated ? UiText.Pick($"6 aydan eski ({ageDays} gün)", $"Older than 6 months ({ageDays}d)") : UiText.Pick($"6 aydan yeni ({ageDays} gün)", $"Newer than 6 months ({ageDays}d)"));

                var officialUrl = GetOfficialVendorUrl(effectiveMfr, deviceName);

                results.Add(new InstalledDriverUpdateEntry(
                    DeviceName: deviceName,
                    DeviceClass: deviceClass,
                    Manufacturer: effectiveMfr,
                    DriverVersion: version,
                    DriverDateText: dateText,
                    AgeDays: ageDays,
                    IsOutdated: isOutdated,
                    StatusLabel: statusLabel,
                    OfficialDownloadUrl: officialUrl));
            }
        }

        return results
            .OrderByDescending(d => d.IsOutdated)
            .ThenByDescending(d => d.AgeDays)
            .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static string Summarize(IReadOnlyList<PendingWindowsUpdateEntry> updates)
    {
        var drivers = updates.Count(u => u.IsDriver);
        return updates.Count == 0
            ? UiText.Pick("Windows güncel, bekleyen güncelleme yok.", "Windows is up to date, no updates are waiting.")
            : drivers == 0
                ? UiText.Pick($"Bekleyen Windows güncellemesi: {updates.Count}.", $"Windows updates waiting: {updates.Count}.")
                : UiText.Pick($"Bekleyen Windows güncellemesi: {updates.Count} ({drivers} sürücü).", $"Windows updates waiting: {updates.Count} ({drivers} drivers).");
    }

    private static WindowsUpdateCheckResult CheckWindowsUpdatesCore(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return new WindowsUpdateCheckResult(false, 0, [], "Windows Update check is only supported on Windows.");

        object? session = null;
        object? searcher = null;
        object? searchResult = null;
        object? updatesCollection = null;

        try
        {
            ct.ThrowIfCancellationRequested();

            var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (sessionType is null)
                return new WindowsUpdateCheckResult(false, 0, [], UiText.Pick("Windows Update hizmetine ulaşılamadı.", "Windows Update COM session is unavailable."));

            session = Activator.CreateInstance(sessionType);
            if (session is null)
                return new WindowsUpdateCheckResult(false, 0, [], UiText.Pick("Windows Update oturumu açılamadı.", "Failed to initialize Microsoft.Update.Session."));

            searcher = sessionType.InvokeMember("CreateUpdateSearcher", BindingFlags.InvokeMethod, null, session, null);
            if (searcher is null)
                return new WindowsUpdateCheckResult(false, 0, [], UiText.Pick("Windows Update araması başlatılamadı.", "Failed to create Windows Update searcher."));

            ct.ThrowIfCancellationRequested();
            searchResult = searcher.GetType().InvokeMember(
                "Search",
                BindingFlags.InvokeMethod,
                null,
                searcher,
                ["IsInstalled=0 and IsHidden=0"]);

            if (searchResult is null)
                return new WindowsUpdateCheckResult(false, 0, [], UiText.Pick("Windows Update araması sonuç vermedi.", "Windows Update search returned no result."));

            updatesCollection = searchResult.GetType().InvokeMember("Updates", BindingFlags.GetProperty, null, searchResult, null);
            if (updatesCollection is null)
                return new WindowsUpdateCheckResult(true, 0, [], UiText.Pick("Bekleyen Windows güncellemesi yok.", "No pending Windows updates found."));

            var countObj = updatesCollection.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, updatesCollection, null);
            var count = Convert.ToInt32(countObj ?? 0, CultureInfo.InvariantCulture);
            var list = new List<PendingWindowsUpdateEntry>(count);

            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                object? upd = null;
                object? kbCollection = null;
                try
                {
                    upd = updatesCollection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, updatesCollection, [i]);
                    if (upd is null) continue;

                    var title = upd.GetType().InvokeMember("Title", BindingFlags.GetProperty, null, upd, null)?.ToString() ?? "Windows Update";
                    var maxBytesObj = upd.GetType().InvokeMember("MaxDownloadSize", BindingFlags.GetProperty, null, upd, null);
                    var sizeMb = Math.Round(Convert.ToDouble(maxBytesObj ?? 0, CultureInfo.InvariantCulture) / (1024.0 * 1024.0), 1);
                    var isMandatory = Convert.ToBoolean(
                        upd.GetType().InvokeMember("IsMandatory", BindingFlags.GetProperty, null, upd, null) ?? false,
                        CultureInfo.InvariantCulture);

                    var isDriver = Convert.ToInt32(
                        upd.GetType().InvokeMember("Type", BindingFlags.GetProperty, null, upd, null) ?? 1,
                        CultureInfo.InvariantCulture) == 2;

                    var kbArticle = string.Empty;
                    kbCollection = upd.GetType().InvokeMember("KBArticleIDs", BindingFlags.GetProperty, null, upd, null);
                    if (kbCollection is not null)
                    {
                        var kbCount = Convert.ToInt32(
                            kbCollection.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, kbCollection, null) ?? 0,
                            CultureInfo.InvariantCulture);
                        if (kbCount > 0)
                        {
                            var kbVal = kbCollection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, kbCollection, [0])?.ToString();
                            if (!string.IsNullOrWhiteSpace(kbVal))
                                kbArticle = kbVal.StartsWith("KB", StringComparison.OrdinalIgnoreCase) ? kbVal : $"KB{kbVal}";
                        }
                    }

                    list.Add(new PendingWindowsUpdateEntry(title, kbArticle, sizeMb, isMandatory, isDriver));
                }
                finally
                {
                    ReleaseCom(kbCollection);
                    ReleaseCom(upd);
                }
            }

            return new WindowsUpdateCheckResult(true, list.Count, list, Summarize(list));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WindowsUpdateCheckResult(false, 0, [], UiText.Pick($"Windows Update denetlenemedi ({ex.Message}).", $"Windows Update check unavailable ({ex.Message})."));
        }
        finally
        {
            ReleaseCom(updatesCollection);
            ReleaseCom(searchResult);
            ReleaseCom(searcher);
            ReleaseCom(session);
        }
    }

    private static void ReleaseCom(object? comObject)
    {
        if (comObject is not null && OperatingSystem.IsWindows() && Marshal.IsComObject(comObject))
        {
            try { Marshal.FinalReleaseComObject(comObject); } catch { }
        }
    }
}
