using System.Windows.Controls;
using Fosheptic.Scanner;
using Fosheptic.Scanner.SystemTools;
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
                // The usual order: "looking..." first, then the result a service put together
                var updates = (TextBlock)window.FindName("SmartCareSummaryText")!;
                updates.Say("Bakılıyor...", "Looking...");
                updates.Text = UiText.Pick("21 uygulama bulundu.", "Found 21 apps.");
                Assert.Equal("Benchmarked 5 DNS provider(s).", dns.Text);

                UiText.Lang = "tr";
                window.ApplyLanguage();
                Assert.Equal("5 DNS sağlayıcı test edildi.", dns.Text);
                Assert.Equal(@"C:\Windows", games.Text);
                Assert.Equal("21 uygulama bulundu.", updates.Text);
            }
            finally { UiText.Lang = before; window.Close(); }
        });
    }

    [Fact]
    public void The_rows_of_a_table_follow_the_language_and_names_from_the_PC_do_not()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            var window = new ScanWindow();
            try
            {
                UiText.Lang = "en";
                window.ApplyLanguage();
                // A file whose name has the same letters as a word of the app
                var name = new string("Other".AsSpan());
                var files = (DataGrid)window.FindName("StorageLargeFilesGrid")!;
                files.ItemsSource = new List<DiskLargeFileRowVm>
                {
                    new("setup", ShellHelpers.LocalizeFileCategory(LargeFileCategory.Installers), ShellHelpers.FormatBytes(1_610_612_736), "", @"C:\setup"),
                    new(name, ShellHelpers.LocalizeFileCategory(LargeFileCategory.Other), "", "", @"C:\Other")
                };
                files.SelectedIndex = 1;
                Assert.Equal("Installers", ((DiskLargeFileRowVm)files.Items[0]).CategoryText);

                UiText.Lang = "tr";
                window.ApplyLanguage();
                var (first, second) = ((DiskLargeFileRowVm)files.Items[0], (DiskLargeFileRowVm)files.Items[1]);
                Assert.Equal(("Kurulum", "1,50 GB"), (first.CategoryText, first.SizeText));
                Assert.Equal(("Diğer", "Other"), (second.CategoryText, second.Name));
                Assert.Same(second, files.SelectedItem);

                UiText.Lang = "en";
                window.ApplyLanguage();
                Assert.Equal(("Installers", "1.50 GB"), (first.CategoryText, first.SizeText));
            }
            finally { UiText.Lang = before; window.Close(); }
        });
    }

    [Fact]
    public void A_sentence_made_of_parts_is_put_together_in_both_languages()
    {
        WpfHost.Run(() =>
        {
            var before = UiText.Lang;
            try
            {
                UiText.Lang = "en";
                var size = ShellHelpers.FormatBytes(1536);
                var line = UiText.Join(" · ", [UiText.Write($"{UiText.Pick("Boyut", "Size")}: {size}"), UiText.Write($"{2.5:0.0} s")]);
                Assert.Equal("Size: 1.5 KB · 2.5 s", line);
                UiText.Lang = "tr";
                Assert.Equal("Boyut: 1,5 KB · 2,5 s", UiText.Again(line));
                // The same letters as a stored state, even as a literal in this program, are not this app's sentence
                UiText.Lang = "en";
                var word = UiText.Pick("İmzasız", "Unsigned");
                UiText.Lang = "tr";
                Assert.Equal("Unsigned", UiText.Again("Unsigned"));
                Assert.Equal("İmzasız", UiText.Again(word));
            }
            finally { UiText.Lang = before; }
        });
    }
}
