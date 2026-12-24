using System.IO;
using System.Text.Json;

namespace Fosheptic.Scanner.Storage;

internal sealed record CleanHistoryEntry(DateTimeOffset When, long FreedBytes, int DeletedFiles);

/// <summary>Remembers the last cleans so Home can say when the PC was last cleaned and how much it gained.</summary>
internal sealed class CleanHistoryStore
{
    internal const int MaxEntries = 60;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;

    internal CleanHistoryStore(string? path = null) => _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "clean-history.json");

    /// <summary>Newest first. A missing or damaged file is an empty history.</summary>
    internal IReadOnlyList<CleanHistoryEntry> Load()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            return (JsonSerializer.Deserialize<List<CleanHistoryEntry>>(File.ReadAllText(_path), JsonOptions) ?? [])
                .OrderByDescending(e => e.When)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    internal void Add(CleanHistoryEntry entry)
    {
        var entries = Load().Prepend(entry).Take(MaxEntries).ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(entries, JsonOptions));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a convenience record: the clean itself has already succeeded.
        }
    }
}
