namespace Fosheptic.Scanner.UI;

/// <summary>Turns the text of a release page into what the update window shows: one language, no markup.</summary>
internal static class ReleaseNotes
{
    internal static string ForReader(string? page, bool turkish)
    {
        if (string.IsNullOrWhiteSpace(page)) return string.Empty;
        var lines = page.ReplaceLineEndings("\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim() == (turkish ? "### Türkçe" : "### English"));

        // Pages up to 1.2.0 have no list of changes in this form; they are shown as they are.
        if (start < 0) return page;

        var notes = lines.Skip(start + 1)
            .TakeWhile(l => !l.StartsWith('#') && !l.StartsWith('<') && !l.StartsWith('[') && l.Trim() != "---")
            .Select(l => (l.StartsWith("- ", StringComparison.Ordinal) ? "• " + l[2..] : l).Replace("**", "").Replace("`", ""));
        return string.Join(Environment.NewLine, notes).Trim();
    }
}
