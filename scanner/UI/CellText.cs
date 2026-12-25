using System.Globalization;
using System.Windows.Data;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

/// <summary>Words for values that a table or list would otherwise show as "True", "Paths" or "HighPerformance".</summary>
public sealed class CellText : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        true => UiText.Pick("Evet", "Yes"),
        false => UiText.Pick("Hayır", "No"),
        "Paths" => UiText.Pick("Klasör ya da dosya", "Folder or file"),
        "Extensions" => UiText.Pick("Dosya uzantısı", "File extension"),
        "Processes" => UiText.Pick("Program", "Program"),
        "IpAddresses" => UiText.Pick("IP adresi", "IP address"),
        IocSeverity.Medium => UiText.Pick("Orta", "Medium"),
        IocSeverity.High => UiText.Pick("Yüksek", "High"),
        IocSeverity.Critical => UiText.Pick("Kritik", "Critical"),
        RemnantRemovalMode.Quarantine => UiText.Pick("Karantina", "Quarantine"),
        RemnantRemovalMode.RecycleBin => UiText.Pick("Geri Dönüşüm Kutusu", "Recycle Bin"),
        AllowlistRuleKind.Sha256 => UiText.Pick("Dosya", "File"),
        AllowlistRuleKind.Signer => UiText.Pick("Yayıncı", "Publisher"),
        AllowlistRuleKind.PathPrefix => UiText.Pick("Klasör", "Folder"),
        _ => value
    };

    internal static string Of(Enum value) => new CellText().Convert(value, typeof(string), null, CultureInfo.CurrentCulture)?.ToString() ?? string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

internal sealed record PowerPlanChoice(PowerPlanPreset Plan)
{
    internal static PowerPlanChoice[] All => [.. Enum.GetValues<PowerPlanPreset>().Select(p => new PowerPlanChoice(p))];

    public override string ToString() => Plan switch
    {
        PowerPlanPreset.Balanced => UiText.Pick("Dengeli", "Balanced"),
        PowerPlanPreset.HighPerformance => UiText.Pick("Yüksek performans", "High performance"),
        _ => UiText.Pick("Nihai performans", "Ultimate performance")
    };
}

internal sealed record FileKindChoice(LargeFileCategory Kind)
{
    internal static FileKindChoice[] All => [.. Enum.GetValues<LargeFileCategory>().Select(k => new FileKindChoice(k))];

    public override string ToString() => Kind == LargeFileCategory.All ? UiText.Pick("Bütün dosyalar", "All files") : ShellHelpers.LocalizeFileCategory(Kind);
}
