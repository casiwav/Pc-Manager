using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class GridTextTests
{
    [Fact]
    public void Long_table_text_is_trimmed_and_only_then_offers_the_full_text()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var paths = ((DataGrid)window.FindName("EvidenceGrid")!).Columns.OfType<DataGridTextColumn>().ToList();
            Assert.NotEmpty(paths);
            var style = paths.Select(c => c.ElementStyle).First(s => s.Setters.OfType<Setter>().Any(x => x.Property == TextBlock.TextTrimmingProperty));
            window.Close();

            Assert.True(GridText.IsCutOff(Arranged(60)));
            Assert.False(GridText.IsCutOff(Arranged(900)));

            TextBlock Arranged(double width)
            {
                var text = new TextBlock { Text = @"C:\Program Files\Google\Chrome\Application\chrome.exe", Style = style };
                text.Measure(new Size(width, 30));
                text.Arrange(new Rect(0, 0, width, 30));
                Assert.Equal(text.Text, text.ToolTip);
                return text;
            }
        });
    }
}
