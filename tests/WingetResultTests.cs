using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class WingetResultTests
{
    private const string Table = "Name  Id       Version Available Source\n---------------------------------------\nVLC   Vlc.Vlc  3.0     3.1       winget\n";

    [Theory]
    [InlineData(0, "", true)]
    [InlineData(unchecked((int)0x8A150014), "No installed package found", true)]
    [InlineData(unchecked((int)0x8A150107), "", false)]
    [InlineData(-1, "", false)]
    public void An_empty_list_is_only_good_news_when_winget_says_so(int code, string output, bool fine)
    {
        var result = FileUnlockerAndWingetService.ReadCheck(code, output, string.Empty);
        Assert.Empty(result.Apps);
        Assert.Equal(fine, result.Problem is null);
    }

    [Fact]
    public void A_table_counts_even_with_an_error_code()
    {
        var result = FileUnlockerAndWingetService.ReadCheck(-1, Table, string.Empty);
        Assert.Equal("Vlc.Vlc", Assert.Single(result.Apps).Id);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void Failures_are_explained()
    {
        var language = UiText.Lang;
        try
        {
            UiText.Lang = "tr";
            Assert.Contains("kapatıp", FileUnlockerAndWingetService.ExplainFailure(unchecked((int)0x8A150101), "x", ""), StringComparison.Ordinal);
            Assert.Equal("Son satır.", FileUnlockerAndWingetService.ExplainFailure(7, "██████ 100%\r\nİlk satır\r\nSon satır.\r\n  -\r\n", ""));
            Assert.Contains("7", FileUnlockerAndWingetService.ExplainFailure(7, "", ""), StringComparison.Ordinal);
        }
        finally
        {
            UiText.Lang = language;
        }
    }

    [Fact]
    public void The_whole_id_must_match_unless_winget_cut_it()
    {
        Assert.Contains("--exact", FileUnlockerAndWingetService.UpgradeArguments("Git.Git"));
        var cut = FileUnlockerAndWingetService.UpgradeArguments("Microsoft.VCRedist.2015+.x…");
        Assert.DoesNotContain("--exact", cut);
        Assert.Contains("Microsoft.VCRedist.2015+.x", cut);
    }
}
