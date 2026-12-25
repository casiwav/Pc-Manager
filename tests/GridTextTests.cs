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

    [Fact]
    public void Result_tables_appear_with_their_first_row()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var results = (DataGrid)window.FindName("LockingProcessesGrid")!;
            Assert.Equal(Visibility.Collapsed, results.Visibility);
            results.ItemsSource = new[] { "row" };
            Assert.Equal(Visibility.Visible, results.Visibility);
            results.ItemsSource = null;
            Assert.Equal(Visibility.Collapsed, results.Visibility);

            // Tables that fill their page keep their place.
            Assert.Equal(Visibility.Visible, ((DataGrid)window.FindName("StartupGrid")!).Visibility);
            window.Close();
        });
    }

    [Fact]
    public void An_error_elsewhere_does_not_end_a_running_scan()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var running = typeof(ScanWindow).GetField("_running", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var retry = (Button)window.FindName("CompactRetryButton")!;
            retry.Visibility = Visibility.Collapsed;
            typeof(ScanWindow).GetField("_isStudioMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(window, false);

            running.SetValue(window, true);
            window.ReportFatalFailure("x");
            Assert.True((bool)running.GetValue(window)!);
            Assert.Equal(Visibility.Collapsed, retry.Visibility);

            running.SetValue(window, false);
            window.ReportFatalFailure("x");
            Assert.Equal(Visibility.Visible, retry.Visibility);
            window.Close();
        });
    }

    [Fact]
    public void Buttons_for_chosen_rows_appear_together_with_the_rows()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            foreach (var (name, table) in ListActions.TableOfButton)
            {
                var button = Assert.IsType<Button>(window.FindName(name));
                var grid = Assert.IsType<DataGrid>(window.FindName(table));
                grid.ItemsSource = null;
                Assert.True(button.Visibility == Visibility.Collapsed, name);
                grid.ItemsSource = new[] { new object() };
                Assert.True(button.Visibility == Visibility.Visible, name);
                grid.ItemsSource = null;
            }
            window.Close();
        });
    }
}
