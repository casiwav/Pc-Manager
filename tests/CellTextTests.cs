using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class CellTextTests
{
    [Theory]
    [InlineData("Windows 10 Pro", "26H2", 26300, 9807, "Windows 11 Pro 26H2 (26300.9807)")]
    [InlineData("Windows 10 Home", "22H2", 19045, 5000, "Windows 10 Home 22H2 (19045.5000)")]
    [InlineData("Windows Server 2025 Datacenter", "24H2", 26100, null, "Windows Server 2025 Datacenter 24H2 (26100)")]
    [InlineData(null, null, 26100, null, "Windows (26100)")]
    public void Windows_is_called_by_its_name(string? product, string? version, int build, int? revision, string expected) =>
        Assert.Equal(expected, SystemHealthMonitor.DescribeWindows(product, version, build, revision));

    [Fact]
    public void Tables_and_lists_show_words_instead_of_program_values()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            try
            {
                var text = new CellText();
                UiText.Lang = "tr";
                Assert.Equal("Evet", text.Convert(true, typeof(string), null, null!));
                Assert.Equal("Klasör ya da dosya", text.Convert("Paths", typeof(string), null, null!));
                Assert.Equal("Yüksek performans", new PowerPlanChoice(PowerPlanPreset.HighPerformance).ToString());
                UiText.Lang = "en";
                Assert.Equal("No", text.Convert(false, typeof(string), null, null!));
                Assert.All(PowerPlanChoice.All, c => Assert.DoesNotContain(c.Plan.ToString(), c.Plan == PowerPlanPreset.Balanced ? "" : c.ToString()));
            }
            finally { UiText.Lang = before; }
        });
    }

    [Fact]
    public void The_last_column_keeps_a_readable_width()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var grid = (DataGrid)window.FindName("LiveNetGrid")!;
            Assert.All(grid.Columns.Where(c => c.Width.IsStar), c => Assert.True(c.MinWidth >= 120));
            window.Close();
        });
    }
}
