using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Fosheptic.Scanner.UI;
using Microsoft.Win32;

namespace Fosheptic.Scanner.SystemTools;

internal enum RemovedKind { Registry, Wmi, DefenderExclusion, Shortcut, ServiceKey }

/// <summary>One registry value as it was. Data is text for every kind; binary is Base64.</summary>
internal sealed record RegistryValueBackup(bool LocalMachine, string SubKey, string Name, bool Existed, string? Kind, string? Data);

/// <summary>Something the app removed or rewrote, with all it needs to put it back.</summary>
internal sealed record RemovedItem(
    string Id,
    RemovedKind Kind,
    string Title,
    string Detail,
    DateTimeOffset RemovedAt,
    bool RestartNeeded = false,
    IReadOnlyList<RegistryValueBackup>? Values = null,
    string? Path = null,
    string? Data = null)
{
    internal static string NewId() => Guid.NewGuid().ToString("N");
}

internal interface IRemovedItemStore
{
    IReadOnlyList<RemovedItem> List();
    bool Add(RemovedItem item);
    void Remove(string id);
}

/// <summary>
/// Kept in HKLM, which only an administrator can write. A record that any program of the user could edit would
/// let it have this app, which runs as administrator, write its own startup entry on "undo".
/// </summary>
internal sealed class RegistryRemovedItemStore : IRemovedItemStore
{
    internal static readonly RegistryRemovedItemStore Instance = new();
    private const string Root = @"SOFTWARE\Fosheptic\Removed";

    public IReadOnlyList<RemovedItem> List()
    {
        var items = new List<RemovedItem>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(Root);
            if (key is null) return items;
            foreach (var name in key.GetValueNames())
            {
                try
                {
                    if (key.GetValue(name) is string json && JsonSerializer.Deserialize<RemovedItem>(json) is { } item)
                        items.Add(item);
                }
                catch (JsonException)
                {
                    // One damaged record does not hide the others.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Not readable: nothing to offer.
        }
        return items;
    }

    public bool Add(RemovedItem item)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(Root);
            key.SetValue(item.Id, JsonSerializer.Serialize(item), RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public void Remove(string id)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(Root, writable: true);
            key?.DeleteValue(id, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Already put back; a record that stays only offers the same undo again.
        }
    }
}

/// <summary>Puts a removed item back and forgets the record only when that worked.</summary>
internal sealed class RemovedItemRestorer(
    IRemovedItemStore store,
    Func<RegistryValueBackup, (bool Ok, string Error)>? writeRegistry = null,
    Func<RemovedItem, (bool Ok, string Error)>? restoreWmi = null,
    Func<string, string, (bool Ok, string Error)>? addExclusion = null,
    Func<string, string, (bool Ok, string Error)>? setShortcutArguments = null,
    Func<RemovedItem, (bool Ok, string Error)>? importServiceKey = null)
{
    internal UndoOutcome Restore(RemovedItem item)
    {
        var (ok, error) = item.Kind switch
        {
            RemovedKind.Registry => RestoreValues(item.Values ?? []),
            RemovedKind.Wmi => (restoreWmi ?? RunMofComp)(item),
            RemovedKind.DefenderExclusion => (addExclusion ?? DefenderAndQuarantineService.AddExclusion)(item.Path ?? string.Empty, item.Data ?? string.Empty),
            RemovedKind.Shortcut => (setShortcutArguments ?? ShellShortcut.SetArguments)(item.Path ?? string.Empty, item.Data ?? string.Empty),
            RemovedKind.ServiceKey => (importServiceKey ?? ImportRegistryFile)(item),
            _ => (false, UiText.Pick("Bu kayıt tanınmıyor.", "This record is not recognised."))
        };
        if (!ok)
            return new(false, error);

        store.Remove(item.Id);
        return new(true, item.RestartNeeded
            ? UiText.Pick($"{item.Title} geri getirildi. Bilgisayarı yeniden başlatınca etkili olur.", $"{item.Title} was put back. It takes effect after a restart.")
            : UiText.Pick($"{item.Title} geri getirildi.", $"{item.Title} was put back."));
    }

    private (bool Ok, string Error) RestoreValues(IReadOnlyList<RegistryValueBackup> values)
    {
        var errors = new List<string>();
        foreach (var value in values)
        {
            var (ok, error) = (writeRegistry ?? WriteValue)(value);
            if (!ok) errors.Add($"{value.SubKey}\\{value.Name}: {error}");
        }
        return (errors.Count == 0, string.Join("; ", errors));
    }

    private static (bool Ok, string Error) WriteValue(RegistryValueBackup value)
    {
        try
        {
            var root = value.LocalMachine ? Registry.LocalMachine : Registry.CurrentUser;
            if (!value.Existed)
            {
                using var existing = root.OpenSubKey(value.SubKey, writable: true);
                existing?.DeleteValue(value.Name, throwOnMissingValue: false);
                return (true, string.Empty);
            }

            var kind = Enum.TryParse<RegistryValueKind>(value.Kind, out var parsed) ? parsed : RegistryValueKind.String;
            var data = value.Data ?? string.Empty;
            object raw = kind switch
            {
                RegistryValueKind.DWord => int.Parse(data, System.Globalization.CultureInfo.InvariantCulture),
                RegistryValueKind.QWord => long.Parse(data, System.Globalization.CultureInfo.InvariantCulture),
                RegistryValueKind.MultiString => data.Split('\n'),
                RegistryValueKind.Binary or RegistryValueKind.None => Convert.FromBase64String(data),
                _ => data
            };
            using var key = root.CreateSubKey(value.SubKey, writable: true);
            key.SetValue(value.Name, raw, kind);
            return (true, string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or FormatException or OverflowException or ArgumentException)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>A value as the Windows registry holds it now, without expanding %variables%.</summary>
    internal static RegistryValueBackup Describe(bool localMachine, string subKey, string name, object raw, RegistryValueKind kind) =>
        new(localMachine, subKey, name, true, kind.ToString(), raw switch
        {
            byte[] bytes => Convert.ToBase64String(bytes),
            string[] lines => string.Join('\n', lines),
            _ => Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture)
        });

    private static (bool Ok, string Error) RunMofComp(RemovedItem item) => RunOnTempFile(
        ".mof", "#pragma namespace(\"\\\\\\\\.\\\\root\\\\subscription\")\r\n" + item.Data,
        System.IO.Path.Combine(Environment.SystemDirectory, "wbem", "mofcomp.exe"));

    private static (bool Ok, string Error) ImportRegistryFile(RemovedItem item) => RunOnTempFile(
        ".reg", item.Data ?? string.Empty, System.IO.Path.Combine(Environment.SystemDirectory, "reg.exe"), "import");

    private static (bool Ok, string Error) RunOnTempFile(string extension, string content, string tool, params string[] arguments)
    {
        // In the Windows temp folder a file this administrator process made cannot be changed by others.
        var file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", $"fosheptic-{Guid.NewGuid():N}{extension}");
        try
        {
            File.WriteAllText(file, content, System.Text.Encoding.Unicode);
            var psi = new ProcessStartInfo(tool)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                StandardErrorEncoding = ToolOutput.Oem
            };
            foreach (var argument in arguments) psi.ArgumentList.Add(argument);
            psi.ArgumentList.Add(file);
            using var process = Process.Start(psi);
            if (process is null) return (false, tool);
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) return (false, UiText.Pick("Windows zamanında yanıt vermedi.", "Windows did not answer in time."));
            return process.ExitCode == 0 ? (true, string.Empty) : (false, $"{System.IO.Path.GetFileName(tool)} {process.ExitCode}: {error.GetAwaiter().GetResult().Trim()}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return (false, ex.Message);
        }
        finally
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
