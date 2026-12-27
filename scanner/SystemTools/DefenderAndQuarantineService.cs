using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>The quarantine manifest exists but cannot be parsed and no good copy is available.</summary>
internal sealed class QuarantineManifestDamagedException(string message) : IOException(message);

internal enum DefenderScanKind
{
    Quick = 1,
    Full = 2,
    Custom = 3
}

internal sealed record DefenderCommandResult(
    bool Success,
    int ExitCode,
    string ExecutablePath,
    string StandardOutput,
    string StandardError,
    string Message);

internal sealed record DefenderExclusionEntry(
    string Category,
    string Value,
    bool IsSuspicious,
    string Reason);

internal sealed record QuarantineEntry(
    string Id,
    string OriginalPath,
    string FileName,
    string Sha256,
    long OriginalSizeBytes,
    string VaultFileName,
    string Reason,
    DateTimeOffset QuarantinedAtUtc);

internal sealed record QuarantineOperationResult(
    bool Success,
    string Message,
    QuarantineEntry? Entry = null);

internal sealed class DefenderAndQuarantineService
{
    private static readonly byte[] VaultMagic = "FSHQ1"u8.ToArray();
    private static readonly byte[] PassiveXorKey =
    [
        0x46, 0x4F, 0x53, 0x48, 0x51, 0x2D, 0x56, 0x41,
        0x55, 0x4C, 0x54, 0x2D, 0x32, 0x30, 0x32, 0x36
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private const string ExclusionsRootSubKey = @"SOFTWARE\Microsoft\Windows Defender\Exclusions";
    private static readonly string[] ExclusionCategories = ["Paths", "Extensions", "Processes", "IpAddresses"];

    private readonly string _quarantineRoot;
    private readonly string _manifestPath;
    private readonly string _exclusionsBackupDir;
    private readonly string _defenderPlatformRoot;
    private readonly object _vaultLock = new();
    private readonly IRemovedItemStore? _removed;
    private readonly Func<string, string, (bool Ok, string Error)> _removeExclusion;
    private readonly Func<string, string, bool> _exclusionExists;
    private readonly Action<string> _deleteFile;
    private readonly Func<string, IReadOnlyList<string>> _holders;

    internal DefenderAndQuarantineService(
        string? quarantineRoot = null,
        string? defenderPlatformRoot = null,
        string? exclusionsBackupDir = null,
        IRemovedItemStore? removedItems = null,
        Func<string, string, (bool Ok, string Error)>? removeExclusion = null,
        Func<string, string, bool>? exclusionExists = null,
        Action<string>? deleteFile = null,
        Func<string, IReadOnlyList<string>>? holders = null)
    {
        // A substitute removal means a test: nothing is noted in the real registry.
        _removed = removedItems ?? (removeExclusion is null ? RegistryRemovedItemStore.Instance : null);
        _removeExclusion = removeExclusion ?? RemoveExclusion;
        _exclusionExists = exclusionExists ?? ExclusionExists;
        _deleteFile = deleteFile ?? File.Delete;
        _holders = holders ?? (path => ProcessTreeAndLockAnalyzer.FindLockingProcesses(path)
            .Select(p => $"{p.AppName} (PID {p.Pid})").ToList());

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _quarantineRoot = string.IsNullOrWhiteSpace(quarantineRoot)
            ? Path.Combine(localAppData, "Fosheptic", "Quarantine")
            : Path.GetFullPath(quarantineRoot);
        _manifestPath = Path.Combine(_quarantineRoot, "manifest.json");
        _exclusionsBackupDir = string.IsNullOrWhiteSpace(exclusionsBackupDir)
            ? Path.Combine(localAppData, "Fosheptic", "Backups")
            : Path.GetFullPath(exclusionsBackupDir);
        _defenderPlatformRoot = string.IsNullOrWhiteSpace(defenderPlatformRoot)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Microsoft",
                "Windows Defender",
                "Platform")
            : Path.GetFullPath(defenderPlatformRoot);
    }

    internal string QuarantineRoot => _quarantineRoot;
    internal string ManifestPath => _manifestPath;

    /// <summary>
    /// Discovers the newest MpCmdRun.exe under %ProgramData%\Microsoft\Windows Defender\Platform\,
    /// falling back to %ProgramFiles%\Windows Defender\MpCmdRun.exe if present.
    /// </summary>
    internal string? FindMpCmdRunPath()
    {
        try
        {
            if (Directory.Exists(_defenderPlatformRoot))
            {
                var candidates = new List<(Version Ver, string ExePath)>();
                foreach (var dir in Directory.EnumerateDirectories(_defenderPlatformRoot))
                {
                    var dirName = Path.GetFileName(dir);
                    var exe = Path.Combine(dir, "MpCmdRun.exe");
                    if (!File.Exists(exe))
                        continue;

                    var verText = dirName.Split('-')[0];
                    if (!Version.TryParse(verText, out var parsed))
                        parsed = new Version(0, 0, 0, 0);

                    candidates.Add((parsed, exe));
                }

                if (candidates.Count > 0)
                {
                    return candidates
                        .OrderByDescending(static c => c.Ver)
                        .ThenByDescending(static c => c.ExePath, StringComparer.OrdinalIgnoreCase)
                        .First()
                        .ExePath;
                }
            }

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                var legacy = Path.Combine(programFiles, "Windows Defender", "MpCmdRun.exe");
                if (File.Exists(legacy))
                    return legacy;
            }
        }
        catch
        {
            // Ignore filesystem access issues during discovery
        }

        return null;
    }

    internal ProcessStartInfo? BuildMpCmdRunScanStartInfo(DefenderScanKind scanKind, string? customTargetPath = null)
    {
        var mpCmdRun = FindMpCmdRunPath();
        if (string.IsNullOrWhiteSpace(mpCmdRun))
            return null;

        return BuildMpCmdRunScanStartInfo(mpCmdRun, scanKind, customTargetPath);
    }

    internal static ProcessStartInfo? BuildMpCmdRunScanStartInfo(
        string mpCmdRunPath,
        DefenderScanKind scanKind,
        string? customTargetPath = null)
    {
        if (string.IsNullOrWhiteSpace(mpCmdRunPath) || mpCmdRunPath.Any(char.IsControl))
            return null;

        var psi = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(mpCmdRunPath),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem
        };

        psi.ArgumentList.Add("-Scan");
        psi.ArgumentList.Add("-ScanType");
        psi.ArgumentList.Add(((int)scanKind).ToString());

        if (scanKind == DefenderScanKind.Custom)
        {
            if (string.IsNullOrWhiteSpace(customTargetPath) || customTargetPath.Any(char.IsControl))
                return null;

            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(Path.GetFullPath(customTargetPath.Trim().Trim('"')));
        }

        return psi;
    }

    internal ProcessStartInfo? BuildSignatureUpdateStartInfo()
    {
        var mpCmdRun = FindMpCmdRunPath();
        if (string.IsNullOrWhiteSpace(mpCmdRun))
            return null;

        return new ProcessStartInfo
        {
            FileName = mpCmdRun,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ToolOutput.Oem,
            StandardErrorEncoding = ToolOutput.Oem,
            ArgumentList = { "-SignatureUpdate" }
        };
    }

    internal async Task<DefenderCommandResult> RunScanAsync(
        DefenderScanKind scanKind,
        string? customTargetPath = null,
        CancellationToken cancellationToken = default)
    {
        var psi = BuildMpCmdRunScanStartInfo(scanKind, customTargetPath);
        if (psi is null)
        {
            return new DefenderCommandResult(
                false,
                -1,
                string.Empty,
                string.Empty,
                string.Empty,
                scanKind == DefenderScanKind.Custom && string.IsNullOrWhiteSpace(customTargetPath)
                    ? UiText.Pick("Özel tarama için geçerli bir dosya ya da klasör seçin.", "Custom scan requires a valid target file or directory path.")
                    : "MpCmdRun.exe was not found on this system.");
        }

        return await ExecuteProcessAsync(psi, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Explicitly triggers a Windows Defender signature update via MpCmdRun.exe -SignatureUpdate.
    /// Never called automatically; only runs when explicitly invoked by the user.
    /// </summary>
    internal async Task<DefenderCommandResult> RunSignatureUpdateAsync(CancellationToken cancellationToken = default)
    {
        var psi = BuildSignatureUpdateStartInfo();
        if (psi is null)
        {
            return new DefenderCommandResult(
                false,
                -1,
                string.Empty,
                string.Empty,
                string.Empty,
                "MpCmdRun.exe was not found on this system.");
        }

        return await ExecuteProcessAsync(psi, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<DefenderCommandResult> ExecuteProcessAsync(
        ProcessStartInfo psi,
        CancellationToken cancellationToken)
    {
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new DefenderCommandResult(false, -1, psi.FileName, string.Empty, string.Empty, UiText.Pick("MpCmdRun.exe başlatılamadı.", "Failed to start MpCmdRun.exe."));
            }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var ok = proc.ExitCode == 0 || proc.ExitCode == 2;
            var msg = DescribeExit(proc.ExitCode, ParseThreatNames(stdout));

            return new DefenderCommandResult(ok, proc.ExitCode, psi.FileName, stdout, stderr, msg);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DefenderCommandResult(false, -1, psi.FileName, string.Empty, ex.Message, UiText.Pick($"MpCmdRun.exe çalıştırılamadı: {ex.Message}", $"Failed to execute MpCmdRun.exe: {ex.Message}"));
        }
    }

    /// <summary>
    /// MpCmdRun answers 0 when nothing is left to do (also after removing what it found) and 2 when something is
    /// left or the run had errors.
    /// </summary>
    internal static string DescribeExit(int code, IReadOnlyList<string> threats)
    {
        var message = code switch
        {
            0 when threats.Count == 0 => UiText.Pick(
                "Windows Defender işlemi tamamladı; ilgilenmeniz gereken bir tehdit kalmadı.",
                "Windows Defender finished; no threat is left for you to handle."),
            0 => UiText.Pick("Windows Defender tehdit buldu ve işlemini yaptı.", "Windows Defender found threats and dealt with them."),
            2 => UiText.Pick(
                "Windows Defender işi tamamlayamadı: bir tehdit hâlâ işlem bekliyor ya da taramada hata oldu. Windows Güvenliği > Koruma geçmişi sayfasına bakın.",
                "Windows Defender could not finish: a threat still needs action, or the scan had errors. See Windows Security > Protection history."),
            _ => UiText.Pick($"MpCmdRun.exe {code} koduyla kapandı.", $"MpCmdRun.exe exited with code {code}.")
        };
        return threats.Count == 0
            ? message
            : message + " " + UiText.Pick("Bulunanlar: ", "Found: ") + string.Join(", ", threats);
    }

    internal static IReadOnlyList<string> ParseThreatNames(string output) =>
        output.Split('\n')
            .Select(line => line.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim().Equals("Threat", StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[1].Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The categories whose list could not be read at the last <see cref="ReadDefenderExclusions"/>.</summary>
    internal IReadOnlyList<string> UnreadExclusionCategories { get; private set; } = [];

    internal IReadOnlyList<DefenderExclusionEntry> ReadDefenderExclusions()
    {
        var unread = new List<string>();
        UnreadExclusionCategories = unread;
        if (!OperatingSystem.IsWindows())
            return [];

        var results = new List<DefenderExclusionEntry>();
        foreach (var category in ExclusionCategories)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"{ExclusionsRootSubKey}\{category}");
                if (key is null)
                    continue;

                foreach (var valueName in key.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(valueName))
                        continue;

                    results.Add(ClassifyExclusion(category, valueName));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                unread.Add(category);
            }
        }

        return results;
    }

    internal static DefenderExclusionEntry ClassifyExclusion(string category, string value)
    {
        var norm = value.Trim();
        var lower = norm.ToLowerInvariant().Replace('/', '\\');

        if (category.Equals("Paths", StringComparison.OrdinalIgnoreCase))
        {
            if (lower is @"c:\" or @"c:" or @"d:\" or @"*" or @"%systemdrive%\")
                return new DefenderExclusionEntry(category, norm, true, UiText.Pick("Bu dışlama çok geniş: Defender bütün sürücüyü taramaz.", "Broad root or wildcard path exclusion disables Defender across the entire volume."));

            if (lower.Contains(@"\temp", StringComparison.Ordinal) ||
                lower.Contains(@"\tmp", StringComparison.Ordinal) ||
                lower.Contains(@"\appdata\", StringComparison.Ordinal) ||
                lower.Contains(@"\downloads", StringComparison.Ordinal) ||
                lower.Contains(@"\users\public", StringComparison.Ordinal) ||
                lower.Contains(@"\programdata\", StringComparison.Ordinal) ||
                lower.Contains(@"\$recycle.bin", StringComparison.Ordinal))
            {
                return new DefenderExclusionEntry(category, norm, true, UiText.Pick("Zararlı yazılımların sık kullandığı bir klasör dışlanmış.", "Exclusion targets a high-risk user/staging directory commonly abused by malware."));
            }
        }
        else if (category.Equals("Extensions", StringComparison.OrdinalIgnoreCase))
        {
            var ext = lower.TrimStart('*');
            if (ext is ".exe" or ".dll" or ".sys" or ".ps1" or ".bat" or ".cmd" or ".vbs" or ".js" or ".hta" or ".scr" or ".*")
            {
                return new DefenderExclusionEntry(category, norm, true, UiText.Pick($"Program ya da betik uzantısı ({norm}) dışlanmış: Defender bu dosyaları taramaz.", $"Executable or script extension exclusion ({norm}) blinds Defender to payload drops."));
            }
        }
        else if (category.Equals("Processes", StringComparison.OrdinalIgnoreCase))
        {
            var procName = Path.GetFileName(lower);
            if (procName is "powershell.exe" or "pwsh.exe" or "cmd.exe" or "wscript.exe" or "cscript.exe" or "mshta.exe" or "rundll32.exe" or "regsvr32.exe")
            {
                return new DefenderExclusionEntry(category, norm, true, $"Living-off-the-land binary exclusion ({procName}) hides script/loader execution.");
            }
        }

        return new DefenderExclusionEntry(category, norm, false, UiText.Pick("Elle eklenmiş dışlama.", "Custom Defender exclusion."));
    }

    internal (bool Success, string Message, string? BackupPath) RemoveDefenderExclusions(
        IEnumerable<DefenderExclusionEntry> exclusionsToRemove)
    {
        var items = exclusionsToRemove?.ToList() ?? [];
        if (items.Count == 0)
            return (true, UiText.Pick("Kaldırılacak dışlama seçilmedi.", "No exclusions specified for removal."), null);

        string? backupPath = null;
        try
        {
            Directory.CreateDirectory(_exclusionsBackupDir);
            backupPath = Path.Combine(_exclusionsBackupDir, $"defender-exclusions-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.json");
            File.WriteAllText(backupPath, JsonSerializer.Serialize(items, JsonOptions));
        }
        catch (Exception ex)
        {
            return (false, UiText.Pick($"Yedek yazılamadığı için dışlama kaldırılmadı: {ex.Message}", $"Failed to write exclusion backup before removal: {ex.Message}"), null);
        }

        var removed = 0;
        var errors = new List<string>();
        foreach (var item in items)
        {
            if (item.Value.Any(char.IsControl))
            {
                errors.Add(UiText.Pick($"Geçersiz dışlama atlandı: {item.Value}", $"Skipped invalid exclusion value: {item.Value}"));
                continue;
            }

            string? record = null;
            if (_removed is not null)
            {
                var removal = new RemovedItem(RemovedItem.NewId(), RemovedKind.DefenderExclusion,
                    UiText.Pick($"Defender dışlaması: {item.Value}", $"Defender exclusion: {item.Value}"),
                    item.Category, DateTimeOffset.UtcNow, Path: item.Category, Data: item.Value);
                if (!_removed.Add(removal))
                {
                    errors.Add(UiText.Pick($"{item.Value}: geri alma kaydı yazılamadığı için kaldırılmadı.", $"{item.Value}: left in place, because the undo record could not be written."));
                    continue;
                }
                record = removal.Id;
            }

            var (ok, err) = _removeExclusion(item.Category, item.Value);
            if (ok && !_exclusionExists(item.Category, item.Value))
            {
                removed++;
                continue;
            }

            if (record is not null) _removed!.Remove(record);
            errors.Add($"{item.Category}:{item.Value} -> " + (ok
                ? UiText.Pick("Windows dışlamayı koruyor; hâlâ listede (Kurcalama Koruması ya da grup ilkesi olabilir).", "Windows keeps the exclusion; it is still listed (Tamper Protection or group policy may be the reason).")
                : err));
        }

        if (errors.Count > 0)
        {
            return (removed > 0, UiText.Pick($"{items.Count} dışlamadan {removed} tanesi kaldırıldı. Hatalar: {string.Join("; ", errors)}", $"Removed {removed}/{items.Count} exclusions. Errors: {string.Join("; ", errors)}"), backupPath);
        }

        return (true, UiText.Pick($"{removed} Defender dışlaması kaldırıldı.", $"Removed {removed} Defender exclusion(s)."), backupPath);
    }

    private static string? ExclusionParameter(string category) => category switch
    {
        "Paths" => "-ExclusionPath",
        "Extensions" => "-ExclusionExtension",
        "Processes" => "-ExclusionProcess",
        "IpAddresses" => "-ExclusionIpAddress",
        _ => null
    };

    private static (bool Ok, string Error) RemoveExclusion(string category, string value) => RunMpPreference("Remove-MpPreference", category, value);

    internal static (bool Ok, string Error) AddExclusion(string category, string value) =>
        value.Length == 0 || value.Any(char.IsControl)
            ? (false, UiText.Pick("Kayıt geçersiz.", "The record is not valid."))
            : RunMpPreference("Add-MpPreference", category, value);

    private static bool ExclusionExists(string category, string value)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{ExclusionsRootSubKey}\{category}");
            return key?.GetValue(value) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Unreadable is not proof that it is gone.
            return true;
        }
    }

    private static (bool Ok, string Error) RunMpPreference(string command, string category, string value)
    {
        if (ExclusionParameter(category) is not { } parameter)
            return (false, UiText.Pick($"Desteklenmeyen dışlama türü: {category}", $"Unsupported exclusion category: {category}"));

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                StandardErrorEncoding = ToolOutput.Utf8
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(ToolOutput.PowerShellUtf8 + $"{command} {parameter} '{value.Replace("'", "''")}' -ErrorAction Stop");

            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, UiText.Pick("PowerShell başlatılamadı.", "Failed to launch PowerShell."));

            var error = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(30_000))
                return (false, UiText.Pick("Windows zamanında yanıt vermedi.", "Windows did not answer in time."));
            return proc.ExitCode == 0 ? (true, string.Empty) : (false, error.GetAwaiter().GetResult().Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (false, ex.Message);
        }
    }

    internal QuarantineOperationResult QuarantineFile(string sourcePath, string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || sourcePath.Any(char.IsControl))
            return new QuarantineOperationResult(false, UiText.Pick("Dosya yolu geçersiz.", "Invalid source file path."));

        string fullSource;
        try
        {
            fullSource = Path.GetFullPath(sourcePath.Trim().Trim('"'));
        }
        catch (Exception ex)
        {
            return new QuarantineOperationResult(false, UiText.Pick($"Geçersiz yol: {ex.Message}", $"Invalid path: {ex.Message}"));
        }

        if (FileTrust.IsWindowsSystemDirectoryPath(fullSource))
            return new QuarantineOperationResult(false, UiText.Pick("Windows dosyaları karantinaya alınamaz.", "Protected Windows OS files cannot be quarantined."));

        var appBase = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        if (!string.IsNullOrEmpty(appBase) &&
            fullSource.StartsWith(appBase + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return new QuarantineOperationResult(false, UiText.Pick("Fosheptic'in kendi dosyaları karantinaya alınamaz.", "Fosheptic application files cannot be quarantined."));
        }

        if (!File.Exists(fullSource))
            return new QuarantineOperationResult(false, UiText.Pick("Dosya bulunamadı.", "Target file does not exist."));

        lock (_vaultLock)
        {
            string? unlistedPayload = null;
            try
            {
                Directory.CreateDirectory(_quarantineRoot);
                var entries = LoadManifestUnlocked();

                var plainBytes = File.ReadAllBytes(fullSource);
                var sha256 = Convert.ToHexString(SHA256.HashData(plainBytes)).ToLowerInvariant();
                var id = Guid.NewGuid().ToString("N");
                var vaultFileName = $"{id}.fshq";
                var vaultPath = Path.Combine(_quarantineRoot, vaultFileName);

                var encoded = EncodePassiveXor(plainBytes);
                unlistedPayload = vaultPath;
                File.WriteAllBytes(vaultPath, encoded);

                var entry = new QuarantineEntry(
                    Id: id,
                    OriginalPath: fullSource,
                    FileName: Path.GetFileName(fullSource),
                    Sha256: sha256,
                    OriginalSizeBytes: plainBytes.LongLength,
                    VaultFileName: vaultFileName,
                    Reason: string.IsNullOrWhiteSpace(reason) ? "Manual quarantine" : reason.Trim(),
                    QuarantinedAtUtc: DateTimeOffset.UtcNow);

                entries.Add(entry);
                SaveManifestUnlocked(entries);
                unlistedPayload = null;

                string? stillThere = null;
                try
                {
                    _deleteFile(fullSource);
                    if (File.Exists(fullSource))
                        stillThere = UiText.Pick("dosya hâlâ diskte.", "the file is still on disk.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    stillThere = ex.Message;
                }

                if (stillThere is not null)
                {
                    // The original could not be removed, so there is nothing in quarantine: take the copy back out.
                    entries.Remove(entry);
                    SaveManifestUnlocked(entries);
                    File.Delete(vaultPath);
                    var programs = _holders(fullSource);
                    if (programs.Count > 0)
                        stillThere = UiText.Pick($"dosyayı {string.Join(", ", programs)} kullanıyor. Kapatıp yeniden deneyin.", $"the file is in use by {string.Join(", ", programs)}. Close it and try again.");
                    return new QuarantineOperationResult(false, UiText.Pick($"{entry.FileName} karantinaya alınamadı: {stillThere}", $"{entry.FileName} was not quarantined: {stillThere}"));
                }

                return new QuarantineOperationResult(true, UiText.Pick($"{entry.FileName} karantinaya alındı.", $"Quarantined {entry.FileName} to vault."), entry);
            }
            catch (Exception ex)
            {
                if (unlistedPayload is not null)
                {
                    try { File.Delete(unlistedPayload); } catch { }
                }
                return new QuarantineOperationResult(false, UiText.Pick($"Karantinaya alınamadı: {ex.Message}", $"Quarantine failed: {ex.Message}"));
            }
        }
    }

    /// <summary>Where files from the Windows folder go when they leave quarantine.</summary>
    internal string FallbackRestoreFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// The list lives in the user's profile, where any program of the user can edit it, and this app runs as
    /// administrator. So nothing is written to the Windows folder: a file that came from there is handed to the
    /// user on the desktop, and a record that cannot be real is refused.
    /// </summary>
    private string? RestoreTarget(QuarantineEntry entry)
    {
        if (entry.VaultFileName is null || entry.VaultFileName != Path.GetFileName(entry.VaultFileName)) return null;
        if (RestoreGuard.IsSafeFileTarget(entry.OriginalPath)) return entry.OriginalPath;
        if (string.IsNullOrWhiteSpace(entry.OriginalPath) || entry.OriginalPath.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(entry.OriginalPath) ||
            !RestoreGuard.IsInWindowsFolder(entry.OriginalPath) ||
            FileTrust.IsWindowsSystemDirectoryPath(entry.OriginalPath))
        {
            return null;
        }

        var fallback = Path.Combine(FallbackRestoreFolder, Path.GetFileName(entry.OriginalPath));
        return RestoreGuard.IsSafeFileTarget(fallback) ? fallback : null;
    }

    /// <summary>The place to show before a restore; null when the record would be refused.</summary>
    internal string? PreviewRestoreTarget(QuarantineEntry entry) => RestoreTarget(entry);

    internal QuarantineOperationResult RestoreFile(string entryId, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            return new QuarantineOperationResult(false, UiText.Pick("Karantina kaydı seçilmedi.", "Quarantine entry ID is required."));

        lock (_vaultLock)
        {
            if (!TryLoadManifestUnlocked(out var entries, out var manifestError))
                return new QuarantineOperationResult(false, manifestError);

            var entry = entries.FirstOrDefault(e => e.Id.Equals(entryId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                return new QuarantineOperationResult(false, UiText.Pick("Karantina kaydı listede yok.", "Quarantine entry not found in manifest."));

            if (RestoreTarget(entry) is not { } target)
                return new QuarantineOperationResult(false, UiText.Pick(
                    "Karantina kaydı beklenmeyen bir yeri gösteriyor; dosya geri yüklenmedi.",
                    "The quarantine record points to an unexpected place; the file was not restored."), entry);

            var vaultPath = Path.Combine(_quarantineRoot, entry.VaultFileName);
            if (!File.Exists(vaultPath))
                return new QuarantineOperationResult(false, UiText.Pick("Karantinadaki dosya bulunamadı.", "Quarantined vault payload file is missing."));

            if (File.Exists(target) && !overwrite)
                return new QuarantineOperationResult(false, UiText.Pick($"Aynı adda başka bir dosya var: {target}", $"A file with this name already exists: {target}"), entry);

            try
            {
                var encoded = File.ReadAllBytes(vaultPath);
                if (!TryDecodePassiveXor(encoded, out var plainBytes))
                    return new QuarantineOperationResult(false, UiText.Pick("Karantinadaki dosya bozuk.", "Vault payload header is corrupted or invalid."), entry);

                var actualSha = Convert.ToHexString(SHA256.HashData(plainBytes)).ToLowerInvariant();
                if (!actualSha.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    return new QuarantineOperationResult(false, UiText.Pick("Karantinadaki dosya doğrulanamadı (SHA-256 uyuşmuyor).", "Vault payload SHA-256 integrity check failed."), entry);

                var parentDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                File.WriteAllBytes(target, plainBytes);

                entries.Remove(entry);
                SaveManifestUnlocked(entries);
                File.Delete(vaultPath);

                return new QuarantineOperationResult(true, target == entry.OriginalPath
                    ? UiText.Pick($"{entry.FileName} eski yerine döndü: {target}", $"Restored {entry.FileName} to {target}.")
                    : UiText.Pick(
                        $"Bu dosya Windows klasöründendi; güvenlik için oraya konmadı. Yeni yeri: {target}",
                        $"This file came from the Windows folder. For safety it was not put back there. New place: {target}"), entry);
            }
            catch (Exception ex)
            {
                return new QuarantineOperationResult(false, UiText.Pick($"Geri yüklenemedi: {ex.Message}", $"Restore failed: {ex.Message}"), entry);
            }
        }
    }

    internal QuarantineOperationResult DeleteQuarantined(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            return new QuarantineOperationResult(false, UiText.Pick("Karantina kaydı seçilmedi.", "Quarantine entry ID is required."));

        lock (_vaultLock)
        {
            if (!TryLoadManifestUnlocked(out var entries, out var manifestError))
                return new QuarantineOperationResult(false, manifestError);

            var entry = entries.FirstOrDefault(e => e.Id.Equals(entryId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                return new QuarantineOperationResult(false, UiText.Pick("Karantina kaydı listede yok.", "Quarantine entry not found in manifest."));

            try
            {
                // A changed record must not make an administrator process delete some other file.
            var vaultPath = Path.Combine(_quarantineRoot, Path.GetFileName(entry.VaultFileName));
                entries.Remove(entry);
                SaveManifestUnlocked(entries);

                if (File.Exists(vaultPath))
                    File.Delete(vaultPath);

                return new QuarantineOperationResult(true, UiText.Pick($"{entry.FileName} karantinadan kalıcı olarak silindi.", $"Permanently deleted {entry.FileName} from quarantine."), entry);
            }
            catch (Exception ex)
            {
                return new QuarantineOperationResult(false, UiText.Pick($"Silinemedi: {ex.Message}", $"Delete failed: {ex.Message}"), entry);
            }
        }
    }

    internal IReadOnlyList<QuarantineEntry> ListQuarantined()
    {
        lock (_vaultLock)
        {
            return LoadManifestUnlocked()
                .OrderByDescending(static e => e.QuarantinedAtUtc)
                .ToList();
        }
    }

    private string ManifestBackupPath => _manifestPath + ".bak";

    private bool TryLoadManifestUnlocked(out List<QuarantineEntry> entries, out string error)
    {
        try
        {
            entries = LoadManifestUnlocked();
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            entries = [];
            error = ex.Message;
            return false;
        }
    }

    private List<QuarantineEntry> LoadManifestUnlocked()
    {
        var exists = File.Exists(_manifestPath);
        if (exists && TryReadManifest(_manifestPath, out var current))
            return current;

        if (!exists && !File.Exists(ManifestBackupPath))
            return [];

        // Damaged (or missing while a good copy exists): keep the evidence, then recover.
        var preserved = exists ? PreserveDamagedManifest() : null;
        if (TryReadManifest(ManifestBackupPath, out var recovered))
        {
            WriteAtomically(_manifestPath, File.ReadAllText(ManifestBackupPath));
            return recovered;
        }

        var kept = preserved ?? ManifestBackupPath;
        throw new QuarantineManifestDamagedException(UiText.Pick(
            $"Karantina kayıt dosyası bozuk, yeni karantina işlemi yapılmıyor. Bozuk dosyanın kopyası: {kept}",
            $"The quarantine manifest is damaged, so no new quarantine is performed. A copy of the damaged file is at: {kept}"));
    }

    private static bool TryReadManifest(string path, out List<QuarantineEntry> entries)
    {
        entries = [];
        if (!File.Exists(path))
            return false;

        // Read errors (locked file, access denied) propagate: they do not mean the content is damaged.
        var json = File.ReadAllText(path);
        try
        {
            var parsed = JsonSerializer.Deserialize<List<QuarantineEntry>>(json, JsonOptions);
            if (parsed is null || parsed.Any(static e => e is null || string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.VaultFileName)))
                return false;

            entries = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private string PreserveDamagedManifest()
    {
        var damaged = File.ReadAllBytes(_manifestPath);
        foreach (var existing in Directory.EnumerateFiles(_quarantineRoot, "manifest.damaged-*.json"))
        {
            if (File.ReadAllBytes(existing).AsSpan().SequenceEqual(damaged))
                return existing;
        }

        var copy = Path.Combine(_quarantineRoot, $"manifest.damaged-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}.json");
        File.WriteAllBytes(copy, damaged);
        return copy;
    }

    private void SaveManifestUnlocked(List<QuarantineEntry> entries)
    {
        Directory.CreateDirectory(_quarantineRoot);
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        WriteAtomically(_manifestPath, json);

        try
        {
            WriteAtomically(ManifestBackupPath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The manifest itself is saved; a stale backup is better than failing the operation.
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }

    private static byte[] EncodePassiveXor(ReadOnlySpan<byte> plainBytes)
    {
        var output = new byte[VaultMagic.Length + plainBytes.Length];
        VaultMagic.CopyTo(output, 0);
        for (var i = 0; i < plainBytes.Length; i++)
        {
            output[VaultMagic.Length + i] = (byte)(plainBytes[i] ^ PassiveXorKey[i % PassiveXorKey.Length]);
        }
        return output;
    }

    private static bool TryDecodePassiveXor(ReadOnlySpan<byte> encoded, out byte[] plainBytes)
    {
        plainBytes = [];
        if (encoded.Length < VaultMagic.Length || !encoded[..VaultMagic.Length].SequenceEqual(VaultMagic))
            return false;

        var payloadLen = encoded.Length - VaultMagic.Length;
        plainBytes = new byte[payloadLen];
        for (var i = 0; i < payloadLen; i++)
        {
            plainBytes[i] = (byte)(encoded[VaultMagic.Length + i] ^ PassiveXorKey[i % PassiveXorKey.Length]);
        }
        return true;
    }
}
