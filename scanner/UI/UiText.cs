using System.Runtime.CompilerServices;

namespace Fosheptic.Scanner.UI;

internal static class UiText
{
    internal static string Lang { get; set; } = "en";

    internal static bool IsEn => string.Equals(Lang, "en", StringComparison.OrdinalIgnoreCase);

    internal static bool IsTurkish
    {
        get => !IsEn;
        set => Lang = value ? "tr" : "en";
    }

    private sealed record Pair(string Tr, string En);

    // Both are keyed by the string object itself, not by its letters: a folder that happens to be called "Other" is
    // never taken for the word this app wrote. Entries go away with their strings.
    // .NET keeps one object per literal, so "Unsigned" on the page and "Unsigned" as a stored state would be the same
    // object. What is handed out is therefore a copy of its own, made once per literal.
    private static readonly ConditionalWeakTable<string, Pair> Copies = [];
    private static readonly ConditionalWeakTable<string, Pair> Written = [];

    internal static string Pick(string tr, string en)
    {
        var asked = IsEn ? en : tr;
        if (asked.Length == 0 || tr == en) return asked;
        if (!Copies.TryGetValue(asked, out var pair) || pair.Tr != tr || pair.En != en)
        {
            pair = new Pair(new string(tr.AsSpan()), new string(en.AsSpan()));
            Copies.AddOrUpdate(asked, pair);
        }
        return Show(pair);
    }

    private static string Show(Pair pair)
    {
        var shown = IsEn ? pair.En : pair.Tr;
        if (shown.Length > 0) Written.TryAdd(shown, pair);
        return shown;
    }

    /// <summary>A text this app wrote earlier, in the language that is set now. Anything else comes back unchanged.</summary>
    internal static string Again(string text) =>
        Written.TryGetValue(text, out var pair) ? Show(pair) : text;

    /// <summary>
    /// A sentence put together from parts that came from <see cref="Pick"/>. Both languages are put together, so the
    /// result can follow the language button like any other text.
    /// </summary>
    internal static string Write(FormattableString text)
    {
        string In(bool turkish) => string.Format(
            turkish ? TurkishCounts : EnglishCounts, text.Format, text.GetArguments().Select(a => a is string s ? Side(s, turkish) : a).ToArray());
        return Pick(In(true), In(false));
    }

    internal static string Join(string separator, IEnumerable<string> parts)
    {
        var all = parts.ToList();
        return Pick(string.Join(separator, all.Select(p => Side(p, true))), string.Join(separator, all.Select(p => Side(p, false))));
    }

    private static string Side(string text, bool turkish) =>
        !Written.TryGetValue(text, out var pair) ? text : turkish ? pair.Tr : pair.En;

    private static readonly System.Globalization.NumberFormatInfo EnglishCounts =
        new() { NumberGroupSeparator = ",", NumberDecimalSeparator = "." };
    private static readonly System.Globalization.NumberFormatInfo TurkishCounts =
        new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    /// <summary>Separators of the app's language, whatever language Windows uses.</summary>
    internal static System.Globalization.NumberFormatInfo Numbers => IsEn ? EnglishCounts : TurkishCounts;

    /// <summary>A whole number grouped the way the app's language writes it, whatever language Windows uses.</summary>
    internal static string Count(long value) => value.ToString("N0", Numbers);
}
