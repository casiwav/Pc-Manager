using System.IO;
using System.Text.Json;

namespace Fosheptic.Scanner.SystemTools;

internal sealed record RemovedProgram(InstalledProgramEntry Program, DateTimeOffset RemovedAtUtc);

/// <summary>
/// Remembers the programs that were installed the last time the list was read. One that is gone now was removed, here
/// or in Windows Settings, and its leftovers can still be found after a restart.
/// </summary>
internal sealed class RemovedProgramStore(string? path = null, Func<DateTimeOffset>? clock = null)
{
    private const int MaxRemoved = 100;
    private static readonly TimeSpan Kept = TimeSpan.FromDays(365);

    private sealed record Data(List<InstalledProgramEntry> Known, List<RemovedProgram> Removed);

    private static readonly object Gate = new();

    private readonly string _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "removed-programs.json");

    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    internal IReadOnlyList<RemovedProgram> Removed()
    {
        lock (Gate) return Load().Removed;
    }

    /// <summary>Call with every fresh list of installed programs. Returns the removed ones, newest first.</summary>
    internal IReadOnlyList<RemovedProgram> Update(IReadOnlyList<InstalledProgramEntry> installed)
    {
        lock (Gate)
        {
            var data = Load();
            // An empty list means the registry could not be read, not that everything was removed.
            if (installed.Count == 0) return data.Removed;

            var removed = data.Removed
                .Concat(data.Known.Select(p => new RemovedProgram(p, Now)))
                .Where(r => Now - r.RemovedAtUtc <= Kept && !installed.Any(p => SameProgram(p, r.Program)))
                .GroupBy(r => AppUninstallerAndLeftoverService.StripVersionSuffix(r.Program.DisplayName), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(r => r.RemovedAtUtc)
                .Take(MaxRemoved)
                .ToList();

            Save(new Data([.. installed], removed));
            return removed;
        }
    }

    internal static bool SameProgram(InstalledProgramEntry a, InstalledProgramEntry b) =>
        AppUninstallerAndLeftoverService.StripVersionSuffix(a.DisplayName)
            .Equals(AppUninstallerAndLeftoverService.StripVersionSuffix(b.DisplayName), StringComparison.OrdinalIgnoreCase) ||
        (a.InstallLocation.Length > 0 && a.InstallLocation.TrimEnd('\\').Equals(b.InstallLocation.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    private Data Load()
    {
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<Data>(File.ReadAllText(_path)) is { Known: not null, Removed: not null } data)
                return data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged file only loses the memory of removed programs.
        }
        return new Data([], []);
    }

    private void Save(Data data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(data));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The list on screen is still right; only the memory for next time is missing.
        }
    }
}
