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

    internal static string Pick(string tr, string en) => IsEn ? en : tr;

    private static readonly System.Globalization.NumberFormatInfo EnglishCounts =
        new() { NumberGroupSeparator = ",", NumberDecimalSeparator = "." };
    private static readonly System.Globalization.NumberFormatInfo TurkishCounts =
        new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    /// <summary>Separators of the app's language, whatever language Windows uses.</summary>
    internal static System.Globalization.NumberFormatInfo Numbers => IsEn ? EnglishCounts : TurkishCounts;

    /// <summary>A whole number grouped the way the app's language writes it, whatever language Windows uses.</summary>
    internal static string Count(long value) => value.ToString("N0", Numbers);
}
