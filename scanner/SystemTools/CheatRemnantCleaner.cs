using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

public enum RemnantRemovalMode
{
    Quarantine,
    RecycleBin
}

public sealed record Event7045ServiceInstallRecord(
    string ServiceName,
    string ImagePath,
    string ServiceType,
    string StartType,
    DateTimeOffset TimeCreated);

public sealed record KernelServiceRemnantEntry(
    string ServiceName,
    string DisplayName,
    int ServiceType,
    int StartType,
    string RawImagePath,
    string NormalizedPath,
    bool FileExists,
    string SignatureStatus,
    string? Signer,
    bool IsMicrosoftSigned,
    bool IsKnownByovd,
    string? ByovdReason,
    bool IsTempOrAppDataStaged,
    bool IsOrphaned,
    bool Event7045Matched,
    DateTimeOffset? Event7045TimeCreated,
    string FindingReason);

public sealed record ServiceBackupEntry(
    string ServiceName,
    DateTimeOffset BackedUpAt,
    int? Type,
    int? Start,
    int? ErrorControl,
    string? ImagePath,
    string? DisplayName,
    string? Group,
    string? Reason);

public sealed record ServiceRemovalResult(
    bool Success,
    string ServiceName,
    string Message,
    string? BackupPath);

public sealed record GameRemnantFinding(
    string FilePath,
    string FileName,
    string Platform,
    string Kind,
    string SignatureStatus,
    string? Signer,
    string Sha256,
    long SizeBytes,
    string Reason);

public sealed record RemnantRollbackEntry(
    string RollbackId,
    DateTimeOffset RemovedAt,
    RemnantRemovalMode Mode,
    string OriginalPath,
    string? QuarantinePath,
    string Sha256,
    string Reason,
    bool Restored);

public sealed record RemnantRemovalResult(
    bool Success,
    string OriginalPath,
    string? QuarantinePath,
    string? RollbackId,
    string Message);

public static partial class CheatRemnantCleaner
{

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> ProtectedServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Anti-Cheat drivers & services (must NEVER be removed by cleaner)
        "vgk", "vgc", "faceit", "faceitservice", "easyanticheat", "easyanticheat_eos",
        "beservice", "bedaisy", "ricochet", "randgrid",
        // Windows Defender / Security
        "windefend", "wdfilter", "wdnisdrv", "wdboot", "msmpeng", "sense", "securityhealthservice",
        // Core Windows OS & storage/network drivers
        "rpcss", "dcomlaunch", "eventlog", "plugplay", "bfe", "mpsdrv", "mpssvc",
        "tcpip", "tcpip6", "ndis", "afd", "http", "disk", "partmgr", "volmgr",
        "ntfs", "refs", "storport", "storahci", "stornvme", "pci", "acpi",
        "usbxhci", "usbhub3", "kbdclass", "mouclass", "wininit", "lsass",
        "services", "wuauserv", "bits", "cryptsvc", "trustedinstaller"
    };

    public static readonly IReadOnlySet<string> TargetProxyDllNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "dinput8.dll",
        "dxgi.dll",
        "version.dll",
        "winmm.dll"
    };

    private static readonly string[] KnownLoaderRemnantTokens =
    [
        "kdmapper", "drvmap", "sinmapper", "xenos", "extreme_injector",
        "cheatengine", "cheat_engine", "spoofer", "hwidsys", "imgui.ini",
        "aimbot", "wallhack", "esp_loader", "cheatloader"
    ];

    public static string DefaultServiceBackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FOSHEPTIC",
        "anticheat-service-backups.json");

    public static string DefaultQuarantineDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FOSHEPTIC",
        "Quarantine",
        "Anticheat");

    public static string DefaultRollbackLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FOSHEPTIC",
        "anticheat-remnant-rollback.json");

    public static IReadOnlyList<Event7045ServiceInstallRecord> ReadRecentEvent7045Installs(int maxEvents = 250)
    {
        var results = new List<Event7045ServiceInstallRecord>();
        if (!OperatingSystem.IsWindows()) return results;

        try
        {
            var query = new EventLogQuery("System", PathType.LogName, "*[System[(EventID=7045)]]")
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(query);
            EventRecord? ev;
            while (results.Count < maxEvents && (ev = reader.ReadEvent()) is not null)
            {
                using (ev)
                {
                    var svcName = ev.Properties.Count > 0 ? ev.Properties[0]?.Value?.ToString() ?? "" : "";
                    var imgPath = ev.Properties.Count > 1 ? ev.Properties[1]?.Value?.ToString() ?? "" : "";
                    var svcType = ev.Properties.Count > 2 ? ev.Properties[2]?.Value?.ToString() ?? "" : "";
                    var startType = ev.Properties.Count > 3 ? ev.Properties[3]?.Value?.ToString() ?? "" : "";
                    var time = ev.TimeCreated.HasValue
                        ? new DateTimeOffset(ev.TimeCreated.Value.ToUniversalTime(), TimeSpan.Zero)
                        : DateTimeOffset.MinValue;

                    if (!string.IsNullOrWhiteSpace(svcName) || !string.IsNullOrWhiteSpace(imgPath))
                    {
                        results.Add(new Event7045ServiceInstallRecord(svcName, imgPath, svcType, startType, time));
                    }
                }
            }
        }
        catch
        {
            // Event log may be inaccessible or restricted in some environments
        }

        return results;
    }

    public static IReadOnlyList<KernelServiceRemnantEntry> ScanKernelDriverServices(bool includeEvent7045 = true)
    {
        var findings = new List<KernelServiceRemnantEntry>();
        if (!OperatingSystem.IsWindows()) return findings;

        var events = includeEvent7045 ? ReadRecentEvent7045Installs() : [];
        var eventByName = new Dictionary<string, Event7045ServiceInstallRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in events)
        {
            if (!string.IsNullOrWhiteSpace(ev.ServiceName) && !eventByName.ContainsKey(ev.ServiceName))
                eventByName[ev.ServiceName] = ev;
        }

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir)) winDir = @"C:\Windows";

        try
        {
            using var servicesKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", writable: false);
            if (servicesKey is null) return findings;

            foreach (var subName in servicesKey.GetSubKeyNames())
            {
                try
                {
                    using var svc = servicesKey.OpenSubKey(subName, writable: false);
                    if (svc is null) continue;

                    var svcType = svc.GetValue("Type") is int t ? t : 0;
                    var startType = svc.GetValue("Start") is int st ? st : 3;
                    var rawPath = svc.GetValue("ImagePath") as string ?? string.Empty;
                    var displayName = svc.GetValue("DisplayName") as string ?? subName;

                    var isKernelDriver = svcType is 1 or 2 ||
                                         rawPath.EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
                    if (!isKernelDriver || string.IsNullOrWhiteSpace(rawPath))
                        continue;

                    var normalized = KernelDriverAuditor.NormalizeKernelDriverPath(rawPath, winDir);
                    var isTempOrAppData = IsStagingOrTempPath(normalized);
                    var exists = File.Exists(normalized);

                    var sigStatus = exists ? "unavailable" : "missing";
                    string? signer = null;
                    var sha256 = "";
                    if (exists)
                    {
                        (sigStatus, signer) = FileTrust.CheckDetailed(normalized);
                        sha256 = TryComputeSha256(normalized);
                    }

                    var isMsSigned = sigStatus == "trusted-offline" &&
                        (FileTrust.IsMicrosoftSigner(signer) || FileTrust.IsWindowsSystemDirectoryPath(normalized));

                    var fileName = Path.GetFileName(normalized);
                    var (isByovd, byovdReason) = KernelDriverAuditor.MatchByovdBlocklist(fileName, sha256);
                    if (isByovd && KernelDriverAuditor.IsSignedOemHardwareMonitorDriver(fileName, sigStatus, normalized))
                    {
                        isByovd = false;
                        byovdReason = null;
                    }

                    var isOrphaned = !exists && !isMsSigned && !ProtectedServiceNames.Contains(subName);
                    var isUnsignedDriver = exists && !isMsSigned &&
                        sigStatus is "unsigned" or "untrusted-offline" or "digest-mismatch";

                    if (!isByovd && !isTempOrAppData && !isOrphaned && !isUnsignedDriver)
                        continue;

                    eventByName.TryGetValue(subName, out var evMatch);
                    var reasons = new List<string>();
                    if (isByovd) reasons.Add(byovdReason ?? UiText.Pick("Bilinen açıklı sürücü (BYOVD)", "Known vulnerable BYOVD driver"));
                    if (isTempOrAppData) reasons.Add(UiText.Pick("Sürücü geçici ya da indirme klasöründe duruyor", "Driver staged in Temp/AppData/Downloads/Public"));
                    if (isOrphaned) reasons.Add(UiText.Pick("Sahipsiz hizmet (sürücü dosyası diskte yok)", "Orphaned service (driver .sys missing on disk)"));
                    if (isUnsignedDriver) reasons.Add($"Untrusted/unsigned driver ({sigStatus})");
                    if (evMatch is not null) reasons.Add(UiText.Pick($"Kurulum kaydı (olay 7045): {evMatch.TimeCreated:u}", $"Event ID 7045 seen at {evMatch.TimeCreated:u}"));

                    findings.Add(new KernelServiceRemnantEntry(
                        subName,
                        displayName,
                        svcType,
                        startType,
                        rawPath,
                        normalized,
                        exists,
                        sigStatus,
                        signer,
                        isMsSigned,
                        isByovd,
                        byovdReason,
                        isTempOrAppData,
                        isOrphaned,
                        evMatch is not null,
                        evMatch?.TimeCreated,
                        string.Join("; ", reasons)));
                }
                catch
                {
                    // Skip unreadable service subkey
                }
            }
        }
        catch
        {
            // Registry access failure
        }

        return findings
            .OrderByDescending(f => f.IsKnownByovd)
            .ThenByDescending(f => f.IsTempOrAppDataStaged)
            .ThenByDescending(f => f.IsOrphaned)
            .ThenBy(f => f.ServiceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool CanSafelyRemoveService(
        string? serviceName,
        string? normalizedImagePath,
        bool isMicrosoftSigned,
        string? signer,
        out string reason)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            reason = UiText.Pick("Hizmet adı boş.", "Service name is empty.");
            return false;
        }

        var name = serviceName.Trim();
        if (name.Any(char.IsControl) || name.Contains('\\') || name.Contains('/'))
        {
            reason = UiText.Pick("Hizmet adı geçersiz karakter içeriyor.", "Service name contains invalid characters.");
            return false;
        }

        if (ProtectedServiceNames.Contains(name))
        {
            reason = UiText.Pick($"'{name}' korunan bir Windows ya da hile koruması hizmeti.", $"Service '{name}' is a protected Windows or Anti-Cheat service.");
            return false;
        }

        if (isMicrosoftSigned || FileTrust.IsMicrosoftSigner(signer))
        {
            reason = UiText.Pick($"'{name}' Microsoft imzalı ve korunuyor.", $"Service '{name}' is Microsoft-signed and protected.");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(normalizedImagePath) &&
            FileTrust.IsWindowsSystemDirectoryPath(normalizedImagePath) &&
            File.Exists(normalizedImagePath) &&
            !IsKnownByovdPath(normalizedImagePath))
        {
            reason = UiText.Pick($"'{name}' hizmeti Windows klasöründeki bir dosyayı kullanıyor.", $"Service '{name}' points to an existing Windows system directory binary.");
            return false;
        }

        reason = UiText.Pick("Yedeklenip kaldırılabilir (Microsoft'a ait değil).", "Safe to back up and remove non-Microsoft orphaned/suspicious service.");
        return true;
    }

    public static ServiceRemovalResult RemoveOrphanedService(
        string serviceName,
        string? reason = null,
        string? backupPath = null)
    {
        if (!OperatingSystem.IsWindows())
            return new ServiceRemovalResult(false, serviceName, "Only supported on Windows.", null);

        var targetBackupPath = string.IsNullOrWhiteSpace(backupPath) ? DefaultServiceBackupPath : backupPath;

        string? rawPath = null;
        string? normalizedPath = null;
        int? svcType = null;
        int? svcStart = null;
        int? svcErr = null;
        string? displayName = null;
        string? group = null;
        var isMsSigned = false;
        string? signer = null;

        try
        {
            using var svc = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", writable: false);
            if (svc is null)
                return new ServiceRemovalResult(false, serviceName, UiText.Pick($"'{serviceName}' hizmeti kayıt defterinde yok.", $"Service '{serviceName}' not found in registry."), null);

            rawPath = svc.GetValue("ImagePath") as string;
            svcType = svc.GetValue("Type") as int?;
            svcStart = svc.GetValue("Start") as int?;
            svcErr = svc.GetValue("ErrorControl") as int?;
            displayName = svc.GetValue("DisplayName") as string;
            group = svc.GetValue("Group") as string;

            if (!string.IsNullOrWhiteSpace(rawPath))
            {
                normalizedPath = KernelDriverAuditor.NormalizeKernelDriverPath(rawPath);
                if (File.Exists(normalizedPath))
                {
                    var (status, sgn) = FileTrust.CheckDetailed(normalizedPath);
                    signer = sgn;
                    isMsSigned = status == "trusted-offline" && FileTrust.IsMicrosoftSigner(sgn);
                }
            }
        }
        catch (Exception ex)
        {
            return new ServiceRemovalResult(false, serviceName, UiText.Pick($"'{serviceName}' hizmeti incelenemedi: {ex.Message}", $"Failed to inspect service '{serviceName}': {ex.Message}"), null);
        }

        if (!CanSafelyRemoveService(serviceName, normalizedPath, isMsSigned, signer, out var guardReason))
            return new ServiceRemovalResult(false, serviceName, guardReason, null);

        var backupEntry = new ServiceBackupEntry(
            serviceName,
            DateTimeOffset.UtcNow,
            svcType,
            svcStart,
            svcErr,
            rawPath,
            displayName,
            group,
            reason ?? "Orphaned/suspicious kernel service cleanup");

        // Complete copy of the service key, subkeys included, before anything changes.
        var exportDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(targetBackupPath))!, "service-registry-backups");
        if (!TryExportServiceKey(serviceName, exportDir, out var regPath, out var exportError))
        {
            return new ServiceRemovalResult(false, serviceName, UiText.Pick(
                $"'{serviceName}' kaydı yedeklenemediği için servis kaldırılmadı: {exportError}",
                $"Service '{serviceName}' was not removed because its registry backup failed: {exportError}"), null);
        }

        try
        {
            AppendServiceBackup(backupEntry, targetBackupPath);
        }
        catch (Exception ex)
        {
            return new ServiceRemovalResult(false, serviceName, UiText.Pick($"Hizmet yedeği yazılamadı: {ex.Message}", $"Failed to write service JSON backup: {ex.Message}"), null);
        }

        string regText;
        try
        {
            regText = File.ReadAllText(regPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ServiceRemovalResult(false, serviceName, UiText.Pick($"Hizmet yedeği okunamadı: {ex.Message}", $"Could not read the service backup: {ex.Message}"), regPath);
        }

        // The Undo Center keeps its own copy where only an administrator can change it.
        var undo = new RemovedItem(RemovedItem.NewId(), RemovedKind.ServiceKey,
            UiText.Pick($"Sürücü hizmeti: {serviceName}", $"Driver service: {serviceName}"),
            rawPath ?? string.Empty, DateTimeOffset.UtcNow, RestartNeeded: true, Data: regText);
        if (!RegistryRemovedItemStore.Instance.Add(undo))
            return new ServiceRemovalResult(false, serviceName, UiText.Pick($"'{serviceName}': geri alma kaydı yazılamadığı için hizmet kaldırılmadı.", $"'{serviceName}': the service was not removed, because the undo record could not be written."), regPath);

        // Stop if running (best-effort; orphaned services may already be stopped)
        _ = RunSystemCommand("sc.exe", ["stop", serviceName]);

        // Delete via sc.exe
        var deleteRes = RunSystemCommand("sc.exe", ["delete", serviceName]);
        if (!deleteRes.Success)
        {
            // Fallback: remove registry key directly if SCM reports missing handle
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree($@"SYSTEM\CurrentControlSet\Services\{serviceName}", throwOnMissingSubKey: false);
            }
            catch (Exception ex)
            {
                RegistryRemovedItemStore.Instance.Remove(undo.Id);
                return new ServiceRemovalResult(false, serviceName, UiText.Pick($"Hizmet silinemedi ({deleteRes.StdErr.Trim()}): {ex.Message}", $"sc delete failed ({deleteRes.StdErr.Trim()}); registry fallback failed: {ex.Message}"), regPath);
            }
        }

        bool stillListed;
        using (var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}"))
            stillListed = key is not null;
        var driverFile = normalizedPath is not null && File.Exists(normalizedPath) ? normalizedPath : null;

        return new ServiceRemovalResult(true, serviceName, DescribeServiceRemoval(serviceName, regPath, stillListed, driverFile), regPath);
    }

    /// <summary>Says when the service only goes at the next start, and that its driver file is left where it is.</summary>
    internal static string DescribeServiceRemoval(string serviceName, string regPath, bool stillListed, string? driverFile)
    {
        var message = stillListed
            ? UiText.Pick(
                $"'{serviceName}' servisi silinmek üzere işaretlendi; sürücü çalıştığı için bilgisayar yeniden başlayana kadar listede kalır. Yedek: {regPath}",
                $"Service '{serviceName}' is marked for deletion; it stays listed until the computer restarts, because the driver is in use. Backup: {regPath}")
            : UiText.Pick(
                $"'{serviceName}' servisi yedeklenip kaldırıldı. Yedek: {regPath}",
                $"Service '{serviceName}' backed up and removed. Backup: {regPath}");
        return driverFile is null
            ? message
            : message + " " + UiText.Pick($"Sürücü dosyası silinmedi: {driverFile}", $"The driver file was not deleted: {driverFile}");
    }

    /// <summary>Exports the whole service key with reg.exe. False unless a non-empty .reg file was written.</summary>
    internal static bool TryExportServiceKey(
        string serviceName,
        string backupDir,
        out string regPath,
        out string error,
        Func<IReadOnlyList<string>, (bool Success, string Error)>? regRunnerOverride = null)
    {
        regPath = string.Empty;
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(backupDir);
            var safeName = string.Join("_", serviceName.Split(Path.GetInvalidFileNameChars()));
            var target = Path.Combine(backupDir, $"{safeName}-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.reg");
            var (success, runError) = (regRunnerOverride ?? RunRegExe)(
                ["export", $@"HKLM\SYSTEM\CurrentControlSet\Services\{serviceName}", target, "/y"]);

            if (!success || !File.Exists(target) || new FileInfo(target).Length == 0)
            {
                error = string.IsNullOrWhiteSpace(runError) ? "reg.exe export failed." : runError.Trim();
                return false;
            }

            regPath = target;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static (bool Success, string Error) RunRegExe(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "reg.exe"),
            UseShellExecute = false,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi);
        if (process is null)
            return (false, UiText.Pick("reg.exe başlatılamadı.", "Failed to start reg.exe."));

        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            try { process.Kill(); } catch { }
            return (false, "reg.exe export timed out.");
        }

        return (process.ExitCode == 0, stderr.GetAwaiter().GetResult());
    }

    internal static string BuildServiceRemovalConfirmation(IEnumerable<(string ServiceName, string ImagePath)> services)
    {
        var list = string.Join(Environment.NewLine, services.Select(x =>
            $"{x.ServiceName}  ({x.ImagePath})\n    HKLM\\SYSTEM\\CurrentControlSet\\Services\\{x.ServiceName}"));
        return UiText.Pick(
            $"Şu servisler durdurulacak ve silinecek (sc stop, sc delete; kayıt anahtarı kaldırılır):\n\n{list}\n\nÖnce her anahtar .reg dosyasına yedeklenir. Devam edilsin mi?",
            $"The following services will be stopped and deleted (sc stop, sc delete; registry key removed):\n\n{list}\n\nEach key is first exported to a .reg file. Continue?");
    }

    public static void AppendServiceBackup(ServiceBackupEntry entry, string? backupPath = null)
    {
        var path = string.IsNullOrWhiteSpace(backupPath) ? DefaultServiceBackupPath : backupPath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        KeepUnreadable<ServiceBackupEntry>(path);
        var list = LoadServiceBackups(path).ToList();
        list.Add(entry);
        File.WriteAllText(path, JsonSerializer.Serialize(list, JsonOptions));
    }

    public static IReadOnlyList<ServiceBackupEntry> LoadServiceBackups(string? backupPath = null)
    {
        var path = string.IsNullOrWhiteSpace(backupPath) ? DefaultServiceBackupPath : backupPath;
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ServiceBackupEntry>>(File.ReadAllText(path), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static IReadOnlyList<(string Platform, string FolderPath)> DiscoverGameFolders()
    {
        var folders = new List<(string Platform, string FolderPath)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfValid(string platform, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path.Trim().Trim('"'));
                if (Directory.Exists(full) && seen.Add(full))
                    folders.Add((platform, full));
            }
            catch { }
        }

        if (!OperatingSystem.IsWindows()) return folders;

        // 1. Steam
        var steamPath = ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
                        ?? ReadRegString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        if (!string.IsNullOrWhiteSpace(steamPath))
        {
            AddIfValid("Steam", Path.Combine(steamPath, "steamapps", "common"));
            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    var text = File.ReadAllText(vdfPath);
                    foreach (Match m in SteamLibraryPathRegex().Matches(text))
                    {
                        var libPath = m.Groups[1].Value.Replace(@"\\", @"\");
                        AddIfValid("Steam", Path.Combine(libPath, "steamapps", "common"));
                    }
                }
                catch { }
            }
        }

        // 2. Epic Games
        var epicManifestDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (Directory.Exists(epicManifestDir))
        {
            foreach (var itemFile in Directory.EnumerateFiles(epicManifestDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(itemFile));
                    if (doc.RootElement.TryGetProperty("InstallLocation", out var loc))
                        AddIfValid("Epic", loc.GetString());
                }
                catch { }
            }
        }
        AddIfValid("Epic", @"C:\Program Files\Epic Games");

        // 3. Riot Games
        AddIfValid("Riot", @"C:\Riot Games");
        var riotInstalls = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games", "RiotClientInstalls.json");
        if (File.Exists(riotInstalls))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(riotInstalls));
                if (doc.RootElement.TryGetProperty("associated_client", out var assoc) &&
                    assoc.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in assoc.EnumerateObject())
                    {
                        var dir = Path.GetDirectoryName(prop.Name);
                        AddIfValid("Riot", dir);
                    }
                }
            }
            catch { }
        }

        // 4. Ubisoft
        var ubiDir = ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher", "InstallDir");
        if (!string.IsNullOrWhiteSpace(ubiDir))
            AddIfValid("Ubisoft", Path.Combine(ubiDir, "games"));
        AddIfValid("Ubisoft", @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games");

        // 5. EA / Origin
        var eaDir = ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Electronic Arts\EA Desktop", "InstallLocation");
        if (!string.IsNullOrWhiteSpace(eaDir))
            AddIfValid("EA", eaDir);
        AddIfValid("EA", @"C:\Program Files\EA Games");
        AddIfValid("EA", @"C:\Program Files (x86)\Origin Games");

        return folders;
    }

    public static IReadOnlyList<GameRemnantFinding> ScanGameFoldersForRemnants(
        IReadOnlyList<(string Platform, string FolderPath)>? customFolders = null,
        int maxDepth = 4)
    {
        var folders = customFolders ?? DiscoverGameFolders();
        var findings = new List<GameRemnantFinding>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (platform, root) in folders)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;

            foreach (var filePath in EnumerateFilesSafe(root, maxDepth))
            {
                if (!seenFiles.Add(filePath)) continue;
                var fileName = Path.GetFileName(filePath);
                var isProxyDll = TargetProxyDllNames.Contains(fileName);
                var isLoaderToken = KnownLoaderRemnantTokens.Any(tok =>
                    fileName.Contains(tok, StringComparison.OrdinalIgnoreCase));

                if (!isProxyDll && !isLoaderToken)
                    continue;

                var (sigStatus, signer) = FileTrust.CheckDetailed(filePath);
                if (isProxyDll && sigStatus == "trusted-offline")
                    continue; // Validly signed proxy/system DLL (e.g. trusted third-party or MS)

                var sha256 = TryComputeSha256(filePath);
                long size = 0;
                try { size = new FileInfo(filePath).Length; } catch { }

                var kind = isProxyDll ? "unsigned-proxy-dll" : "loader-remnant";
                var reason = isProxyDll
                    ? $"Unsigned/untrusted proxy DLL '{fileName}' ({sigStatus}) inside {platform} game folder."
                    : $"Known cheat/loader remnant filename '{fileName}' inside {platform} game folder.";

                findings.Add(new GameRemnantFinding(
                    filePath,
                    fileName,
                    platform,
                    kind,
                    sigStatus,
                    signer,
                    sha256,
                    size,
                    reason));
            }
        }

        return findings
            .OrderByDescending(f => f.Kind == "unsigned-proxy-dll")
            .ThenBy(f => f.Platform, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool CanSafelyRemoveGameFile(string? filePath, out string reason)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            reason = UiText.Pick("Dosya yolu yok.", "No file path provided.");
            return false;
        }

        var trimmed = filePath.Trim().Trim('"');
        if (trimmed.Any(char.IsControl) || !Path.IsPathRooted(trimmed))
        {
            reason = UiText.Pick("Yalnızca tam ve geçerli dosya yolları silinebilir.", "Only rooted file paths without control characters can be removed.");
            return false;
        }

        string full;
        try { full = Path.GetFullPath(trimmed); }
        catch (Exception ex) { reason = UiText.Pick($"Geçersiz yol: {ex.Message}", $"Invalid path: {ex.Message}"); return false; }

        if (full.Length <= 3 || full.EndsWith(':'))
        {
            reason = UiText.Pick("Sürücünün kendisi silinemez.", "Drive roots cannot be removed.");
            return false;
        }

        if (FileTrust.IsWindowsSystemDirectoryPath(full))
        {
            reason = UiText.Pick("Windows sistem dosyaları silinemez.", "Protected Windows system directory files cannot be removed.");
            return false;
        }

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir) &&
            full.StartsWith(winDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
        {
            reason = UiText.Pick("Windows klasöründeki dosyalar silinemez.", "Files inside the Windows directory cannot be removed.");
            return false;
        }

        if (!File.Exists(full))
        {
            reason = UiText.Pick("Dosya diskte yok.", "Target file does not exist on disk.");
            return false;
        }

        try
        {
            var attrs = File.GetAttributes(full);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                reason = UiText.Pick("Güvenlik için bağlantılar ve kısayol klasörleri silinmez.", "Symbolic links and reparse points are blocked for safety.");
                return false;
            }
        }
        catch (Exception ex)
        {
            reason = UiText.Pick($"Dosya bilgileri okunamadı: {ex.Message}", $"Cannot inspect file attributes: {ex.Message}");
            return false;
        }

        reason = UiText.Pick("Karantinaya ya da Geri Dönüşüm Kutusu'na taşınabilir.", "Safe to quarantine or move to Recycle Bin.");
        return true;
    }

    public static RemnantRemovalResult RemoveGameRemnant(
        string filePath,
        RemnantRemovalMode mode = RemnantRemovalMode.Quarantine,
        string? reason = null,
        string? quarantineDir = null,
        string? rollbackLogPath = null,
        Action<string, string>? move = null)
    {
        if (!CanSafelyRemoveGameFile(filePath, out var guardReason))
            return new RemnantRemovalResult(false, filePath, null, null, guardReason);

        var full = Path.GetFullPath(filePath.Trim().Trim('"'));
        var sha256 = TryComputeSha256(full);
        var rollbackId = Guid.NewGuid().ToString("N")[..12];
        var logPath = string.IsNullOrWhiteSpace(rollbackLogPath) ? DefaultRollbackLogPath : rollbackLogPath;
        var reasonText = reason ?? "Game folder proxy/loader remnant cleanup";

        if (mode == RemnantRemovalMode.RecycleBin)
        {
            if (!TryMoveToRecycleBin(full, out var recycleErr))
                return new RemnantRemovalResult(false, full, null, null, recycleErr ?? UiText.Pick("Geri Dönüşüm Kutusu'na taşınamadı.", "Recycle Bin move failed."));

            AppendRollbackEntry(new RemnantRollbackEntry(
                rollbackId, DateTimeOffset.UtcNow, mode, full, null, sha256, reasonText, false), logPath);

            return new RemnantRemovalResult(true, full, null, rollbackId, UiText.Pick("Geri Dönüşüm Kutusu'na taşındı.", "Moved to Windows Recycle Bin."));
        }

        var targetQuarantineDir = string.IsNullOrWhiteSpace(quarantineDir) ? DefaultQuarantineDirectory : quarantineDir;
        try
        {
            Directory.CreateDirectory(targetQuarantineDir);
            var safeName = $"{rollbackId}_{Path.GetFileName(full)}.quar";
            var destPath = Path.Combine(targetQuarantineDir, safeName);
            (move ?? ((from, to) => File.Move(from, to, overwrite: false)))(full, destPath);
            // Across drives a move is a copy and a delete, and the delete can fail without an error.
            if (File.Exists(full))
            {
                File.Delete(destPath);
                return new RemnantRemovalResult(false, full, null, null, UiText.Pick(
                    "Dosya kullanımda olduğu için yerinden alınamadı; karantinaya alınmadı.",
                    "The file is in use and could not be taken from its place; it was not quarantined."));
            }

            AppendRollbackEntry(new RemnantRollbackEntry(
                rollbackId, DateTimeOffset.UtcNow, mode, full, destPath, sha256, reasonText, false), logPath);

            return new RemnantRemovalResult(true, full, destPath, rollbackId, UiText.Pick($"Karantinaya alındı: '{destPath}'.", $"Quarantined to '{destPath}'."));
        }
        catch (Exception ex)
        {
            return new RemnantRemovalResult(false, full, null, null, UiText.Pick($"Karantinaya alınamadı: {ex.Message}", $"Quarantine failed: {ex.Message}"));
        }
    }

    public static RemnantRemovalResult RestoreQuarantinedRemnant(string rollbackId, string? rollbackLogPath = null, string? quarantineDir = null)
    {
        var logPath = string.IsNullOrWhiteSpace(rollbackLogPath) ? DefaultRollbackLogPath : rollbackLogPath;
        var entries = LoadRollbackLog(logPath).ToList();
        var idx = entries.FindIndex(e => string.Equals(e.RollbackId, rollbackId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            return new RemnantRemovalResult(false, string.Empty, null, rollbackId, UiText.Pick("Geri alma kaydı bulunamadı.", "Rollback entry not found."));

        var entry = entries[idx];
        if (entry.Restored)
            return new RemnantRemovalResult(true, entry.OriginalPath, entry.QuarantinePath, rollbackId, "Already restored.");

        if (entry.Mode != RemnantRemovalMode.Quarantine || string.IsNullOrWhiteSpace(entry.QuarantinePath) || !File.Exists(entry.QuarantinePath))
            return new RemnantRemovalResult(false, entry.OriginalPath, entry.QuarantinePath, rollbackId, UiText.Pick("Karantinadaki dosya yok. Geri Dönüşüm Kutusu'na gönderildiyse oradan geri yükleyin.", "There is no quarantined file. If it was sent to the Recycle Bin, restore it from there."));

        // The record says what to move and where to; neither may leave the places this tool works with.
        var vault = string.IsNullOrWhiteSpace(quarantineDir) ? DefaultQuarantineDirectory : quarantineDir;
        if (!RestoreGuard.IsDirectChild(entry.QuarantinePath, vault) || !RestoreGuard.IsSafeFileTarget(entry.OriginalPath))
            return new RemnantRemovalResult(false, entry.OriginalPath, entry.QuarantinePath, rollbackId, UiText.Pick(
                "Karantina kaydı beklenmeyen bir yeri gösteriyor; dosya geri yüklenmedi.",
                "The quarantine record points to an unexpected place; the file was not restored."));

        try
        {
            var parent = Path.GetDirectoryName(entry.OriginalPath);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            File.Move(entry.QuarantinePath, entry.OriginalPath, overwrite: false);
            entries[idx] = entry with { Restored = true };
            File.WriteAllText(logPath, JsonSerializer.Serialize(entries, JsonOptions));

            return new RemnantRemovalResult(true, entry.OriginalPath, entry.QuarantinePath, rollbackId, UiText.Pick("Karantinadan geri yüklendi.", "Restored from Quarantine."));
        }
        catch (Exception ex)
        {
            return new RemnantRemovalResult(false, entry.OriginalPath, entry.QuarantinePath, rollbackId, UiText.Pick($"Geri yüklenemedi: {ex.Message}", $"Restore failed: {ex.Message}"));
        }
    }

    public static IReadOnlyList<RemnantRollbackEntry> LoadRollbackLog(string? rollbackLogPath = null)
    {
        var path = string.IsNullOrWhiteSpace(rollbackLogPath) ? DefaultRollbackLogPath : rollbackLogPath;
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<RemnantRollbackEntry>>(File.ReadAllText(path), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void AppendRollbackEntry(RemnantRollbackEntry entry, string logPath)
    {
        var dir = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        KeepUnreadable<RemnantRollbackEntry>(logPath);
        var entries = LoadRollbackLog(logPath).ToList();
        entries.Add(entry);
        File.WriteAllText(logPath, JsonSerializer.Serialize(entries, JsonOptions));
    }

    /// <summary>A damaged list is put aside, not written over: it is the only record of earlier removals.</summary>
    private static void KeepUnreadable<T>(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            _ = JsonSerializer.Deserialize<List<T>>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException)
        {
            File.Move(path, $"{path}.damaged-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}", overwrite: true);
        }
    }

    private static bool IsStagingOrTempPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var norm = path.Replace('/', '\\').ToLowerInvariant();
        return norm.Contains(@"\temp\", StringComparison.Ordinal) ||
               norm.Contains(@"\tmp\", StringComparison.Ordinal) ||
               norm.Contains(@"\appdata\", StringComparison.Ordinal) ||
               norm.Contains(@"\downloads\", StringComparison.Ordinal) ||
               norm.Contains(@"\users\public\", StringComparison.Ordinal);
    }

    private static bool IsKnownByovdPath(string path)
    {
        var (matched, _) = KernelDriverAuditor.MatchByovdBlocklist(Path.GetFileName(path), TryComputeSha256(path));
        return matched;
    }

    private static IEnumerable<string> EnumerateFilesSafe(string root, int maxDepth)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir); }
            catch { continue; }

            foreach (var f in files)
                yield return f;

            if (depth >= maxDepth) continue;
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(dir); }
            catch { continue; }

            foreach (var sd in subDirs)
            {
                try
                {
                    if ((File.GetAttributes(sd) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    stack.Push((sd, depth + 1));
                }
                catch { }
            }
        }
    }

    private static string? ReadRegString(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            using var k = root.OpenSubKey(subKey, writable: false);
            return k?.GetValue(valueName) as string;
        }
        catch { return null; }
    }

    private static string TryComputeSha256(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 32L * 1024 * 1024) return "";
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(fs));
        }
        catch { return ""; }
    }

    private static (bool Success, string StdOut, string StdErr) RunSystemCommand(string exe, IReadOnlyList<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ToolOutput.Oem,
                StandardErrorEncoding = ToolOutput.Oem,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return (false, "", UiText.Pick("İşlem başlatılamadı.", "Failed to start process."));
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(6000);
            return (p.ExitCode == 0, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    private static bool TryMoveToRecycleBin(string fullPath, out string? error)
    {
        var outcome = SafeRecycleBin.Move(fullPath);
        error = outcome.Error;
        return outcome.Success;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamLibraryPathRegex();
}
