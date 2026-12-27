using System.IO;
using System.Net;
using System.Text;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record PrivacyBackupState(
    int? PreviousAllowTelemetry,
    bool AllowTelemetryExisted,
    int? PreviousAdvertisingIdEnabled,
    bool AdvertisingIdExisted,
    int? PreviousDiagTrackStart,
    bool DiagTrackExisted,
    bool? DiagTrackDelayed = null); // absent in older backups

internal sealed record HostsEntry(
    int LineNumber,
    string IpAddress,
    string Hostname,
    string? Comment,
    bool IsEnabled,
    string RawLine);

internal sealed record HostsSaveResult(bool Success, string Message, string? BackupPath);

internal sealed record PrivacyStatusSnapshot(
    bool? TelemetryDisabled,
    bool? AdvertisingIdDisabled,
    bool? DiagTrackDisabled,
    bool HasBackup,
    PerfBackupState? Backup);

internal interface IPrivacyRegistryStore
{
    (bool Exists, int? Value) ReadDword(bool localMachine, string subKey, string valueName);
    bool TryWriteDword(bool localMachine, string subKey, string valueName, int value, out string? error);
    bool TryDeleteValue(bool localMachine, string subKey, string valueName, out string? error);
}

internal sealed class WindowsPrivacyRegistryStore : IPrivacyRegistryStore
{
    internal static readonly WindowsPrivacyRegistryStore Instance = new();

    public (bool Exists, int? Value) ReadDword(bool localMachine, string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows())
            return (false, null);

        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKey);
            if (key is null) return (false, null);
            var raw = key.GetValue(valueName);
            if (raw is null) return (false, null);
            return raw is int i ? (true, i) : (true, Convert.ToInt32(raw));
        }
        catch
        {
            return (false, null);
        }
    }

    public bool TryWriteDword(bool localMachine, string subKey, string valueName, int value, out string? error)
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
            key.SetValue(valueName, value, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            error = localMachine
                ? UiText.Pick("Bu sistem ayarını değiştirmek yönetici izni ister.", "Administrator privileges are required to modify HKLM system settings.")
                : UiText.Pick($"Kayıt defteri değeri yazılamadı: {ex.Message}", $"Unable to update registry value: {ex.Message}");
            return false;
        }
    }

    public bool TryDeleteValue(bool localMachine, string subKey, string valueName, out string? error)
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
                ? UiText.Pick("Bu sistem ayarını geri yüklemek yönetici izni ister.", "Administrator privileges are required to restore HKLM system settings.")
                : UiText.Pick($"Kayıt defteri değeri silinemedi: {ex.Message}", $"Unable to delete registry value: {ex.Message}");
            return false;
        }
    }
}

internal sealed class PrivacyAndHostsManager
{
    internal const string DataCollectionSubKey = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection";
    internal const string AllowTelemetryValue = "AllowTelemetry";

    internal const string AdvertisingSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AdvertisingInfo";
    internal const string AdvertisingValue = "Enabled";

    internal const string DiagTrackSubKey = @"SYSTEM\CurrentControlSet\Services\DiagTrack";
    internal const string DiagTrackStartValue = "Start";

    private readonly PerformanceOptimizer _optimizer;
    private readonly IPrivacyRegistryStore _registry;
    private readonly string _hostsPath;
    private readonly string _backupDir;
    private readonly IServiceControl? _services;
    private readonly Func<bool> _telemetryCanBeOff;

    internal PrivacyAndHostsManager(
        PerformanceOptimizer? optimizer = null,
        IPrivacyRegistryStore? registryStore = null,
        string? hostsPath = null,
        string? backupDir = null,
        IServiceControl? services = null,
        Func<bool>? telemetryCanBeOff = null)
    {
        // With a substitute registry there is no real service to talk to.
        _services = services ?? (registryStore is null ? new WindowsServiceControl() : null);
        _telemetryCanBeOff = telemetryCanBeOff ?? (() => WindowsEdition.AllowsTelemetryOff);
        _optimizer = optimizer ?? new PerformanceOptimizer();
        _registry = registryStore ?? WindowsPrivacyRegistryStore.Instance;
        _hostsPath = string.IsNullOrWhiteSpace(hostsPath) ? GetDefaultHostsPath() : hostsPath;
        _backupDir = string.IsNullOrWhiteSpace(backupDir) ? GetDefaultBackupDir() : backupDir;
    }

    internal static string GetDefaultHostsPath()
    {
        var sysDir = Environment.SystemDirectory;
        if (string.IsNullOrWhiteSpace(sysDir))
            sysDir = @"C:\Windows\System32";
        return Path.Combine(sysDir, "drivers", "etc", "hosts");
    }

    internal static string GetDefaultBackupDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "backups");

    internal PrivacyStatusSnapshot GetPrivacyStatus()
    {
        var (telExists, telVal) = _registry.ReadDword(localMachine: true, DataCollectionSubKey, AllowTelemetryValue);
        var (adExists, adVal) = _registry.ReadDword(localMachine: false, AdvertisingSubKey, AdvertisingValue);
        var (diagExists, diagVal) = _registry.ReadDword(localMachine: true, DiagTrackSubKey, DiagTrackStartValue);
        var backup = _optimizer.ReadBackup();

        return new PrivacyStatusSnapshot(
            TelemetryDisabled: telExists ? telVal == 0 : null,
            AdvertisingIdDisabled: adExists ? adVal == 0 : null,
            DiagTrackDisabled: diagExists ? diagVal == 4 : null,
            HasBackup: backup?.PrivacyBackup is not null || backup is not null,
            Backup: backup);
    }

    internal PerfOperationOutcome DisableWindowsTelemetry(bool disable = true)
    {
        EnsurePrivacyBackupSaved();
        var target = disable ? 0 : 1;
        if (!_registry.TryWriteDword(localMachine: true, DataCollectionSubKey, AllowTelemetryValue, target, out var err))
            return new(false, err ?? UiText.Pick("Telemetri ayarı değiştirilemedi.", "Failed to update Windows Telemetry setting."));
        _optimizer.MarkChanged(PerformanceOptimizer.PrivacySetting);
        if (disable && !_telemetryCanBeOff())
            return new(true, UiText.Pick("Telemetri en aza indirildi (AllowTelemetry = 0).", "Telemetry set to the minimum (AllowTelemetry = 0).") + " " + WindowsEdition.RequiredDataNote);
        return new(true, disable
            ? UiText.Pick("Windows telemetrisi kapatıldı (AllowTelemetry = 0).", "Windows Telemetry policy set to Security/Off (AllowTelemetry = 0).")
            : UiText.Pick("Windows telemetrisi temel düzeye alındı (AllowTelemetry = 1).", "Windows Telemetry policy set to Basic (AllowTelemetry = 1)."));
    }

    internal PerfOperationOutcome DisableAdvertisingId(bool disable = true)
    {
        EnsurePrivacyBackupSaved();
        var target = disable ? 0 : 1;
        if (!_registry.TryWriteDword(localMachine: false, AdvertisingSubKey, AdvertisingValue, target, out var err))
            return new(false, err ?? UiText.Pick("Reklam kimliği ayarı değiştirilemedi.", "Failed to update Advertising ID setting."));
        _optimizer.MarkChanged(PerformanceOptimizer.PrivacySetting);
        return new(true, disable
            ? UiText.Pick("Reklam kimliği kapatıldı.", "Windows Advertising ID disabled (Enabled = 0).")
            : UiText.Pick("Reklam kimliği açıldı.", "Windows Advertising ID enabled (Enabled = 1)."));
    }

    internal PerfOperationOutcome DisableDiagTrackService(bool disable = true)
    {
        EnsurePrivacyBackupSaved();
        var target = disable ? 4 : 2;
        if (_services is null)
        {
            if (!_registry.TryWriteDword(localMachine: true, DiagTrackSubKey, DiagTrackStartValue, target, out var err))
                return new(false, err ?? UiText.Pick("DiagTrack hizmetinin başlangıç türü değiştirilemedi.", "Failed to update DiagTrack service startup mode."));
        }
        else
        {
            var set = _services.SetStart("DiagTrack", target);
            if (!set.Ok)
                return new(false, UiText.Pick($"DiagTrack hizmetinin başlangıç türü değiştirilemedi: {set.Error}", $"Could not change the DiagTrack start type: {set.Error}"));
        }
        _optimizer.MarkChanged(PerformanceOptimizer.PrivacySetting);

        // The new start type counts from the next start; what runs now has to be stopped or started as well.
        var change = _services is null ? (Ok: true, Error: string.Empty) : disable ? _services.Stop("DiagTrack") : _services.Start("DiagTrack");
        if (!change.Ok)
        {
            return new(false, disable
                ? UiText.Pick($"DiagTrack devre dışı bırakıldı ama şu an çalışmayı sürdürüyor (yeniden başlatınca kapanır): {change.Error}", $"DiagTrack is disabled but still running (it stops after a restart): {change.Error}")
                : UiText.Pick($"DiagTrack otomatiğe alındı ama şimdi başlatılamadı: {change.Error}", $"DiagTrack is set to automatic but could not be started now: {change.Error}"));
        }
        return new(true, disable
            ? UiText.Pick("Telemetri hizmeti (DiagTrack) durduruldu ve devre dışı bırakıldı.", "The telemetry service (DiagTrack) was stopped and disabled.")
            : UiText.Pick("Telemetri hizmeti (DiagTrack) otomatik başlatmaya alındı ve başlatıldı.", "The telemetry service (DiagTrack) was set to automatic and started."));
    }

    internal PerfOperationOutcome RestorePrivacyDefaults()
    {
        var backup = _optimizer.ReadBackup();
        if (backup?.PrivacyBackup is null)
            return new(false, UiText.Pick("Kayıtlı gizlilik yedeği yok.", "No saved privacy baseline found in perf-backup.json."));

        var (ok, notes) = RestorePrivacyState(backup.PrivacyBackup, _registry, _services);
        if (ok)
        {
            // The other settings in this file stay undoable; only the privacy part is done.
            _optimizer.WriteBackup(backup with
            {
                PrivacyBackup = null,
                ChangedSettings = backup.ChangedSettings?.Where(s => s != PerformanceOptimizer.PrivacySetting).ToList()
            });
        }
        return new(ok, notes.Count > 0
            ? UiText.Pick($"Gizlilik ayarları geri yüklendi ({string.Join(", ", notes)}).", $"Privacy & telemetry settings restored ({string.Join(", ", notes)}).")
            : UiText.Pick("Gizlilik ayarları geri yüklenemedi.", "Could not restore saved privacy settings."));
    }

    internal static PrivacyBackupState CaptureCurrentPrivacyState(IPrivacyRegistryStore? store = null)
    {
        var reg = store ?? WindowsPrivacyRegistryStore.Instance;
        var (telExists, telVal) = reg.ReadDword(localMachine: true, DataCollectionSubKey, AllowTelemetryValue);
        var (adExists, adVal) = reg.ReadDword(localMachine: false, AdvertisingSubKey, AdvertisingValue);
        var (diagExists, diagVal) = reg.ReadDword(localMachine: true, DiagTrackSubKey, DiagTrackStartValue);

        return new PrivacyBackupState(
            PreviousAllowTelemetry: telVal,
            AllowTelemetryExisted: telExists,
            PreviousAdvertisingIdEnabled: adVal,
            AdvertisingIdExisted: adExists,
            PreviousDiagTrackStart: diagVal,
            DiagTrackExisted: diagExists,
            DiagTrackDelayed: reg.ReadDword(localMachine: true, DiagTrackSubKey, "DelayedAutostart").Value == 1);
    }

    internal static (bool Success, List<string> RestoredItems) RestorePrivacyState(
        PrivacyBackupState backup,
        IPrivacyRegistryStore? store = null,
        IServiceControl? services = null)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var reg = store ?? WindowsPrivacyRegistryStore.Instance;
        // The Windows registry means this PC: its service manager has to hear of the change.
        services ??= ReferenceEquals(reg, WindowsPrivacyRegistryStore.Instance) ? new WindowsServiceControl() : null;
        var restored = new List<string>();
        var okAll = true;

        if (backup.AllowTelemetryExisted && backup.PreviousAllowTelemetry is int prevTel)
        {
            if (reg.TryWriteDword(localMachine: true, DataCollectionSubKey, AllowTelemetryValue, prevTel, out _))
                restored.Add("AllowTelemetry");
            else
                okAll = false;
        }
        else if (!backup.AllowTelemetryExisted)
        {
            if (reg.TryDeleteValue(localMachine: true, DataCollectionSubKey, AllowTelemetryValue, out _))
                restored.Add("AllowTelemetry");
            else
                okAll = false;
        }

        if (backup.AdvertisingIdExisted && backup.PreviousAdvertisingIdEnabled is int prevAd)
        {
            if (reg.TryWriteDword(localMachine: false, AdvertisingSubKey, AdvertisingValue, prevAd, out _))
                restored.Add("AdvertisingId");
            else
                okAll = false;
        }
        else if (!backup.AdvertisingIdExisted)
        {
            if (reg.TryDeleteValue(localMachine: false, AdvertisingSubKey, AdvertisingValue, out _))
                restored.Add("AdvertisingId");
            else
                okAll = false;
        }

        if (services is not null && backup.DiagTrackExisted && backup.PreviousDiagTrackStart is int previousStart)
        {
            // A service that was automatic is started again; one that cannot be is reported as not restored.
            if (services.SetStart("DiagTrack", previousStart, backup.DiagTrackDelayed).Ok && (previousStart != 2 || services.Start("DiagTrack").Ok))
                restored.Add("DiagTrack");
            else
                okAll = false;
        }
        else if (backup.DiagTrackExisted && backup.PreviousDiagTrackStart is int prevDiag)
        {
            if (reg.TryWriteDword(localMachine: true, DiagTrackSubKey, DiagTrackStartValue, prevDiag, out _))
                restored.Add("DiagTrack");
            else
                okAll = false;
        }
        else if (!backup.DiagTrackExisted)
        {
            if (reg.TryDeleteValue(localMachine: true, DiagTrackSubKey, DiagTrackStartValue, out _))
                restored.Add("DiagTrack");
            else
                okAll = false;
        }

        return (okAll, restored);
    }

    private sealed record HostsLine(string Text, string Ending);
    private sealed record HostsDocument(byte[] Bytes, byte[] Preamble, Encoding Encoding, List<HostsLine> Lines);

    /// <summary>HOSTS content as last shown to the user; null until read.</summary>
    private byte[]? _loadedHosts;

    internal List<HostsEntry> ReadHostsEntries()
    {
        if (!File.Exists(_hostsPath))
        {
            _loadedHosts = null;
            return [];
        }

        try
        {
            var document = LoadHostsDocument(_hostsPath);
            _loadedHosts = document.Bytes;
            return ParseHostsDocument(document);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _loadedHosts = []; // an unread file must never be saved over
            return [];
        }
    }

    internal static List<HostsEntry> ReadHostsEntries(string? hostsPath)
    {
        var path = string.IsNullOrWhiteSpace(hostsPath) ? GetDefaultHostsPath() : hostsPath;
        if (!File.Exists(path))
            return [];

        try
        {
            return ParseHostsDocument(LoadHostsDocument(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static readonly HashSet<(string, string)> WindowsSamples =
        [("102.54.94.97", "rhino.acme.com"), ("38.25.63.10", "x.acme.com"), ("127.0.0.1", "localhost"), ("::1", "localhost")];

    /// <summary>The commented lines every new Windows has in this file; they look like rules that were turned off.</summary>
    internal static bool IsWindowsSample(HostsEntry e) => !e.IsEnabled && WindowsSamples.Contains((e.IpAddress, e.Hostname));

    /// <summary>The host in what the user typed, a name or a pasted address; null when there is none.</summary>
    internal static string? HostFromInput(string? input)
    {
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0) return null;
        if (!Uri.TryCreate(text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text, UriKind.Absolute, out var uri)) return null;
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return host.Contains('.') && uri.HostNameType == UriHostNameType.Dns && IsValidHostnameToken(host) ? host : null;
    }

    private static List<HostsEntry> ParseHostsDocument(HostsDocument document) =>
        document.Lines.SelectMany(static (line, i) => ParseHostsLine(line.Text, i + 1).Entries).ToList();

    private static HostsDocument LoadHostsDocument(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Encoding encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        byte[] preamble = [];
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
            preamble = Encoding.UTF8.GetPreamble();
        else if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble))
            (encoding, preamble) = (Encoding.Unicode, Encoding.Unicode.GetPreamble());
        else if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble))
            (encoding, preamble) = (Encoding.BigEndianUnicode, Encoding.BigEndianUnicode.GetPreamble());

        var body = bytes.AsSpan(preamble.Length);
        var text = encoding.GetString(body);
        if (!body.SequenceEqual(encoding.GetBytes(text)))
        {
            // ANSI comments and the like: Latin-1 maps every byte to one character and back.
            encoding = Encoding.Latin1;
            text = encoding.GetString(body);
        }

        var lines = new List<HostsLine>();
        var start = 0;
        while (start < text.Length)
        {
            var end = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (end < 0)
            {
                lines.Add(new HostsLine(text[start..], string.Empty));
                break;
            }

            end += start;
            var length = text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1;
            lines.Add(new HostsLine(text[start..end], text.Substring(end, length)));
            start = end + length;
        }

        return new HostsDocument(bytes, preamble, encoding, lines);
    }

    private static (List<HostsEntry> Entries, List<string> SkippedTokens) ParseHostsLine(string raw, int lineNumber)
    {
        var entries = new List<HostsEntry>();
        var skipped = new List<string>();
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return (entries, skipped);

        var isEnabled = true;
        var body = trimmed;
        if (trimmed.StartsWith('#'))
        {
            isEnabled = false;
            body = trimmed.TrimStart('#').TrimStart();
        }

        if (string.IsNullOrWhiteSpace(body))
            return (entries, skipped);

        string? comment = null;
        var commentIdx = body.IndexOf('#');
        if (commentIdx >= 0)
        {
            comment = body[(commentIdx + 1)..].Trim();
            if (comment.Length == 0) comment = null;
            body = body[..commentIdx].Trim();
        }

        var tokens = body.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
            return (entries, skipped);

        if (!IPAddress.TryParse(tokens[0], out var ip))
            return (entries, skipped);

        var ipText = ip.ToString();
        for (var h = 1; h < tokens.Length; h++)
        {
            var host = tokens[h].Trim();
            if (!IsValidHostnameToken(host))
            {
                skipped.Add(host);
                continue;
            }

            entries.Add(new HostsEntry(
                LineNumber: lineNumber,
                IpAddress: ipText,
                Hostname: host,
                Comment: comment,
                IsEnabled: isEnabled,
                RawLine: raw));
        }

        return (entries, skipped);
    }

    /// <summary>Puts a saved copy back byte for byte, after keeping a copy of the file as it is now.</summary>
    internal static HostsSaveResult RestoreHostsBackup(string backupFile, string hostsPath, string backupDir)
    {
        if (IsExistingReparsePoint(hostsPath) || IsExistingReparsePoint(Path.GetDirectoryName(hostsPath)) ||
            IsExistingReparsePoint(backupDir) || IsExistingReparsePoint(backupFile))
        {
            return new(false, UiText.Pick("HOSTS ya da yedek klasörü bir bağlantı olduğu için dosya değiştirilmedi.", "Refusing to modify HOSTS or backup directory because a symbolic link or junction was detected."), null);
        }

        var tmp = hostsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var saved = File.ReadAllBytes(backupFile);
            string? current = null;
            if (File.Exists(hostsPath))
            {
                current = Path.Combine(backupDir, $"hosts-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}.bak");
                File.Copy(hostsPath, current);
            }

            File.WriteAllBytes(tmp, saved);
            if (File.Exists(hostsPath)) File.Replace(tmp, hostsPath, destinationBackupFileName: null);
            else File.Move(tmp, hostsPath);
            return new(true, UiText.Pick("HOSTS dosyası eski haline döndü.", "The HOSTS file was restored."), current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(false, UiText.Pick("HOSTS dosyası geri yüklenemedi: ", "The HOSTS file could not be restored: ") + ex.Message, null);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal HostsSaveResult SaveHostsWithBackup(IEnumerable<HostsEntry> entries) =>
        SaveHosts(entries, _hostsPath, _backupDir, _loadedHosts);

    internal static HostsSaveResult SaveHostsWithBackup(
        IEnumerable<HostsEntry> entries,
        string? hostsPath,
        string? backupDir) =>
        SaveHosts(entries, hostsPath, backupDir, expectedContent: null);

    /// <summary>
    /// Rewrites only the lines the user changed. Entries carrying a RawLine are matched to the line they
    /// were read from; entries without one are appended.
    /// </summary>
    private static HostsSaveResult SaveHosts(
        IEnumerable<HostsEntry> entries,
        string? hostsPath,
        string? backupDir,
        byte[]? expectedContent)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var targetHosts = string.IsNullOrWhiteSpace(hostsPath) ? GetDefaultHostsPath() : hostsPath;
        var targetBackupDir = string.IsNullOrWhiteSpace(backupDir) ? GetDefaultBackupDir() : backupDir;

        var entryList = entries.ToList();
        foreach (var entry in entryList)
        {
            if (string.IsNullOrWhiteSpace(entry.IpAddress) || !IPAddress.TryParse(entry.IpAddress.Trim(), out _))
                return new(false, UiText.Pick($"HOSTS satırında geçersiz IP adresi: '{entry.IpAddress}'.", $"Invalid IP address in HOSTS entry: '{entry.IpAddress}'."), null);

            if (!IsValidHostnameToken(entry.Hostname))
                return new(false, UiText.Pick($"HOSTS satırında geçersiz alan adı: '{entry.Hostname}'.", $"Invalid hostname in HOSTS entry: '{entry.Hostname}'."), null);
        }

        if (IsExistingReparsePoint(targetHosts) ||
            IsExistingReparsePoint(Path.GetDirectoryName(targetHosts)) ||
            IsExistingReparsePoint(targetBackupDir))
        {
            return new(false, UiText.Pick("HOSTS ya da yedek klasörü bir bağlantı olduğu için dosya değiştirilmedi.", "Refusing to modify HOSTS or backup directory because a symbolic link or junction was detected."), null);
        }

        string? backupPath = null;
        HostsDocument document;
        try
        {
            Directory.CreateDirectory(targetBackupDir);
            backupPath = Path.Combine(
                targetBackupDir,
                $"hosts-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}.bak");

            document = File.Exists(targetHosts)
                ? LoadHostsDocument(targetHosts)
                : new HostsDocument([], [], new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), []);

            File.WriteAllBytes(backupPath, document.Bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(false, UiText.Pick($"HOSTS yedeklenemediği için değiştirilmedi: {ex.Message}", $"Could not create HOSTS backup before editing: {ex.Message}"), null);
        }

        var stale = new HostsSaveResult(false, UiText.Pick(
            "HOSTS dosyası okunduktan sonra değişmiş. Listeyi yenileyip değişikliklerinizi tekrar yapın.",
            "The HOSTS file changed after it was read. Reload the list and make your changes again."), backupPath);
        if (expectedContent is not null && !expectedContent.AsSpan().SequenceEqual(document.Bytes))
            return stale;

        var fromFile = entryList.Where(static e => !string.IsNullOrEmpty(e.RawLine)).ToList();
        if (fromFile.Any(e => e.LineNumber < 1 || e.LineNumber > document.Lines.Count ||
                              document.Lines[e.LineNumber - 1].Text != e.RawLine))
        {
            return stale;
        }

        var byLine = fromFile.ToLookup(static e => e.LineNumber);
        var newline = document.Lines.FirstOrDefault(static l => l.Ending.Length > 0)?.Ending ?? "\r\n";
        var output = new List<HostsLine>();

        for (var i = 0; i < document.Lines.Count; i++)
        {
            var line = document.Lines[i];
            var (parsed, skippedTokens) = ParseHostsLine(line.Text, i + 1);
            var kept = byLine[i + 1].ToList();

            // Comments, blank and unrecognised lines, and lines the user left alone stay as they are.
            if (parsed.Count == 0 || parsed.Select(HostsIdentity).SequenceEqual(kept.Select(HostsIdentity)))
            {
                output.Add(line);
                continue;
            }

            var replacement = kept.Select(FormatHostsEntry).ToList();
            if (kept.Count > 0 && skippedTokens.Count > 0)
            {
                var prefix = parsed[0].IsEnabled ? string.Empty : "# ";
                replacement.Add($"{prefix}{parsed[0].IpAddress}\t{string.Join(' ', skippedTokens)}");
            }

            for (var r = 0; r < replacement.Count; r++)
                output.Add(new HostsLine(replacement[r], r == replacement.Count - 1 ? line.Ending : newline));
        }

        var added = entryList.Where(static e => string.IsNullOrEmpty(e.RawLine)).ToList();
        if (added.Count > 0)
        {
            if (output.Count > 0 && output[^1].Ending.Length == 0)
                output[^1] = output[^1] with { Ending = newline };
            output.AddRange(added.Select(e => new HostsLine(FormatHostsEntry(e), newline)));
        }

        using var content = new MemoryStream();
        content.Write(document.Preamble);
        foreach (var line in output)
        {
            var text = line.Text + line.Ending;
            var encoding = document.Encoding.CodePage == Encoding.Latin1.CodePage && text.Any(static ch => ch > 0xFF)
                ? Encoding.UTF8
                : document.Encoding;
            content.Write(encoding.GetBytes(text));
        }

        try
        {
            var parent = Path.GetDirectoryName(targetHosts);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            var tmp = targetHosts + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    content.WriteTo(stream);
                    stream.Flush(flushToDisk: true);
                }

                // Replace keeps the original file's permissions and attributes.
                if (File.Exists(targetHosts))
                    File.Replace(tmp, targetHosts, destinationBackupFileName: null);
                else
                    File.Move(tmp, targetHosts);
            }
            finally
            {
                if (File.Exists(tmp))
                {
                    try { File.Delete(tmp); } catch { }
                }
            }

            return new(true, UiText.Pick($"HOSTS kaydedildi ({entryList.Count} satır). Yedeği alındı.", $"HOSTS saved ({entryList.Count} entries). Backup created."), backupPath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new(false, UiText.Pick($"HOSTS dosyasını değiştirmek yönetici izni ister ({ex.Message}).", $"Administrator privileges are required to update HOSTS ({ex.Message})."), backupPath);
        }
    }

    private static (bool, string, string, string) HostsIdentity(HostsEntry e) =>
        (e.IsEnabled, e.IpAddress.Trim(), e.Hostname.Trim(), e.Comment?.Trim() ?? string.Empty);

    private static string FormatHostsEntry(HostsEntry entry)
    {
        var comment = string.IsNullOrWhiteSpace(entry.Comment)
            ? string.Empty
            : " # " + entry.Comment.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        var prefix = entry.IsEnabled ? string.Empty : "# ";
        return $"{prefix}{entry.IpAddress.Trim()}\t{entry.Hostname.Trim()}{comment}";
    }

    internal static bool IsExistingReparsePoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    internal static bool IsValidHostnameToken(string? hostname)
    {
        if (string.IsNullOrWhiteSpace(hostname))
            return false;

        var s = hostname.Trim();
        if (s.Length > 253 || s.Contains('\r') || s.Contains('\n') || s.Contains(' ') || s.Contains('\t') || s.Contains('#'))
            return false;

        foreach (var ch in s)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_'))
                return false;
        }
        return true;
    }

    private void EnsurePrivacyBackupSaved()
    {
        var existing = _optimizer.ReadBackup();
        if (existing is null)
        {
            var backup = _optimizer.CaptureAndSaveBackup(overwrite: false);
            if (backup.PrivacyBackup is null)
            {
                var updated = backup with { PrivacyBackup = CaptureCurrentPrivacyState(_registry) };
                _optimizer.WriteBackup(updated);
            }
            else if (!ReferenceEquals(_registry, WindowsPrivacyRegistryStore.Instance))
            {
                var updated = backup with { PrivacyBackup = CaptureCurrentPrivacyState(_registry) };
                _optimizer.WriteBackup(updated);
            }
            return;
        }

        if (existing.PrivacyBackup is null)
        {
            var updated = existing with { PrivacyBackup = CaptureCurrentPrivacyState(_registry) };
            _optimizer.WriteBackup(updated);
        }
    }
}
