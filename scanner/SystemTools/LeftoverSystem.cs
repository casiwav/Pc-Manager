using System.Diagnostics;
using System.IO;
using System.Xml.Linq;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal enum LeftoverKind
{
    Folder,
    Shortcut,
    RegistryKey,
    RunValue,
    Task,
    Service,
    FirewallRule
}

/// <summary>A name in Windows and the command or program path it points at.</summary>
internal sealed record SystemReference(string Name, string Command);

/// <summary>A value of a Run or RunOnce key.</summary>
internal sealed record RunValueReference(string Key, string Name, string Command);

/// <summary>What a removed program can leave behind outside its folders.</summary>
internal interface ILeftoverSystem
{
    /// <summary>Names of the keys under "HKCU\…" or "HKLM\…".</summary>
    IReadOnlyList<string> KeyNames(string key);

    IReadOnlyList<RunValueReference> RunValues();
    IReadOnlyList<SystemReference> Tasks();
    IReadOnlyList<SystemReference> Services();
    IReadOnlyList<SystemReference> FirewallRules();

    /// <summary>Saves a copy first, removes the item and checks that it is gone. Null when it is, otherwise why not.</summary>
    string? Remove(LeftoverItemEntry item, string backupFolder);
}

internal sealed class NoLeftoverSystem : ILeftoverSystem
{
    public IReadOnlyList<string> KeyNames(string key) => [];
    public IReadOnlyList<RunValueReference> RunValues() => [];
    public IReadOnlyList<SystemReference> Tasks() => [];
    public IReadOnlyList<SystemReference> Services() => [];
    public IReadOnlyList<SystemReference> FirewallRules() => [];
    public string? Remove(LeftoverItemEntry item, string backupFolder) => UiText.Pick("Bu öğe burada kaldırılamaz.", "This item cannot be removed here.");
}

internal sealed class WindowsLeftoverSystem : ILeftoverSystem
{
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    private const string FirewallKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    private static readonly string[] RunKeys =
    [
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce"
    ];

    private static string TasksRoot => Path.Combine(Environment.SystemDirectory, "Tasks");

    public IReadOnlyList<string> KeyNames(string key) => Read(key, k => k.GetSubKeyNames()) ?? [];

    public IReadOnlyList<RunValueReference> RunValues() =>
        RunKeys.SelectMany(path => Read(path, k => k.GetValueNames()
            .Select(n => new RunValueReference(path, n, k.GetValue(n)?.ToString() ?? string.Empty))
            .ToArray()) ?? []).ToList();

    public IReadOnlyList<SystemReference> Tasks()
    {
        var list = new List<SystemReference>();
        if (!Directory.Exists(TasksRoot)) return list;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var path in Directory.EnumerateFiles(TasksRoot, "*", options))
        {
            var name = "\\" + Path.GetRelativePath(TasksRoot, path);
            if (name.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var root = XDocument.Load(path).Root;
                if (root is null) continue;
                var command = root.Element(root.Name.Namespace + "Actions")?.Element(root.Name.Namespace + "Exec")
                    ?.Element(root.Name.Namespace + "Command")?.Value;
                if (command is not null) list.Add(new SystemReference(name, command));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Xml.XmlException) { }
        }
        return list;
    }

    public IReadOnlyList<SystemReference> Services() =>
        KeyNames(@"HKLM\" + ServicesKey)
            .Select(n => new SystemReference(n, Read($@"HKLM\{ServicesKey}\{n}", k => k.GetValue("ImagePath")?.ToString()) ?? string.Empty))
            .Where(s => s.Command.Length > 0)
            .ToList();

    /// <summary>Rules whose name is a resource reference cannot be named to netsh, so they are not listed.</summary>
    public IReadOnlyList<SystemReference> FirewallRules() =>
        Read(@"HKLM\" + FirewallKey, k => k.GetValueNames()
            .Select(id => ParseFirewallRule(k.GetValue(id)?.ToString()))
            .OfType<SystemReference>()
            .Distinct()
            .ToArray()) ?? [];

    /// <summary>"v2.30|Action=Allow|App=C:\a.exe|Name=Rule|" → (Rule, C:\a.exe).</summary>
    internal static SystemReference? ParseFirewallRule(string? rule)
    {
        var fields = (rule ?? string.Empty).Split('|');
        var app = fields.FirstOrDefault(f => f.StartsWith("App=", StringComparison.OrdinalIgnoreCase))?[4..];
        var name = fields.FirstOrDefault(f => f.StartsWith("Name=", StringComparison.OrdinalIgnoreCase))?[5..];
        return string.IsNullOrWhiteSpace(app) || string.IsNullOrWhiteSpace(name) || name.StartsWith('@') ? null : new(name, app);
    }

    public string? Remove(LeftoverItemEntry item, string backupFolder)
    {
        try
        {
            Directory.CreateDirectory(backupFolder);
            var backup = Path.Combine(backupFolder, Guid.NewGuid().ToString("N")[..8] + "-" + SafeName(item.Name));
            return item.Kind switch
            {
                LeftoverKind.RegistryKey => RemoveKey(item.Path, backup),
                LeftoverKind.RunValue => RemoveValue(item.Path, item.Data, backup),
                LeftoverKind.Task => RemoveTask(item.Data, backup),
                LeftoverKind.Service => RemoveService(item.Data, backup),
                LeftoverKind.FirewallRule => RemoveFirewallRule(item, backup),
                _ => UiText.Pick("Bu öğe burada kaldırılamaz.", "This item cannot be removed here.")
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException)
        {
            return $"{item.Name}: {ex.Message}";
        }
    }

    private static string SafeName(string name)
    {
        var clean = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        return clean.Length > 60 ? clean[..60] : clean;
    }

    private static string? NoBackup(string name) => UiText.Pick(
        $"{name}: yedeği alınamadığı için silinmedi.", $"{name}: not removed because it could not be backed up.");

    private static string? StillThere(string name) => UiText.Pick($"{name}: Windows silmedi.", $"{name}: Windows did not remove it.");

    private static bool Export(string key, string file) =>
        Run("reg.exe", "export", key, file, "/y", "/reg:64") == 0 && File.Exists(file);

    private static (RegistryKey Hive, string Path) Split(string key)
    {
        var slash = key.IndexOf('\\');
        var hive = key[..slash].Equals("HKCU", StringComparison.OrdinalIgnoreCase) ? Registry.CurrentUser : Registry.LocalMachine;
        return (hive, key[(slash + 1)..]);
    }

    private static T? Read<T>(string key, Func<RegistryKey, T?> read)
    {
        try
        {
            var (hive, path) = Split(key);
            using var opened = hive.OpenSubKey(path);
            return opened is null ? default : read(opened);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return default;
        }
    }

    private static string? RemoveKey(string key, string backup)
    {
        if (!Export(key, backup + ".reg")) return NoBackup(key);
        var (hive, path) = Split(key);
        hive.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        return Read(key, _ => "there") is null ? null : StillThere(key);
    }

    private static string? RemoveValue(string key, string value, string backup)
    {
        if (!Export(key, backup + ".reg")) return NoBackup(value);
        var (hive, path) = Split(key);
        using var opened = hive.OpenSubKey(path, writable: true);
        opened?.DeleteValue(value, throwOnMissingValue: false);
        return opened?.GetValue(value) is null ? null : StillThere(value);
    }

    private static string? RemoveTask(string fullName, string backup)
    {
        var file = Path.Combine(TasksRoot, fullName.TrimStart('\\'));
        if (!File.Exists(file)) return null;
        File.Copy(file, backup + ".xml", overwrite: true);
        Run("schtasks.exe", "/Delete", "/TN", fullName, "/F");
        return File.Exists(file) ? StillThere(fullName) : null;
    }

    private static string? RemoveService(string name, string backup)
    {
        var key = $@"HKLM\{ServicesKey}\{name}";
        if (!Export(key, backup + ".reg")) return NoBackup(name);
        Run("sc.exe", "stop", name);
        Run("sc.exe", "delete", name);
        // A service that is still running is only marked and goes at the next restart.
        var marked = Read(key, k => k.GetValue("DeleteFlag") is int flag && flag == 1 ? "marked" : "there");
        return marked switch
        {
            null => null,
            "marked" => UiText.Pick($"{name}: bilgisayar yeniden başlayınca silinecek.", $"{name}: will be removed when the PC restarts."),
            _ => StillThere(name)
        };
    }

    private string? RemoveFirewallRule(LeftoverItemEntry item, string backup)
    {
        File.WriteAllText(backup + ".txt", $"{item.Data}{Environment.NewLine}{item.Target}{Environment.NewLine}");
        Run("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=" + item.Data, "program=" + item.Target);
        return FirewallRules().Contains(new SystemReference(item.Data, item.Target)) ? StillThere(item.Data) : null;
    }

    private static int Run(string tool, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool)) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi);
        return process is not null && process.WaitForExit(20000) ? process.ExitCode : -1;
    }
}
