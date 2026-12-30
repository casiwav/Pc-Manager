using System.Buffers.Binary;
using System.IO;
using System.Management;
using System.Text;
using System.Text.Json;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record IfeoHijackEntry(
    string RegistryHive,
    string SubKeyPath,
    string ExecutableName,
    string HijackType,
    string ValueName,
    string ValueData);

internal sealed record WmiSubscriptionEntry(
    string ClassName,
    string Name,
    string RelativePath,
    string Detail,
    bool IsSuspicious,
    string Reason);

internal sealed record WinlogonHijackEntry(
    string ValueName,
    string CurrentValue,
    string ExpectedDefault,
    string Reason,
    string Hive = "HKLM");

internal sealed record AppInitDllEntry(
    string SubKeyPath,
    string DllList,
    int? LoadAppInitDlls,
    string Reason);

internal sealed record BrowserShortcutHijackEntry(
    string ShortcutPath,
    string BrowserName,
    string TargetPath,
    string Arguments,
    IReadOnlyList<string> DetectedFlags);

internal sealed record BrowserPolicyHijackEntry(
    string Hive,
    string BrowserName,
    string SubKeyPath,
    string ValueName,
    string ValueData,
    string Reason);

internal sealed record PersistenceAuditReport(
    IReadOnlyList<IfeoHijackEntry> IfeoHijacks,
    IReadOnlyList<WmiSubscriptionEntry> WmiSubscriptions,
    IReadOnlyList<WinlogonHijackEntry> WinlogonHijacks,
    IReadOnlyList<AppInitDllEntry> AppInitDlls,
    IReadOnlyList<BrowserShortcutHijackEntry> BrowserShortcutHijacks,
    IReadOnlyList<BrowserPolicyHijackEntry> BrowserPolicyHijacks,
    IReadOnlyList<string>? Unchecked = null)
{
    internal int TotalFindings =>
        IfeoHijacks.Count +
        WmiSubscriptions.Count(static w => w.IsSuspicious) +
        WinlogonHijacks.Count +
        AppInitDlls.Count +
        BrowserShortcutHijacks.Count +
        BrowserPolicyHijacks.Count;
}

internal sealed record PersistenceRestoreResult(
    bool Success,
    int RestoredCount,
    string Message,
    string? BackupPath);

internal interface IPersistenceRegistryStore
{
    IReadOnlyList<string> GetSubKeyNames(bool localMachine, string subKeyPath);
    IReadOnlyList<string> GetValueNames(bool localMachine, string subKeyPath);
    string? ReadString(bool localMachine, string subKeyPath, string valueName);
    int? ReadDword(bool localMachine, string subKeyPath, string valueName);
    bool TrySetString(bool localMachine, string subKeyPath, string valueName, string value, out string? error);
    bool TrySetDword(bool localMachine, string subKeyPath, string valueName, int value, out string? error);
    bool TryDeleteValue(bool localMachine, string subKeyPath, string valueName, out string? error);
    string Kind(bool localMachine, string subKeyPath, string valueName) => nameof(RegistryValueKind.String);

    /// <summary>Keys that exist but could not be read since the last call.</summary>
    IReadOnlyList<string> TakeUnreadable() => [];
}

internal sealed class WindowsPersistenceRegistryStore : IPersistenceRegistryStore
{
    internal static readonly WindowsPersistenceRegistryStore Instance = new();

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _unreadable = new();

    private void Failed(bool localMachine, string subKeyPath) =>
        _unreadable.Enqueue($@"{(localMachine ? "HKLM" : "HKCU")}\{subKeyPath}");

    public IReadOnlyList<string> TakeUnreadable()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (_unreadable.TryDequeue(out var key)) keys.Add(key);
        return [.. keys];
    }

    public string Kind(bool localMachine, string subKeyPath, string valueName)
    {
        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKeyPath);
            return key?.GetValueKind(valueName).ToString() ?? nameof(RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return nameof(RegistryValueKind.String);
        }
    }

    public IReadOnlyList<string> GetSubKeyNames(bool localMachine, string subKeyPath)
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKeyPath);
            return key?.GetSubKeyNames() ?? [];
        }
        catch
        {
            Failed(localMachine, subKeyPath);
            return [];
        }
    }

    public IReadOnlyList<string> GetValueNames(bool localMachine, string subKeyPath)
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKeyPath);
            return key?.GetValueNames() ?? [];
        }
        catch
        {
            Failed(localMachine, subKeyPath);
            return [];
        }
    }

    public string? ReadString(bool localMachine, string subKeyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKeyPath);
            return key?.GetValue(valueName) switch
            {
                string[] lines => string.Join('\n', lines),
                var value => value?.ToString()
            };
        }
        catch
        {
            Failed(localMachine, subKeyPath);
            return null;
        }
    }

    public int? ReadDword(bool localMachine, string subKeyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKeyPath);
            var raw = key?.GetValue(valueName);
            return raw is null ? null : Convert.ToInt32(raw);
        }
        catch
        {
            Failed(localMachine, subKeyPath);
            return null;
        }
    }

    public bool TrySetString(bool localMachine, string subKeyPath, string valueName, string value, out string? error)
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
            using var key = root.OpenSubKey(subKeyPath, writable: true) ?? root.CreateSubKey(subKeyPath, writable: true);
            key.SetValue(valueName, value, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool TrySetDword(bool localMachine, string subKeyPath, string valueName, int value, out string? error)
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
            using var key = root.OpenSubKey(subKeyPath, writable: true) ?? root.CreateSubKey(subKeyPath, writable: true);
            key.SetValue(valueName, value, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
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
            if (key is null) return true;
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

internal sealed class PersistenceAndHijackCleaner
{
    internal const string IfeoSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    internal const string IfeoWow64SubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    internal const string SilentProcessExitSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SilentProcessExit";
    internal const string WinlogonSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    internal const string AppInitSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows";
    internal const string AppInitWow64SubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Windows";

    internal const string DefaultWinlogonShell = "explorer.exe";
    // Windows is not always on C:.
    private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 0 } folder ? folder : @"C:\Windows";
    internal static readonly string DefaultWinlogonUserinit = $@"{WindowsFolder}\system32\userinit.exe,";

    private static readonly (string BrowserName, string PolicySubKey)[] BrowserPolicyTargets =
    [
        ("Chrome", @"SOFTWARE\Policies\Google\Chrome"),
        ("Edge", @"SOFTWARE\Policies\Microsoft\Edge"),
        ("Brave", @"SOFTWARE\Policies\BraveSoftware\Brave"),
        ("Firefox", @"SOFTWARE\Policies\Mozilla\Firefox\Homepage"),
        ("Firefox", @"SOFTWARE\Policies\Mozilla\Firefox\Proxy")
    ];

    private static readonly string[] SuspiciousPolicyValues =
    [
        "ExtensionInstallForcelist",
        "ProxyMode",
        "ProxyServer",
        "ProxyPacUrl",
        "HomepageLocation",
        "RestoreOnStartupURLs",
        "NewTabPageLocation",
        "DefaultSearchProviderSearchURL",
        "ExtensionSettings",
        "URL",
        "HTTPProxy"
    ];

    private static readonly string[] SuspiciousBrowserFlags =
    [
        "--load-extension",
        "--proxy-server",
        "--proxy-pac-url",
        "--disable-web-security",
        "--ignore-certificate-errors",
        "--remote-debugging-port"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly IPersistenceRegistryStore _registry;
    private readonly string _backupDir;
    private readonly IRemovedItemStore? _removed;
    private readonly Func<string, string, (bool Ok, string Error)> _setShortcutArguments;

    internal PersistenceAndHijackCleaner(
        IPersistenceRegistryStore? registryStore = null,
        string? backupDir = null,
        IRemovedItemStore? removedItems = null,
        Func<string, string, (bool Ok, string Error)>? setShortcutArguments = null)
    {
        // With a substitute registry nothing is noted in the real one.
        _removed = removedItems ?? (registryStore is null ? RegistryRemovedItemStore.Instance : null);
        _setShortcutArguments = setShortcutArguments ?? ShellShortcut.SetArguments;
        _registry = registryStore ?? WindowsPersistenceRegistryStore.Instance;
        _backupDir = string.IsNullOrWhiteSpace(backupDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Fosheptic",
                "Backups")
            : Path.GetFullPath(backupDir);
    }

    internal PersistenceAuditReport ScanAll(IEnumerable<string>? shortcutDirectoriesOverride = null)
    {
        _registry.TakeUnreadable();
        _wmiError = null;
        var report = new PersistenceAuditReport(
            IfeoHijacks: DetectIfeoHijacks(),
            WmiSubscriptions: DetectWmiSubscriptions(),
            WinlogonHijacks: DetectWinlogonHijacks(),
            AppInitDlls: DetectAppInitDlls(),
            BrowserShortcutHijacks: DetectBrowserShortcutHijacks(shortcutDirectoriesOverride),
            BrowserPolicyHijacks: DetectBrowserPolicyHijacks());
        var missed = _registry.TakeUnreadable().ToList();
        if (_wmiError is not null) missed.Add($"WMI root\\subscription: {_wmiError}");
        return report with { Unchecked = missed };
    }

    private string? _wmiError;

    internal IReadOnlyList<IfeoHijackEntry> DetectIfeoHijacks()
    {
        var findings = new List<IfeoHijackEntry>();

        foreach (var baseSubKey in new[] { IfeoSubKey, IfeoWow64SubKey })
        {
            foreach (var exeName in _registry.GetSubKeyNames(true, baseSubKey))
            {
                var fullSubKey = $@"{baseSubKey}\{exeName}";
                var debugger = _registry.ReadString(true, fullSubKey, "Debugger");
                if (!string.IsNullOrWhiteSpace(debugger))
                {
                    findings.Add(new IfeoHijackEntry(
                        "HKLM",
                        fullSubKey,
                        exeName,
                        "IFEO Debugger",
                        "Debugger",
                        debugger.Trim()));
                }
            }
        }

        foreach (var exeName in _registry.GetSubKeyNames(true, SilentProcessExitSubKey))
        {
            var fullSubKey = $@"{SilentProcessExitSubKey}\{exeName}";
            var monitor = _registry.ReadString(true, fullSubKey, "MonitorProcess");
            if (!string.IsNullOrWhiteSpace(monitor))
            {
                findings.Add(new IfeoHijackEntry(
                    "HKLM",
                    fullSubKey,
                    exeName,
                    "SilentProcessExit",
                    "MonitorProcess",
                    monitor.Trim()));
            }
        }

        return findings;
    }

    internal PersistenceRestoreResult CleanIfeoHijacks(IReadOnlyList<IfeoHijackEntry> entries)
    {
        if (entries.Count == 0)
            return new PersistenceRestoreResult(true, 0, UiText.Pick("Temizlenecek IFEO ya da SilentProcessExit kaydı yok.", "No IFEO or SilentProcessExit hijacks to clean."), null);

        var backupPath = WriteBackup("ifeo-backup", entries);
        var cleaned = 0;
        var errors = new List<string>();

        foreach (var entry in entries)
        {
            var names = entry.HijackType == "SilentProcessExit" ? new[] { entry.ValueName, "ReportingMode" } : [entry.ValueName];
            var record = Record($"{entry.HijackType}: {entry.ExecutableName}", entry.ValueData,
                names.Select(n => Capture(true, entry.SubKeyPath, n)).Where(v => v.Existed || v.Name == entry.ValueName).ToList());
            if (record is null)
            {
                errors.Add($"{entry.ExecutableName}: {NoUndoRecord}");
                continue;
            }

            if (_registry.TryDeleteValue(true, entry.SubKeyPath, entry.ValueName, out var err) &&
                _registry.ReadString(true, entry.SubKeyPath, entry.ValueName) is null)
            {
                cleaned++;
                if (entry.HijackType == "SilentProcessExit")
                {
                    _registry.TryDeleteValue(true, entry.SubKeyPath, "ReportingMode", out _);
                }
            }
            else
            {
                _removed?.Remove(record);
                errors.Add($"{entry.ExecutableName}: {err ?? StillThere}");
            }
        }

        return errors.Count == 0
            ? new PersistenceRestoreResult(true, cleaned, UiText.Pick($"{cleaned} IFEO/SilentProcessExit kaydı temizlendi.", $"Cleaned {cleaned} IFEO/SilentProcessExit hijack(s)."), backupPath)
            : new PersistenceRestoreResult(cleaned > 0, cleaned, UiText.Pick(
                $"{entries.Count} kayıttan {cleaned} tanesi temizlendi. Hatalar: {string.Join("; ", errors)}",
                $"Cleaned {cleaned}/{entries.Count}. Errors: {string.Join("; ", errors)}"), backupPath);
    }

    private static string NoUndoRecord => UiText.Pick(
        "geri alma kaydı yazılamadığı için dokunulmadı.", "left alone, because the undo record could not be written.");

    private static string StillThere => UiText.Pick("kayıt hâlâ yerinde.", "the entry is still there.");

    private RegistryValueBackup Capture(bool localMachine, string subKey, string name)
    {
        var data = _registry.ReadString(localMachine, subKey, name);
        return new(localMachine, subKey, name, data is not null, data is null ? null : _registry.Kind(localMachine, subKey, name), data);
    }

    /// <summary>The record's id; an empty one where nothing keeps records; null when it could not be written.</summary>
    private string? Record(string title, string detail, IReadOnlyList<RegistryValueBackup> values, RemovedKind kind = RemovedKind.Registry, string? path = null, string? data = null)
    {
        if (_removed is null) return string.Empty;
        var item = new RemovedItem(RemovedItem.NewId(), kind, title, detail, DateTimeOffset.UtcNow, Values: values, Path: path, Data: data);
        return _removed.Add(item) ? item.Id : null;
    }

    internal IReadOnlyList<WmiSubscriptionEntry> DetectWmiSubscriptions()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var results = new List<WmiSubscriptionEntry>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\subscription");
            scope.Connect();

            CollectWmiClass(scope, "__EventFilter", "Query", results);
            CollectWmiClass(scope, "CommandLineEventConsumer", "CommandLineTemplate", results);
            CollectWmiClass(scope, "ActiveScriptEventConsumer", "ScriptText", results);
            CollectWmiClass(scope, "__FilterToConsumerBinding", "Consumer", results);
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            _wmiError = ex.Message;
        }

        return results;
    }

    private void CollectWmiClass(
        ManagementScope scope,
        string className,
        string detailProperty,
        List<WmiSubscriptionEntry> results)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {className}"));
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    // A binding has no name, and asking for a property that is not there ends the whole list.
                    var hasName = obj.Properties.Cast<PropertyData>().Any(p => p.Name.Equals("Name", StringComparison.OrdinalIgnoreCase));
                    var name = (hasName ? obj["Name"]?.ToString() : null) ?? obj["__RELPATH"]?.ToString() ?? className;
                    var relPath = obj["__RELPATH"]?.ToString() ?? string.Empty;
                    var detail = obj[detailProperty]?.ToString() ?? string.Empty;
                    results.Add(ClassifyWmiSubscription(className, name, relPath, detail));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            _wmiError = ex.Message;
        }
    }

    /// <summary>
    /// Every Windows comes with one subscription that writes service errors to the event log. All of it has to match, so
    /// that nothing else can hide behind the well-known name.
    /// </summary>
    private static bool IsBuiltInScmSubscription(string className, string name, string detail)
    {
        const string consumer = "NTEventLogEventConsumer.Name=\"SCM Event Log Consumer\"", filter = "__EventFilter.Name=\\\"SCM Event Log Filter\\\"";
        return className switch
        {
            "__EventFilter" => name.Equals("SCM Event Log Filter", StringComparison.OrdinalIgnoreCase) &&
                               detail.Trim().Equals("select * from MSFT_SCMEventLogEvent", StringComparison.OrdinalIgnoreCase),
            "__FilterToConsumerBinding" => detail.EndsWith(consumer, StringComparison.OrdinalIgnoreCase) &&
                                           name.Contains(filter, StringComparison.OrdinalIgnoreCase),
            "CommandLineEventConsumer" or "ActiveScriptEventConsumer" => false,
            _ => name.Equals("SCM Event Log Consumer", StringComparison.OrdinalIgnoreCase)
        };
    }

    internal static WmiSubscriptionEntry ClassifyWmiSubscription(
        string className,
        string name,
        string relativePath,
        string detail)
    {
        if (IsBuiltInScmSubscription(className, name, detail) ||
            name.Equals("BVTFilter", StringComparison.OrdinalIgnoreCase) && detail.Length == 0)
        {
            return new WmiSubscriptionEntry(className, name, relativePath, detail, false, "Built-in Windows WMI subscription.");
        }

        var lower = detail.ToLowerInvariant();
        if (className is "CommandLineEventConsumer" or "ActiveScriptEventConsumer" ||
            lower.Contains("powershell", StringComparison.Ordinal) ||
            lower.Contains("cmd.exe", StringComparison.Ordinal) ||
            lower.Contains("wscript", StringComparison.Ordinal) ||
            lower.Contains("mshta", StringComparison.Ordinal) ||
            lower.Contains("rundll32", StringComparison.Ordinal) ||
            lower.Contains("-enc", StringComparison.Ordinal) ||
            lower.Contains("frombase64string", StringComparison.Ordinal))
        {
            return new WmiSubscriptionEntry(
                className,
                name,
                relativePath,
                detail,
                true,
                UiText.Pick($"Kalıcı WMI kaydı ({className}) komut ya da betik çalıştırıyor.", $"Persistent WMI {className} executes commands or scripts."));
        }

        return new WmiSubscriptionEntry(
            className,
            name,
            relativePath,
            detail,
            true,
            UiText.Pick("Windows ile gelmeyen kalıcı WMI kaydı.", "A permanent WMI entry that does not come with Windows."));
    }

    internal PersistenceRestoreResult CleanWmiSubscriptions(IReadOnlyList<WmiSubscriptionEntry> entries)
    {
        // Classified again here, so that a part of Windows is never deleted, whoever asks.
        entries = entries.Where(e => ClassifyWmiSubscription(e.ClassName, e.Name, e.RelativePath, e.Detail).IsSuspicious).ToList();
        if (entries.Count > 0)
            entries = WithBindings(entries, DetectWmiSubscriptions());
        if (entries.Count == 0)
            return new PersistenceRestoreResult(true, 0, UiText.Pick("Temizlenecek WMI kaydı yok.", "No WMI subscriptions to clean."), null);

        var backupPath = WriteBackup("wmi-subscription-backup", entries);
        if (!OperatingSystem.IsWindows())
            return new PersistenceRestoreResult(false, 0, "WMI cleanup is supported on Windows only.", backupPath);

        var cleaned = 0;
        var errors = new List<string>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\subscription");
            scope.Connect();

            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.RelativePath))
                    continue;

                try
                {
                    using var obj = new ManagementObject(scope, new ManagementPath(entry.RelativePath), new ObjectGetOptions());
                    obj.Get();
                    var record = Record($"WMI {entry.ClassName}: {entry.Name}", entry.Detail, [], RemovedKind.Wmi, data: obj.GetText(TextFormat.Mof));
                    if (record is null)
                    {
                        errors.Add($"{entry.Name}: {NoUndoRecord}");
                        continue;
                    }
                    try
                    {
                        obj.Delete();
                        cleaned++;
                    }
                    catch
                    {
                        _removed?.Remove(record);
                        throw;
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{entry.Name}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            return new PersistenceRestoreResult(false, cleaned, UiText.Pick($"WMI kayıtlarına ulaşılamadı: {ex.Message}", $"Failed to connect to root\\subscription: {ex.Message}"), backupPath);
        }

        return errors.Count == 0
            ? new PersistenceRestoreResult(true, cleaned, UiText.Pick($"{cleaned} WMI kaydı silindi.", $"Removed {cleaned} WMI subscription object(s)."), backupPath)
            : new PersistenceRestoreResult(cleaned > 0, cleaned, UiText.Pick($"{entries.Count} kayıttan {cleaned} tanesi silindi. Hatalar: {string.Join("; ", errors)}", $"Removed {cleaned}/{entries.Count}. Errors: {string.Join("; ", errors)}"), backupPath);
    }

    /// <summary>A binding to a filter or consumer that goes away is dead weight, so it goes with it.</summary>
    internal static IReadOnlyList<WmiSubscriptionEntry> WithBindings(
        IReadOnlyList<WmiSubscriptionEntry> chosen, IReadOnlyList<WmiSubscriptionEntry> all)
    {
        var bindings = all.Where(b => b.ClassName == "__FilterToConsumerBinding" && b.IsSuspicious &&
            chosen.Any(c => c.ClassName != "__FilterToConsumerBinding" &&
                            (b.Name + " " + b.Detail).Replace("\\", string.Empty).Contains($"{c.ClassName}.Name=\"{c.Name}\"", StringComparison.OrdinalIgnoreCase)));
        return bindings.Concat(chosen).DistinctBy(e => e.RelativePath).ToList();
    }

    internal IReadOnlyList<WinlogonHijackEntry> DetectWinlogonHijacks()
    {
        var findings = new List<WinlogonHijackEntry>();

        var shell = _registry.ReadString(true, WinlogonSubKey, "Shell");
        if (!string.IsNullOrWhiteSpace(shell) && !IsDefaultWinlogonShell(shell))
        {
            findings.Add(new WinlogonHijackEntry(
                "Shell",
                shell.Trim(),
                DefaultWinlogonShell,
                UiText.Pick("Windows kabuğu (Shell) explorer.exe yerine başka bir değere ayarlı.", "Winlogon Shell was modified from explorer.exe.")));
        }

        var userinit = _registry.ReadString(true, WinlogonSubKey, "Userinit");
        if (!string.IsNullOrWhiteSpace(userinit) && !IsDefaultWinlogonUserinit(userinit))
        {
            findings.Add(new WinlogonHijackEntry(
                "Userinit",
                userinit.Trim(),
                DefaultWinlogonUserinit,
                UiText.Pick("Oturum açılışında (Userinit) fazladan program çalışıyor.", "Winlogon Userinit contains extra or non-standard executables.")));
        }

        // A user's own Shell value is not there on a normal PC and wins over the system's.
        var userShell = _registry.ReadString(false, WinlogonSubKey, "Shell");
        if (!string.IsNullOrWhiteSpace(userShell) && !IsDefaultWinlogonShell(userShell))
        {
            findings.Add(new WinlogonHijackEntry(
                "Shell",
                userShell.Trim(),
                string.Empty,
                UiText.Pick("Bu kullanıcı için Windows kabuğu (Shell) başka bir programa ayarlı.", "The Windows shell is set to another program for this user."),
                "HKCU"));
        }

        return findings;
    }

    internal static bool IsDefaultWinlogonShell(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var norm = value.Trim().Trim('"');
        return norm.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ||
               norm.Equals($@"{WindowsFolder}\explorer.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsDefaultWinlogonUserinit(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 1) return false;
        var p = parts[0].Trim().Trim('"');
        return p.Equals($@"{WindowsFolder}\system32\userinit.exe", StringComparison.OrdinalIgnoreCase) ||
               p.Equals("userinit.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal IReadOnlyList<AppInitDllEntry> DetectAppInitDlls()
    {
        var findings = new List<AppInitDllEntry>();

        foreach (var subKey in new[] { AppInitSubKey, AppInitWow64SubKey })
        {
            var dlls = _registry.ReadString(true, subKey, "AppInit_DLLs");
            var loadFlag = _registry.ReadDword(true, subKey, "LoadAppInit_DLLs");
            if (!string.IsNullOrWhiteSpace(dlls) || loadFlag == 1)
            {
                findings.Add(new AppInitDllEntry(
                    subKey,
                    dlls?.Trim() ?? string.Empty,
                    loadFlag,
                    UiText.Pick("AppInit_DLLs ayarı, her programa bir DLL yüklüyor.", "AppInit_DLLs injection vector is configured.")));
            }
        }

        return findings;
    }

    internal IReadOnlyList<BrowserPolicyHijackEntry> DetectBrowserPolicyHijacks()
    {
        var findings = new List<BrowserPolicyHijackEntry>();

        foreach (var isLocalMachine in new[] { true, false })
        {
            var hive = isLocalMachine ? "HKLM" : "HKCU";
            foreach (var (browser, baseSubKey) in BrowserPolicyTargets)
            {
                foreach (var valueName in SuspiciousPolicyValues)
                {
                    var val = _registry.ReadString(isLocalMachine, baseSubKey, valueName);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        findings.Add(new BrowserPolicyHijackEntry(
                            hive,
                            browser,
                            baseSubKey,
                            valueName,
                            val.Trim(),
                            UiText.Pick($"{browser} için '{valueName}' ilkesi ayarlı; istenmeyen bir uzantıyı, vekil sunucuyu ya da açılış sayfasını dayatıyor olabilir.", $"{browser} policy '{valueName}' is set and may enforce unwanted extensions, proxy, or startup URL.")));
                    }
                }

                // Also check list subkeys like ExtensionInstallForcelist\1 or RestoreOnStartupURLs\1
                foreach (var listKeyName in new[] { "ExtensionInstallForcelist", "RestoreOnStartupURLs" })
                {
                    var listSubKey = $@"{baseSubKey}\{listKeyName}";
                    foreach (var valName in _registry.GetValueNames(isLocalMachine, listSubKey))
                    {
                        var val = _registry.ReadString(isLocalMachine, listSubKey, valName);
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            findings.Add(new BrowserPolicyHijackEntry(
                                hive,
                                browser,
                                listSubKey,
                                valName,
                                val.Trim(),
                                $"{browser} policy list '{listKeyName}' contains forced entry '{valName}'."));
                        }
                    }
                }
            }
        }

        return findings;
    }

    internal IReadOnlyList<BrowserShortcutHijackEntry> DetectBrowserShortcutHijacks(
        IEnumerable<string>? directoriesOverride = null)
    {
        var dirs = directoriesOverride?.ToList() ?? GetDefaultShortcutDirectories();
        var findings = new List<BrowserShortcutHijackEntry>();

        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                continue;

            var enumOptions = new System.IO.EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
            };

            try
            {
                foreach (var lnkPath in Directory.EnumerateFiles(dir, "*.lnk", enumOptions))
                {
                    try
                    {
                        var bytes = File.ReadAllBytes(lnkPath);
                        var (targetPath, _) = LnkTargetParser.Parse(bytes);
                        var args = ExtractLnkArguments(bytes);
                        var finding = InspectBrowserShortcutArguments(targetPath, args, lnkPath);
                        if (finding is not null)
                            findings.Add(finding);
                    }
                    catch
                    {
                        // Skip unreadable .lnk files
                    }
                }
            }
            catch
            {
                // Skip inaccessible directories or localized junctions (e.g. Start Menu\Programlar)
            }
        }

        return findings;
    }

    internal static BrowserShortcutHijackEntry? InspectBrowserShortcutArguments(
        string? targetPath,
        string? arguments,
        string? shortcutPath = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || string.IsNullOrWhiteSpace(arguments))
            return null;

        var exeName = Path.GetFileName(targetPath.Trim().Trim('"'));
        var browserName = exeName.ToLowerInvariant() switch
        {
            "chrome.exe" => "Chrome",
            "msedge.exe" => "Edge",
            "brave.exe" => "Brave",
            _ => null
        };

        if (browserName is null)
            return null;

        var detected = new List<string>();
        var lowerArgs = arguments.ToLowerInvariant();
        foreach (var flag in SuspiciousBrowserFlags)
        {
            if (lowerArgs.Contains(flag, StringComparison.Ordinal))
                detected.Add(flag);
        }

        if (ArgumentTokens(lowerArgs).Any(t => IsStartAddress(t.Replace("\"", string.Empty, StringComparison.Ordinal))))
        {
            // Only flag external URLs when not a standard --app= or when combined with hijack flags
            if (detected.Count > 0 || !lowerArgs.Contains("--profile-directory=", StringComparison.Ordinal))
                detected.Add("hijacked-startup-url");
        }

        if (detected.Count == 0)
            return null;

        return new BrowserShortcutHijackEntry(
            shortcutPath ?? string.Empty,
            browserName,
            targetPath,
            arguments.Trim(),
            detected);
    }

    /// <summary>Restores Winlogon and AppInit values only. Browser policies have their own method and question.</summary>
    internal PersistenceRestoreResult RestoreWinlogonAndAppInitDefaults(
        IReadOnlyList<WinlogonHijackEntry>? winlogonEntries = null,
        IReadOnlyList<AppInitDllEntry>? appInitEntries = null)
    {
        var winlogon = winlogonEntries ?? DetectWinlogonHijacks();
        var appInit = appInitEntries ?? DetectAppInitDlls();

        var backupPayload = new
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Winlogon = winlogon,
            AppInit = appInit
        };

        var backupPath = WriteBackup("winlogon-appinit-backup", backupPayload);
        var restored = 0;
        var errors = new List<string>();

        foreach (var w in winlogon)
        {
            var machine = w.Hive != "HKCU";
            var record = Record($"Winlogon {w.ValueName} ({w.Hive})", w.CurrentValue, [Capture(machine, WinlogonSubKey, w.ValueName)]);
            if (record is null)
            {
                errors.Add($"Winlogon.{w.ValueName}: {NoUndoRecord}");
                continue;
            }

            string? err;
            var ok = machine
                ? _registry.TrySetString(true, WinlogonSubKey, w.ValueName, w.ExpectedDefault, out err)
                : _registry.TryDeleteValue(false, WinlogonSubKey, w.ValueName, out err);
            if (ok)
            {
                restored++;
            }
            else
            {
                _removed?.Remove(record);
                errors.Add($"Winlogon.{w.ValueName}: {err}");
            }
        }

        foreach (var a in appInit)
        {
            var record = Record("AppInit_DLLs", a.DllList,
                [Capture(true, a.SubKeyPath, "AppInit_DLLs"), Capture(true, a.SubKeyPath, "LoadAppInit_DLLs")]);
            if (record is null)
            {
                errors.Add($"{a.SubKeyPath}: {NoUndoRecord}");
                continue;
            }

            var ok1 = _registry.TrySetString(true, a.SubKeyPath, "AppInit_DLLs", string.Empty, out var err1);
            var ok2 = _registry.TrySetDword(true, a.SubKeyPath, "LoadAppInit_DLLs", 0, out var err2);
            if (ok1 && ok2)
                restored++;
            else
                errors.Add($"{a.SubKeyPath}: {err1 ?? err2}");
        }

        return errors.Count == 0
            ? new PersistenceRestoreResult(true, restored, UiText.Pick(
                $"{restored} Winlogon/AppInit ayarı varsayılana döndürüldü. Yedek: {backupPath}",
                $"Restored {restored} default Winlogon/AppInit setting(s). Backup: {backupPath}"), backupPath)
            : new PersistenceRestoreResult(restored > 0, restored, UiText.Pick(
                $"{restored} öğe geri yüklendi. Hatalar: {string.Join("; ", errors)} Yedek: {backupPath}",
                $"Restored {restored} item(s). Errors: {string.Join("; ", errors)} Backup: {backupPath}"), backupPath);
    }

    internal PersistenceRestoreResult RemoveBrowserPolicies(IReadOnlyList<BrowserPolicyHijackEntry> policies)
    {
        ArgumentNullException.ThrowIfNull(policies);
        if (policies.Count == 0)
            return new PersistenceRestoreResult(true, 0, UiText.Pick("Kaldırılacak tarayıcı ilkesi yok.", "No browser policies to remove."), null);

        var backupPath = WriteBackup("browser-policy-backup", new
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            BrowserPolicies = policies
        });
        var removed = 0;
        var errors = new List<string>();

        foreach (var p in policies)
        {
            var isHklm = p.Hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase);
            var record = Record($"{p.BrowserName}: {p.ValueName}", p.ValueData, [Capture(isHklm, p.SubKeyPath, p.ValueName)]);
            if (record is null)
            {
                errors.Add($"{p.Hive}\\{p.SubKeyPath}\\{p.ValueName}: {NoUndoRecord}");
                continue;
            }

            if (_registry.TryDeleteValue(isHklm, p.SubKeyPath, p.ValueName, out var err) &&
                _registry.ReadString(isHklm, p.SubKeyPath, p.ValueName) is null)
            {
                removed++;
            }
            else
            {
                _removed?.Remove(record);
                errors.Add($"{p.Hive}\\{p.SubKeyPath}\\{p.ValueName}: {err ?? StillThere}");
            }
        }

        return errors.Count == 0
            ? new PersistenceRestoreResult(true, removed, UiText.Pick(
                $"{removed} tarayıcı ilkesi kaldırıldı. Yedek: {backupPath}",
                $"Removed {removed} browser policy value(s). Backup: {backupPath}"), backupPath)
            : new PersistenceRestoreResult(removed > 0, removed, UiText.Pick(
                $"{removed} ilke kaldırıldı. Hatalar: {string.Join("; ", errors)} Yedek: {backupPath}",
                $"Removed {removed} policy value(s). Errors: {string.Join("; ", errors)} Backup: {backupPath}"), backupPath);
    }

    /// <summary>Takes the hijacking switches and addresses out of the chosen browser shortcuts; the rest stays.</summary>
    internal PersistenceRestoreResult RepairShortcuts(IReadOnlyList<BrowserShortcutHijackEntry> shortcuts)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        if (shortcuts.Count == 0)
            return new PersistenceRestoreResult(true, 0, UiText.Pick("Onarılacak kısayol yok.", "No shortcuts to repair."), null);

        var backupPath = WriteBackup("shortcut-backup", shortcuts);
        var repaired = 0;
        var errors = new List<string>();

        foreach (var s in shortcuts)
        {
            var name = Path.GetFileName(s.ShortcutPath);
            var record = Record($"{s.BrowserName}: {name}", s.Arguments, [], RemovedKind.Shortcut, s.ShortcutPath, s.Arguments);
            if (record is null)
            {
                errors.Add($"{name}: {NoUndoRecord}");
                continue;
            }

            var (ok, error) = _setShortcutArguments(s.ShortcutPath, CleanShortcutArguments(s.Arguments));
            if (ok)
            {
                repaired++;
            }
            else
            {
                _removed?.Remove(record);
                errors.Add($"{name}: {error}");
            }
        }

        return errors.Count == 0
            ? new PersistenceRestoreResult(true, repaired, UiText.Pick($"{repaired} kısayol onarıldı.", $"Repaired {repaired} shortcut(s)."), backupPath)
            : new PersistenceRestoreResult(repaired > 0, repaired, UiText.Pick(
                $"{shortcuts.Count} kısayoldan {repaired} tanesi onarıldı. Hatalar: {string.Join("; ", errors)}",
                $"Repaired {repaired}/{shortcuts.Count} shortcut(s). Errors: {string.Join("; ", errors)}"), backupPath);
    }

    internal static string CleanShortcutArguments(string arguments)
    {
        var kept = ArgumentTokens(arguments).Where(token =>
        {
            var bare = token.Replace("\"", string.Empty, StringComparison.Ordinal);
            return !SuspiciousBrowserFlags.Any(f => bare.StartsWith(f, StringComparison.OrdinalIgnoreCase)) && !IsStartAddress(bare);
        });
        return string.Join(' ', kept);
    }

    // An address on its own opens at every start; "--app=" and other switches carry theirs on purpose.
    private static bool IsStartAddress(string token) =>
        !token.StartsWith('-') &&
        (token.Contains("http://", StringComparison.OrdinalIgnoreCase) || token.Contains("https://", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> ArgumentTokens(string arguments)
    {
        var token = new StringBuilder();
        var quoted = false;
        foreach (var c in arguments.TrimEnd('\0'))
        {
            if (c == '"') quoted = !quoted;
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (token.Length > 0) yield return token.ToString();
                token.Clear();
            }
            else
            {
                token.Append(c);
            }
        }
        if (token.Length > 0) yield return token.ToString();
    }

    internal static string BuildRestoreConfirmation(
        IReadOnlyList<WinlogonHijackEntry> winlogon,
        IReadOnlyList<AppInitDllEntry> appInit)
    {
        var lines = winlogon
            .Select(w => $"{w.Hive}\\{WinlogonSubKey}\\{w.ValueName}: \"{w.CurrentValue}\" -> \"{w.ExpectedDefault}\"")
            .Concat(appInit.SelectMany(a => new[]
            {
                $"HKLM\\{a.SubKeyPath}\\AppInit_DLLs: \"{a.DllList}\" -> \"\"",
                $"HKLM\\{a.SubKeyPath}\\LoadAppInit_DLLs: {a.LoadAppInitDlls?.ToString() ?? "-"} -> 0"
            }));
        var list = string.Join(Environment.NewLine, lines);
        return UiText.Pick(
            $"Şu kayıt defteri değerleri değiştirilecek:\n\n{list}\n\nÖnce yedek alınır. Devam edilsin mi?",
            $"The following registry values will be changed:\n\n{list}\n\nA backup is written first. Continue?");
    }

    internal static string BuildBrowserPolicyConfirmation(IReadOnlyList<BrowserPolicyHijackEntry> policies)
    {
        var list = string.Join(Environment.NewLine, policies.Select(p => $"{p.Hive}\\{p.SubKeyPath}\\{p.ValueName} = {p.ValueData}"));
        return UiText.Pick(
            $"Şu tarayıcı ilkeleri SİLİNECEK:\n\n{list}\n\nBunları işyeriniz, okulunuz veya kendiniz ayarlamış olabilirsiniz. Silinsin mi?",
            $"The following browser policies will be DELETED:\n\n{list}\n\nYour employer, school or you may have set these on purpose. Delete them?");
    }

    private string WriteBackup(string prefix, object payload)
    {
        Directory.CreateDirectory(_backupDir);
        var path = Path.Combine(_backupDir, $"{prefix}-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions));
        return path;
    }

    private static List<string> GetDefaultShortcutDirectories()
    {
        var dirs = new List<string>();
        void AddIfSet(Environment.SpecialFolder folder)
        {
            var p = Environment.GetFolderPath(folder);
            if (!string.IsNullOrWhiteSpace(p)) dirs.Add(p);
        }

        AddIfSet(Environment.SpecialFolder.DesktopDirectory);
        AddIfSet(Environment.SpecialFolder.CommonDesktopDirectory);
        AddIfSet(Environment.SpecialFolder.StartMenu);
        AddIfSet(Environment.SpecialFolder.CommonStartMenu);

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
            dirs.Add(Path.Combine(appData, "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar"));

        return dirs;
    }

    /// <summary>
    /// Extracts the COMMAND_LINE_ARGUMENTS StringData field from a Shell Link (.lnk) binary if present.
    /// </summary>
    internal static string? ExtractLnkArguments(ReadOnlySpan<byte> data)
    {
        if (data.Length < 76 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x4C)
            return null;

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0x14, 4));
        const uint HasLinkTargetIdList = 0x01;
        const uint HasLinkInfo = 0x02;
        const uint HasName = 0x04;
        const uint HasRelativePath = 0x08;
        const uint HasWorkingDir = 0x10;
        const uint HasArguments = 0x20;
        const uint IsUnicode = 0x80;

        if ((flags & HasArguments) == 0)
            return null;

        var pos = 76;
        if ((flags & HasLinkTargetIdList) != 0)
        {
            if (pos + 2 > data.Length) return null;
            var idListSize = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos, 2));
            pos += 2 + idListSize;
        }

        if ((flags & HasLinkInfo) != 0)
        {
            if (pos + 4 > data.Length) return null;
            var infoSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
            if (infoSize < 4 || pos + infoSize > data.Length) return null;
            pos += infoSize;
        }

        var unicode = (flags & IsUnicode) != 0;
        static bool SkipStringData(ReadOnlySpan<byte> buf, ref int offset, bool isUnicode)
        {
            if (offset + 2 > buf.Length) return false;
            var charCount = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(offset, 2));
            offset += 2;
            var byteCount = isUnicode ? charCount * 2 : charCount;
            if (offset + byteCount > buf.Length) return false;
            offset += byteCount;
            return true;
        }

        if ((flags & HasName) != 0 && !SkipStringData(data, ref pos, unicode)) return null;
        if ((flags & HasRelativePath) != 0 && !SkipStringData(data, ref pos, unicode)) return null;
        if ((flags & HasWorkingDir) != 0 && !SkipStringData(data, ref pos, unicode)) return null;

        if (pos + 2 > data.Length) return null;
        var argChars = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos, 2));
        pos += 2;
        var argBytes = unicode ? argChars * 2 : argChars;
        if (argBytes <= 0 || pos + argBytes > data.Length) return null;

        var slice = data.Slice(pos, argBytes);
        return unicode
            ? Encoding.Unicode.GetString(slice)
            : Encoding.Latin1.GetString(slice);
    }
}
