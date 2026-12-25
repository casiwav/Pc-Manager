using System.ComponentModel;
using System.Globalization;
using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class GridSortTests
{
    private sealed record Row(string SizeText);

    [Theory]
    [InlineData("900.0 KB", "2.00 GB")]
    [InlineData("9,5 MB", "10,1 MB")]
    [InlineData("512 B", "1.0 KB")]
    [InlineData("9.8 ms", "112.4 ms")]
    [InlineData("900 ms", "1.2 s")]
    [InlineData("987", "1.234")]
    [InlineData("9", "10")]
    [InlineData("Bilinmiyor", "1.0 KB")]
    [InlineData("—", "Bilinmiyor")]
    [InlineData("En çok 90.0 MB", "1.10 GB")]
    [InlineData("1.9.2", "1.10.0")]
    [InlineData("Chrome", "steam")]
    [InlineData("BİLGİ", "DÜŞÜK")]
    [InlineData("ORTA", "KRİTİK")]
    [InlineData("LOW", "HIGH")]
    [InlineData("MEDIUM", "CRITICAL")]
    [InlineData("2025-12-31 09:00", "2026-01-01 08:00")]
    public void Cells_are_compared_by_their_meaning(string smaller, string larger)
    {
        Assert.True(GridSort.CompareValues(smaller, larger) < 0);
        Assert.True(GridSort.CompareValues(larger, smaller) > 0);
        Assert.Equal(0, GridSort.CompareValues(smaller, smaller));
    }

    [Fact]
    public void Badge_columns_sort_and_rows_are_read_as_their_cells()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            try
            {
                var grid = (DataGrid)window.FindName("ProcTreeGrid")!;
                Assert.All(grid.Columns, c => Assert.False(string.IsNullOrEmpty(c.SortMemberPath)));
                Assert.Equal("ClassificationLabel", grid.Columns[3].SortMemberPath);

                var row = ProcessTreeRowVm.Flatten(Scanner.Analysis.ProcessTreeAndLockAnalyzer.BuildTreeFromFlatList([(901, 1, "loose.exe", @"C:\Temp\loose.exe")]))[0];
                Assert.Equal($"loose.exe, 901, 1, {row.ClassificationLabel}, C:\\Temp\\loose.exe", GridSort.Describe(grid, row));

                var findings = (DataGrid)window.FindName("FindingsGrid")!;
                Assert.False(string.IsNullOrEmpty(findings.Columns[0].SortMemberPath));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Dates_written_the_Turkish_way_are_sorted_by_time()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            Assert.True(GridSort.CompareValues("31.01.2025 10:00", "2.12.2026 09:00") < 0);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Clicking_a_size_header_sorts_by_size_and_new_rows_keep_the_order()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var grid = (DataGrid)window.FindName("OrphanGrid")!;
            var size = grid.Columns.Single(c => c.SortMemberPath == "SizeText");
            grid.ItemsSource = new List<Row> { new("2.00 GB"), new("900.0 KB"), new("15.0 MB") };

            Click(grid, size);
            Assert.Equal(["900.0 KB", "15.0 MB", "2.00 GB"], Shown());
            Assert.Equal(ListSortDirection.Ascending, size.SortDirection);

            Click(grid, size);
            Assert.Equal(["2.00 GB", "15.0 MB", "900.0 KB"], Shown());

            grid.ItemsSource = new List<Row> { new("5.0 KB"), new("1.00 GB") };
            Assert.Equal(["1.00 GB", "5.0 KB"], Shown());
            Assert.Equal(ListSortDirection.Descending, size.SortDirection);
            grid.ItemsSource = null;
            window.Close();

            string[] Shown() => [.. grid.Items.Cast<Row>().Select(r => r.SizeText)];
        });
    }

    /// <summary>What a click on the header does inside the table.</summary>
    private static void Click(DataGrid grid, DataGridColumn column) =>
        typeof(DataGrid).GetMethod("PerformSort", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(grid, [column]);
}
