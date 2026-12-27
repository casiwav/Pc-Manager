using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class HostsTableTests
{
    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("  https://WWW.Example.com/page?x=1 ", "www.example.com")]
    [InlineData("example.com:8080", "example.com")]
    [InlineData("çiçek.com", "xn--iek-1lab.com")]
    [InlineData("", null)]
    [InlineData("two words", null)]
    [InlineData("localhost", null)]
    [InlineData("10.0.0.1", null)]
    public void A_name_or_a_pasted_address_gives_the_site(string input, string? host) =>
        Assert.Equal(host, PrivacyAndHostsManager.HostFromInput(input));

    [Fact]
    public void Windows_sample_lines_are_told_apart_from_rules_that_are_off()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "#      102.54.94.97     rhino.acme.com          # source server\r\n#\t::1             localhost\r\n# 0.0.0.0 paused.example\r\n127.0.0.1 localhost\r\n");
            var rules = PrivacyAndHostsManager.ReadHostsEntries(path).Where(e => !PrivacyAndHostsManager.IsWindowsSample(e));
            Assert.Equal(["paused.example", "localhost"], rules.Select(e => e.Hostname));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_site_goes_into_the_table_once_and_stays_when_the_language_changes()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            var window = new ScanWindow();
            try
            {
                var grid = (DataGrid)window.FindName("HostsGrid")!;
                var box = (TextBox)window.FindName("TxtHostsSite")!;
                void Press(string button) => ((Button)window.FindName(button)!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

                grid.ItemsSource = null;
                window.ShowHosts([]);
                box.Text = "https://example.com/";
                Press("BtnHostsBlock");
                box.Text = "www.example.com";
                Press("BtnHostsBlock");
                // Each name is blocked for IPv4 and IPv6.
                Assert.Equal(
                    ["example.com 0.0.0.0", "example.com ::", "www.example.com 0.0.0.0", "www.example.com ::"],
                    grid.Items.Cast<EditableHostsRowVm>().Select(r => $"{r.Hostname} {r.IpAddress}"));

                UiText.Lang = before == "tr" ? "en" : "tr";
                window.ApplyLanguage();
                Assert.Equal(4, grid.Items.Count);

                grid.SelectedIndex = 0;
                Press("BtnHostsRemove");
                Assert.Equal(["www.example.com", "www.example.com"], grid.Items.Cast<EditableHostsRowVm>().Select(r => r.Hostname));
            }
            finally { UiText.Lang = before; window.Close(); }
        });
    }
}
