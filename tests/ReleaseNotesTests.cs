using System.Text.RegularExpressions;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

public sealed class ReleaseNotesTests
{
    private const string Page = """
        ### English
        - **Clean my PC**: one `page`.
        - Second

        ### Türkçe
        - **PC'mi Temizle**: tek sayfa.

        [All changes / Bütün değişiklikler](https://example.test/CHANGELOG.md)

        <details>
        <summary>Setup</summary>
        """;

    [Fact]
    public void The_update_window_shows_the_changes_in_the_language_of_the_app()
    {
        Assert.Equal($"• Clean my PC: one page.{Environment.NewLine}• Second", ReleaseNotes.ForReader(Page, turkish: false));
        Assert.Equal("• PC'mi Temizle: tek sayfa.", ReleaseNotes.ForReader(Page, turkish: true));
    }

    [Fact]
    public void A_page_in_another_form_is_shown_as_it_is()
    {
        Assert.Equal("Just text", ReleaseNotes.ForReader("Just text", turkish: true));
        Assert.Equal(string.Empty, ReleaseNotes.ForReader(null, turkish: true));
    }

    [Fact]
    public void The_newest_version_has_short_notes_in_both_languages()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CHANGELOG.md"))) folder = folder.Parent;
        Assert.NotNull(folder);

        var newest = Regex.Split(File.ReadAllText(Path.Combine(folder.FullName, "CHANGELOG.md")), @"^## ", RegexOptions.Multiline)[1];
        var notes = Regex.Split(newest, @"^### Details", RegexOptions.Multiline)[0];

        // Discord cuts off after 4000 characters, which would lose the end of the Turkish half.
        Assert.InRange(notes.Length, 200, 3900);
        Assert.NotEmpty(ReleaseNotes.ForReader(notes, turkish: true));
        Assert.NotEqual(ReleaseNotes.ForReader(notes, turkish: true), ReleaseNotes.ForReader(notes, turkish: false));
    }
}
