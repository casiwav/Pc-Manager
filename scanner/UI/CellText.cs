using System.Globalization;
using System.Windows.Data;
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
        _ => value
    };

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
