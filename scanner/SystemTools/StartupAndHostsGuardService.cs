using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record StartupGuardItem(
    string Hive,
    string SubKeyPath,
    string ValueName,
    string Command);

internal sealed record GuardBaselineSnapshot(
    DateTimeOffset CapturedAtUtc,
    IReadOnlyList<StartupGuardItem> StartupEntries,
    IReadOnlyList<string> HostsLines,
    string RawHostsContent,
    int Coverage = 0);

internal sealed record GuardChangeReport(
    bool HasBaseline,
    IReadOnlyList<StartupGuardItem> NewStartupEntries,
    bool HostsModified,
    IReadOnlyList<string> AddedHostsLines,
    IReadOnlyList<string> RemovedHostsLines,
    bool OldBaseline = false,
    bool HostsUnreadable = false);

internal sealed record GuardActionResult(
    bool Success,
    string Message);

internal interface IGuardRegistryStore
{
    IReadOnlyList<(string ValueName, string Command)> ReadRunValues(bool localMachine, string subKeyPath);
    bool TryDeleteValue(bool localMachine, string subKeyPath, string valueName, out string? error);
}

internal sealed class WindowsGuardRegistryStore : IGuardRegistryStore
{
    internal static readonly WindowsGuardRegistryStore Instance = new();

    public IReadOnlyList<(string ValueName, string Command)> ReadRunValues(bool localMachine, string subKeyPath)
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var list = new List<(string, string)>();
        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKeyPath);
            if (key is null)
                return list;

            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var val = key.GetValue(name)?.ToString() ?? string.Empty;
                list.Add((name, val));
            }
        }
        catch
        {
            // Ignore restricted registry reads
        }

        return list;
    }

    public bool TryDeleteValue(bool localMachine, string subKeyPath, string valueName, out string? error)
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
            using var key = root.OpenSubKey(subKeyPath, writable: true);
            if (key is null)
                return true;

            if (key.GetValue(valueName) is not null)
                key.DeleteValue(valueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

internal sealed class StartupAndHostsGuardService
{
    internal const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string HklmRunSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    internal const string Run32SubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>A baseline with a smaller number looked at HKCU and HKLM Run only.</summary>
    private const int Coverage = 2;

    private static readonly (bool Machine, string Hive, string SubKey)[] RunKeys =
    [
        (false, "HKCU", RunSubKey),
        (true, "HKLM", HklmRunSubKey),
        (true, "HKLM", Run32SubKey),
        (false, "HKCU", RunSubKey + "Once"),
        (true, "HKLM", HklmRunSubKey + "Once"),
        (true, "HKLM", Run32SubKey + "Once")
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly IGuardRegistryStore _registry;
    private readonly IStartupSources? _startup;
    private readonly string _baselinePath;
    private readonly string _hostsPath;
    private readonly string _hostsBackupPath;

    internal StartupAndHostsGuardService(
        IGuardRegistryStore? registryStore = null,
        string? baselinePath = null,
        string? hostsPath = null,
        string? hostsBackupPath = null,
        IStartupSources? startupSources = null)
    {
        _registry = registryStore ?? WindowsGuardRegistryStore.Instance;
        _startup = startupSources ?? (registryStore is null && OperatingSystem.IsWindows() ? new WindowsStartupSources() : null);

        var foshepticAppData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FOSHEPTIC");

        _baselinePath = string.IsNullOrWhiteSpace(baselinePath)
            ? Path.Combine(foshepticAppData, "startup-hosts-baseline.json")
            : Path.GetFullPath(baselinePath);

        _hostsPath = string.IsNullOrWhiteSpace(hostsPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "drivers",
                "etc",
                "hosts")
            : Path.GetFullPath(hostsPath);

        _hostsBackupPath = string.IsNullOrWhiteSpace(hostsBackupPath)
            ? Path.Combine(foshepticAppData, "hosts-guard-backup.txt")
            : Path.GetFullPath(hostsBackupPath);
    }

    /// <summary>The earlier baseline and HOSTS copy are kept under a dated name.</summary>
    internal GuardBaselineSnapshot CaptureBaseline()
    {
        var entries = ReadCurrentStartupEntries();
        // Saved as empty, a file that could not be read would later be "restored" as empty.
        var rawHosts = ReadRawHosts() ?? throw new IOException(UiText.Pick("HOSTS dosyası okunamadı.", "The HOSTS file could not be read."));
        var hostsLines = ParseNonCommentHostsLines(rawHosts);

        var snapshot = new GuardBaselineSnapshot(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            StartupEntries: entries,
            HostsLines: hostsLines,
            RawHostsContent: rawHosts,
            Coverage: Coverage);

        var stamp = Stamp();
        foreach (var path in new[] { _baselinePath, _hostsBackupPath })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
                File.Copy(path, $"{path}.{stamp}.bak", overwrite: true);
        }
        File.WriteAllText(_baselinePath, JsonSerializer.Serialize(snapshot, JsonOptions));
        File.WriteAllText(_hostsBackupPath, rawHosts);

        return snapshot;
    }

    private static string Stamp() => DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);

    internal GuardBaselineSnapshot? LoadBaseline()
    {
        if (!File.Exists(_baselinePath))
            return null;

        try
        {
            var json = File.ReadAllText(_baselinePath);
            return JsonSerializer.Deserialize<GuardBaselineSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    internal GuardChangeReport CheckForChanges()
    {
        var baseline = LoadBaseline();
        if (baseline is null)
            return new GuardChangeReport(false, [], false, [], []);

        var oldBaseline = baseline.Coverage < Coverage;
        var currentEntries = ReadCurrentStartupEntries()
            .Where(e => !oldBaseline || e.SubKeyPath == RunSubKey || e.SubKeyPath == HklmRunSubKey);
        var baselineSet = new HashSet<string>(
            baseline.StartupEntries.Select(BuildEntryKey),
            StringComparer.OrdinalIgnoreCase);

        var newEntries = currentEntries
            .Where(e => !baselineSet.Contains(BuildEntryKey(e)))
            .ToList();

        if (ReadRawHosts() is not { } rawHosts)
            return new GuardChangeReport(true, newEntries, false, [], [], oldBaseline, HostsUnreadable: true);

        var (addedHosts, removedHosts) = Compare(baseline.HostsLines, ParseNonCommentHostsLines(rawHosts));
        var hostsModified = addedHosts.Count > 0 || removedHosts.Count > 0;
        return new GuardChangeReport(true, newEntries, hostsModified, addedHosts, removedHosts, oldBaseline);
    }

    private static (List<string> Added, List<string> Removed) Compare(IReadOnlyList<string> before, IReadOnlyList<string> now) =>
        (now.Except(before, StringComparer.OrdinalIgnoreCase).ToList(), before.Except(now, StringComparer.OrdinalIgnoreCase).ToList());

    /// <summary>
    /// Switches the entry off the way Task Manager does, so it can be switched back on and stays off when the program
    /// writes it again. RunOnce entries cannot be switched off; they are saved to a file and deleted.
    /// </summary>
    internal GuardActionResult BlockStartupEntry(StartupGuardItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_startup is not null && !item.SubKeyPath.EndsWith("Once", StringComparison.OrdinalIgnoreCase))
        {
            var done = item.Hive switch
            {
                "Task" => _startup.SetTaskEnabled(item.ValueName, false),
                "App" => _startup.WritePackagedTask(item.ValueName, 1),
                _ => _startup.WriteApproved(SourceOf(item), item.ValueName, StartupManager.BuildStartupApprovedBytes(false))
            };
            return done
                ? new GuardActionResult(true, UiText.Pick(
                    $"'{item.ValueName}' kapatıldı; Açılış Programları sayfasından geri açabilirsiniz.",
                    $"'{item.ValueName}' was switched off; you can switch it on again on the Startup Apps page."))
                : new GuardActionResult(false, UiText.Pick($"'{item.ValueName}' kapatılamadı.", $"'{item.ValueName}' could not be switched off."));
        }

        var isHklm = item.Hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase);
        var subKey = string.IsNullOrWhiteSpace(item.SubKeyPath)
            ? (isHklm ? HklmRunSubKey : RunSubKey)
            : item.SubKeyPath;
        var saved = Path.Combine(Path.GetDirectoryName(_baselinePath)!, "startup-removed.txt");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            File.AppendAllText(saved, $"{Stamp()}\t{item.Hive}\\{subKey}\t{item.ValueName}\t{item.Command}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new GuardActionResult(false, UiText.Pick($"'{item.ValueName}' yedeklenemediği için silinmedi: {ex.Message}", $"'{item.ValueName}' was not removed because it could not be backed up: {ex.Message}"));
        }

        if (!_registry.TryDeleteValue(isHklm, subKey, item.ValueName, out var err))
        {
            return new GuardActionResult(false, UiText.Pick($"'{item.ValueName}' başlangıç kaydı silinemedi: {err}", $"Failed to remove startup entry '{item.ValueName}': {err}"));
        }

        return new GuardActionResult(true, UiText.Pick($"'{item.ValueName}' başlangıç kaydı silindi; kopyası: {saved}", $"Removed startup entry '{item.ValueName}'; a copy is in {saved}"));
    }

    private static StartupSourceKind SourceOf(StartupGuardItem item) => item.Hive switch
    {
        "Folder" => Enum.Parse<StartupSourceKind>(item.SubKeyPath),
        "HKLM" => item.SubKeyPath == Run32SubKey ? StartupSourceKind.MachineRun32 : StartupSourceKind.MachineRun,
        _ => StartupSourceKind.UserRun
    };

    /// <summary>What restoring the saved copy would bring back and what it would drop; null without a copy.</summary>
    internal (IReadOnlyList<string> Returns, IReadOnlyList<string> Drops)? PreviewHostsRestore()
    {
        if (BackupContent() is not { } backup)
            return null;
        var (added, removed) = Compare(ParseNonCommentHostsLines(backup), ParseNonCommentHostsLines(ReadRawHosts()));
        return (removed, added);
    }

    private string? BackupContent() =>
        File.Exists(_hostsBackupPath) ? File.ReadAllText(_hostsBackupPath) : LoadBaseline()?.RawHostsContent;

    internal GuardActionResult RestoreHostsBackup()
    {
        var backupContent = BackupContent();
        if (backupContent is null)
            return new GuardActionResult(false, UiText.Pick("HOSTS yedeği yok.", "No hosts baseline backup was found."));

        var current = ReadRawHosts();
        if (string.IsNullOrWhiteSpace(backupContent) && !string.IsNullOrWhiteSpace(current))
            return new GuardActionResult(false, UiText.Pick("Kayıtlı HOSTS kopyası boş; dosyanız değiştirilmedi.", "The saved HOSTS copy is empty; your file was left as it is."));

        try
        {
            var dir = Path.GetDirectoryName(_hostsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var saved = string.Empty;
            if (File.Exists(_hostsPath))
            {
                saved = Path.Combine(Path.GetDirectoryName(_hostsBackupPath)!, $"hosts-guard-before-restore-{Stamp()}.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                File.Copy(_hostsPath, saved);
            }

            File.WriteAllText(_hostsPath, backupContent);
            return new GuardActionResult(true, saved.Length == 0
                ? UiText.Pick("HOSTS dosyası yedekten geri yüklendi.", "Restored hosts file from guard backup.")
                : UiText.Pick($"HOSTS dosyası yedekten geri yüklendi. Önceki hali: {saved}", $"Restored hosts file from guard backup. The previous one is in {saved}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new GuardActionResult(false, UiText.Pick($"HOSTS dosyası geri yüklenemedi: {ex.Message}", $"Failed to restore hosts file: {ex.Message}"));
        }
    }

    internal static IReadOnlyList<string> ParseNonCommentHostsLines(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];

        var result = new List<string>();
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var hashIdx = line.IndexOf('#');
            var stripped = (hashIdx >= 0 ? line[..hashIdx] : line).Trim();
            if (stripped.Length == 0)
                continue;

            var normalized = string.Join(' ', stripped.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (normalized.Length > 0)
                result.Add(normalized);
        }

        return result;
    }

    /// <summary>Everything that starts with Windows and is switched on.</summary>
    private IReadOnlyList<StartupGuardItem> ReadCurrentStartupEntries()
    {
        var items = new List<StartupGuardItem>();

        foreach (var (machine, hive, subKey) in RunKeys)
        {
            foreach (var (name, cmd) in _registry.ReadRunValues(machine, subKey))
            {
                var item = new StartupGuardItem(hive, subKey, name, cmd);
                if (_startup is null || subKey.EndsWith("Once", StringComparison.Ordinal) || IsOn(SourceOf(item), name))
                    items.Add(item);
            }
        }

        if (_startup is null) return items;

        foreach (var source in new[] { StartupSourceKind.UserFolder, StartupSourceKind.CommonFolder })
        {
            items.AddRange(_startup.ReadFolderItems(source)
                .Where(i => IsOn(source, i.Name))
                .Select(i => new StartupGuardItem("Folder", source.ToString(), i.Name, i.Target)));
        }

        items.AddRange(_startup.ReadLogonTasks()
            .Where(t => t.Enabled)
            .Select(t => new StartupGuardItem("Task", string.Empty, t.FullName, $"{t.Command} {t.Arguments}".Trim())));
        items.AddRange(_startup.ReadPackagedTasks()
            .Where(t => StartupManager.IsPackagedTaskOn(t.State))
            .Select(t => new StartupGuardItem("App", string.Empty, t.Key, StartupManager.PackagedName(t.Key))));

        return items;
    }

    private bool IsOn(StartupSourceKind source, string name) =>
        StartupManager.ParseStartupApprovedEnabled(_startup!.ReadApproved(source, name));

    /// <summary>Null when the file is there but cannot be read.</summary>
    private string? ReadRawHosts()
    {
        try
        {
            return File.Exists(_hostsPath) ? File.ReadAllText(_hostsPath) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string BuildEntryKey(StartupGuardItem item) =>
        $"{item.Hive}|{item.SubKeyPath}|{item.ValueName}|{item.Command}";
}
