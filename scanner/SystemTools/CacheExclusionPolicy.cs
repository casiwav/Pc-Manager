using System.IO;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>What the user told the cleaner to leave alone: program names or folders.</summary>
internal static class CacheExclusionPolicy
{
    internal static IReadOnlyList<string> NormalizeExclusions(IEnumerable<string>? entries)
    {
        if (entries is null)
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in entries)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var trimmed = raw.Trim();
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }
        return result;
    }

    internal static bool IsExcluded(
        string? id,
        string? label,
        string? path,
        IReadOnlyList<string>? excludedEntries)
    {
        if (excludedEntries is null || excludedEntries.Count == 0)
            return false;

        var normTargetPath = NormalizePathSafe(path);
        foreach (var entry in excludedEntries)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            var term = entry.Trim();
            if (!string.IsNullOrWhiteSpace(id) && id.Contains(term, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(label) && label.Contains(term, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(path) && path.Contains(term, StringComparison.OrdinalIgnoreCase))
                return true;

            var normEntryPath = NormalizePathSafe(term);
            if (!string.IsNullOrWhiteSpace(normTargetPath) &&
                !string.IsNullOrWhiteSpace(normEntryPath) &&
                (normTargetPath.Equals(normEntryPath, StringComparison.OrdinalIgnoreCase) ||
                 normTargetPath.StartsWith(normEntryPath + "\\", StringComparison.OrdinalIgnoreCase) ||
                 normEntryPath.StartsWith(normTargetPath + "\\", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool ShouldSkipPath(
        string? fullPath,
        IReadOnlyList<string>? excludedEntries)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return true;

        var norm = NormalizePathSafe(fullPath);
        if (excludedEntries is null || excludedEntries.Count == 0)
            return false;

        foreach (var entry in excludedEntries)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            var term = entry.Trim();
            if (norm.Contains(term, StringComparison.OrdinalIgnoreCase))
                return true;

            var normEntry = NormalizePathSafe(term);
            if (!string.IsNullOrWhiteSpace(normEntry) &&
                (norm.Equals(normEntry, StringComparison.OrdinalIgnoreCase) ||
                 norm.StartsWith(normEntry + "\\", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizePathSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var raw = path.Trim().Replace('/', '\\').TrimEnd('\\');
        if (raw.IndexOf('\\') < 0 && raw.IndexOf(':') < 0)
            return raw;

        try
        {
            return Path.GetFullPath(raw).Replace('/', '\\').TrimEnd('\\');
        }
        catch
        {
            return raw;
        }
    }
}
