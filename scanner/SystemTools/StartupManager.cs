using System.Diagnostics;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal enum StartupSourceKind
{
    UserRun,
    MachineRun,
    MachineRun32,
    UserFolder,
    CommonFolder,
    LogonTask,
    PackagedTask
}

internal sealed record StartupEntry(
    string Id,
    string Name,
    string Command,
    string ExecutablePath,
    string RegistryRoot,
    string RegistrySubKey,
    bool Enabled,
    string SignatureStatus,
    StartupSourceKind Source);

internal sealed record StartupTaskInfo(string FullName, string Command, string Arguments, bool Enabled);

/// <summary>Where startup entries are read from and switched on or off. Nothing here deletes anything.</summary>
internal interface IStartupSources
{
    IReadOnlyList<(string Name, string Command)> ReadRunValues(StartupSourceKind source);
    IReadOnlyList<(string Name, string Target)> ReadFolderItems(StartupSourceKind source);
    IReadOnlyList<StartupTaskInfo> ReadLogonTasks();
    byte[]? ReadApproved(StartupSourceKind source, string name);
    bool WriteApproved(StartupSourceKind source, string name, byte[] value);
    bool SetTaskEnabled(string fullName, bool enabled);

    /// <summary>Startup tasks of Store and MSIX apps; the key is "package family\task id".</summary>
    IReadOnlyList<(string Key, int State)> ReadPackagedTasks();
    bool WritePackagedTask(string key, int state);
}

internal static class StartupManager
{
    internal static IReadOnlyList<StartupEntry> ListEntries(IStartupSources? sources = null)
    {
        if (sources is null && !OperatingSystem.IsWindows()) return [];
        sources ??= new WindowsStartupSources();
        var list = new List<StartupEntry>();

        foreach (var source in new[] { StartupSourceKind.UserRun, StartupSourceKind.MachineRun, StartupSourceKind.MachineRun32 })
        {
            foreach (var (name, command) in sources.ReadRunValues(source))
            {
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(command)) continue;
                list.Add(Create(source, name, command, ExtractExecutablePath(command), WindowsStartupSources.RunSubKey(source),
                    ParseStartupApprovedEnabled(sources.ReadApproved(source, name))));
            }
        }

        foreach (var source in new[] { StartupSourceKind.UserFolder, StartupSourceKind.CommonFolder })
        {
            foreach (var (name, target) in sources.ReadFolderItems(source))
            {
                list.Add(Create(source, name, target, target, "Startup",
                    ParseStartupApprovedEnabled(sources.ReadApproved(source, name))));
            }
        }

        foreach (var task in sources.ReadLogonTasks())
        {
            var command = string.IsNullOrWhiteSpace(task.Arguments) ? task.Command : $"{task.Command} {task.Arguments}";
            var exe = Environment.ExpandEnvironmentVariables(task.Command).Trim('"', ' ');
            list.Add(Create(StartupSourceKind.LogonTask, task.FullName.TrimStart('\\'), command, exe, task.FullName, task.Enabled));
        }

        foreach (var (key, state) in sources.ReadPackagedTasks())
            list.Add(Create(StartupSourceKind.PackagedTask, PackagedName(key), key, string.Empty, key, IsPackagedTaskOn(state)));

        return list.OrderBy(e => e.Source).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static bool SetEnabled(StartupEntry entry, bool enabled, IStartupSources? sources = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Name)) return false;
        if (sources is null && !OperatingSystem.IsWindows()) return false;
        sources ??= new WindowsStartupSources();

        return entry.Source switch
        {
            StartupSourceKind.LogonTask => sources.SetTaskEnabled(entry.RegistrySubKey, enabled),
            StartupSourceKind.PackagedTask => sources.WritePackagedTask(entry.RegistrySubKey, enabled ? 2 : 1),
            _ => sources.WriteApproved(entry.Source, entry.Name, BuildStartupApprovedBytes(enabled))
        };
    }

    /// <summary>StartupTaskState: 0 disabled, 1 disabled by the user, 2 enabled, 3 and 4 set by policy (off, on).</summary>
    internal static bool IsPackagedTaskOn(int state) => state is 2 or 4;

    /// <summary>"Example_8wekyb3d8bbwe\ExampleStartup" → "Example (ExampleStartup)".</summary>
    internal static string PackagedName(string key)
    {
        var parts = key.Split('\\', 2);
        return $"{parts[0].Split('_')[0].Split('.')[^1]} ({parts[^1]})";
    }

    internal static bool ParseStartupApprovedEnabled(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return true;
        // Standard Windows StartupApproved flags: 0x02 / 0x06 = enabled, odd (0x03 / 0x05 / 0x01) = disabled.
        return (bytes[0] & 0x01) == 0;
    }

    internal static byte[] BuildStartupApprovedBytes(bool enabled)
    {
        var bytes = new byte[12];
        bytes[0] = enabled ? (byte)0x02 : (byte)0x03;
        return bytes;
    }

    internal static string ExtractExecutablePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return string.Empty;
        var expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        if (expanded.StartsWith('"'))
        {
            var end = expanded.IndexOf('"', 1);
            if (end > 1) return expanded[1..end].Trim();
        }
        var exeIdx = expanded.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
            return expanded[..(exeIdx + 4)].Trim('"', ' ');
        var space = expanded.IndexOf(' ');
        return (space > 0 ? expanded[..space] : expanded).Trim('"', ' ');
    }

    private static StartupEntry Create(
        StartupSourceKind source,
        string name,
        string command,
        string exe,
        string location,
        bool enabled)
    {
        var root = source switch
        {
            StartupSourceKind.MachineRun or StartupSourceKind.MachineRun32 or StartupSourceKind.CommonFolder => "HKLM",
            StartupSourceKind.LogonTask => "TASK",
            StartupSourceKind.PackagedTask => "APP",
            _ => "HKCU"
        };
        var signature = File.Exists(exe) ? FileTrust.Check(exe) : "unavailable";
        return new($"{source}:{name}", name, command, exe, root, location, enabled, signature, source);
    }
}

internal sealed class WindowsStartupSources(
    string? userStartupFolder = null,
    string? commonStartupFolder = null,
    string? tasksDirectory = null) : IStartupSources
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    internal static string RunSubKey(StartupSourceKind source) => source == StartupSourceKind.MachineRun32 ? Run32 : Run;

    /// <summary>The StartupApproved key Task Manager uses for this source.</summary>
    internal static string ApprovedSubKey(StartupSourceKind source) => source switch
    {
        StartupSourceKind.UserRun or StartupSourceKind.MachineRun => Approved + @"\Run",
        StartupSourceKind.MachineRun32 => Approved + @"\Run32",
        StartupSourceKind.UserFolder or StartupSourceKind.CommonFolder => Approved + @"\StartupFolder",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null)
    };

    private static RegistryKey Hive(StartupSourceKind source) =>
        source is StartupSourceKind.UserRun or StartupSourceKind.UserFolder ? Registry.CurrentUser : Registry.LocalMachine;

    public IReadOnlyList<(string Name, string Command)> ReadRunValues(StartupSourceKind source)
    {
        var list = new List<(string, string)>();
        try
        {
            using var key = Hive(source).OpenSubKey(RunSubKey(source));
            if (key is null) return list;
            foreach (var name in key.GetValueNames())
                list.Add((name, key.GetValue(name)?.ToString() ?? string.Empty));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        return list;
    }

    public IReadOnlyList<(string Name, string Target)> ReadFolderItems(StartupSourceKind source)
    {
        var folder = source == StartupSourceKind.UserFolder
            ? userStartupFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup)
            : commonStartupFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        var list = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return list;

        try
        {
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(path);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add((name, ResolveTarget(path)));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
        return list;
    }

    public IReadOnlyList<StartupTaskInfo> ReadLogonTasks()
    {
        var root = tasksDirectory ?? Path.Combine(Environment.SystemDirectory, "Tasks");
        var list = new List<StartupTaskInfo>();
        if (!Directory.Exists(root)) return list;

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var path in Directory.EnumerateFiles(root, "*", options))
        {
            var fullName = "\\" + Path.GetRelativePath(root, path);
            if (fullName.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (ParseLogonTask(fullName, XDocument.Load(path)) is { } task)
                    list.Add(task);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or XmlException) { }
        }
        return list;
    }

    /// <summary>Null unless the task definition has a logon trigger.</summary>
    internal static StartupTaskInfo? ParseLogonTask(string fullName, XDocument document)
    {
        var task = document.Root;
        if (task is null) return null;
        var ns = task.Name.Namespace;
        if (task.Element(ns + "Triggers")?.Element(ns + "LogonTrigger") is null) return null;

        var exec = task.Element(ns + "Actions")?.Element(ns + "Exec");
        var enabled = !string.Equals(
            task.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        return new StartupTaskInfo(
            fullName,
            exec?.Element(ns + "Command")?.Value.Trim() ?? "(COM)",
            exec?.Element(ns + "Arguments")?.Value.Trim() ?? string.Empty,
            enabled);
    }

    public byte[]? ReadApproved(StartupSourceKind source, string name)
    {
        try
        {
            using var key = Hive(source).OpenSubKey(ApprovedSubKey(source));
            return key?.GetValue(name) as byte[];
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public bool WriteApproved(StartupSourceKind source, string name, byte[] value)
    {
        try
        {
            using var key = Hive(source).CreateSubKey(ApprovedSubKey(source), writable: true);
            key.SetValue(name, value, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    public bool SetTaskEnabled(string fullName, bool enabled)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("/Change");
        info.ArgumentList.Add("/TN");
        info.ArgumentList.Add(fullName);
        info.ArgumentList.Add(enabled ? "/ENABLE" : "/DISABLE");

        try
        {
            using var process = Process.Start(info);
            return process is not null && process.WaitForExit(15000) && process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    private const string PackagedData = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    public IReadOnlyList<(string Key, int State)> ReadPackagedTasks()
    {
        var list = new List<(string, int)>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(PackagedData);
            foreach (var package in root?.GetSubKeyNames() ?? [])
            {
                using var packageKey = root!.OpenSubKey(package);
                foreach (var task in packageKey?.GetSubKeyNames() ?? [])
                {
                    using var key = packageKey!.OpenSubKey(task);
                    // Startup task keys carry both values; other subkeys of a package carry neither.
                    if (key?.GetValue("State") is int state && key.GetValue("UserEnabledStartupOnce") is not null)
                        list.Add(($@"{package}\{task}", state));
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        return list;
    }

    public bool WritePackagedTask(string key, int state)
    {
        try
        {
            using var task = Registry.CurrentUser.OpenSubKey($@"{PackagedData}\{key}", writable: true);
            // A policy decides states 3 and 4; writing over them would only look like it worked.
            if (task?.GetValue("State") is not int current || current is 3 or 4)
                return false;
            task.SetValue("State", state, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static string ResolveTarget(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        try
        {
            var target = LnkTargetParser.Parse(File.ReadAllBytes(path)).TargetPath;
            return string.IsNullOrWhiteSpace(target) ? path : target;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return path;
        }
    }
}
