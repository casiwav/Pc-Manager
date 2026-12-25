using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class SpokenTextTests
{
    [Fact]
    public void A_result_follows_the_language_until_something_else_is_written()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            var window = new ScanWindow();
            try
            {
                UiText.Lang = "en";
                window.ApplyLanguage();
                var dns = (TextBlock)window.FindName("NetDnsStatusText")!;
                var games = (TextBlock)window.FindName("UninstallerStatusText")!;
                dns.Say("5 DNS sağlayıcı test edildi.", "Benchmarked 5 DNS provider(s).");
                games.Say("Eski", "Old");
                games.Text = @"C:\Windows";
                Assert.Equal("Benchmarked 5 DNS provider(s).", dns.Text);

                UiText.Lang = "tr";
                window.ApplyLanguage();
                Assert.Equal("5 DNS sağlayıcı test edildi.", dns.Text);
                Assert.Equal(@"C:\Windows", games.Text);
            }
            finally { UiText.Lang = before; window.Close(); }
        });
    }
}
