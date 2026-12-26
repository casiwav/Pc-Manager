using System.Globalization;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class DisplayFormatTests
{
    [Fact]
    public void Counts_follow_the_app_language_not_the_windows_language()
    {
        var language = UiText.Lang;
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            UiText.Lang = "en";
            Assert.Equal("4,310", UiText.Count(4310));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            UiText.Lang = "tr";
            Assert.Equal("4.310", UiText.Count(4310));
        }
        finally
        {
            UiText.Lang = language;
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Drive_usage_is_coloured_only_when_the_drive_fills_up()
    {
        var calm = DiskHealthVm.UsedBrush(46).ToString(CultureInfo.InvariantCulture);
        Assert.Equal(calm, DiskHealthVm.UsedBrush(84.9).ToString(CultureInfo.InvariantCulture));
        Assert.NotEqual(calm, DiskHealthVm.UsedBrush(85).ToString(CultureInfo.InvariantCulture));
        Assert.NotEqual(
            DiskHealthVm.UsedBrush(85).ToString(CultureInfo.InvariantCulture),
            DiskHealthVm.UsedBrush(95).ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("tr", "46,2%")]
    [InlineData("en", "46.2%")]
    public void Drive_usage_bar_does_not_depend_on_how_the_number_is_written(string language, string text)
    {
        var before = UiText.Lang;
        try
        {
            UiText.Lang = language;
            var row = DiskHealthVm.From(new("C:\\", "", "NTFS", 953.2, 512.8, 46.2));
            Assert.Equal(text, row.UsedPercentText);
            Assert.Equal(46.2, row.UsedPercent);
        }
        finally
        {
            UiText.Lang = before;
        }
    }

    [Fact]
    public void Publisher_remarks_follow_the_app_language_and_names_stay()
    {
        var language = UiText.Lang;
        try
        {
            UiText.Lang = "tr";
            Assert.Equal("Doğrulanmamış yayıncı", ShellHelpers.DisplayPublisher("Unverified Publisher"));
            Assert.Equal("Valve Corp.", ShellHelpers.DisplayPublisher("Valve Corp."));
            Assert.Equal("—", ShellHelpers.DisplayPublisher(" "));
        }
        finally
        {
            UiText.Lang = language;
        }
    }
}
