using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class StoreAndWingetCompletenessTests
{
    private const string Table = """
        Name        Id            Version Available Source
        --------------------------------------------------
        Acme Player Acme.Player   1.0     2.0       winget
        1 upgrades available.

        The following packages have an upgrade available, but require explicit targeting for upgrade:
        Name        Id            Version Available Source
        --------------------------------------------------
        Acme Chat   Acme.Chat     3.0     4.0       winget
        """;

    [Fact]
    public void Both_winget_tables_are_read() =>
        Assert.Equal(["Acme.Player", "Acme.Chat"],
            FileUnlockerAndWingetService.ParseWingetUpgradeOutput(Table).Select(a => a.Id));

    [Fact]
    public void A_table_that_cannot_be_read_is_not_reported_as_up_to_date()
    {
        var check = FileUnlockerAndWingetService.ReadCheck(0, "A B\n--------------------\nsomething else\n", "");

        Assert.Empty(check.Apps);
        Assert.NotNull(check.Problem);
        Assert.Null(FileUnlockerAndWingetService.ReadCheck(0, "No installed package found.", "").Problem);
    }

    [Fact]
    public void Updates_of_programs_with_unknown_versions_are_included() =>
        Assert.Contains("--include-unknown", FileUnlockerAndWingetService.UpgradeArguments("Acme.Player"));

    [Theory]
    [InlineData("Microsoft.Windows.Photos", "Store", false)]
    [InlineData("Microsoft.Windows.DevHome", "Store", false)]
    [InlineData("Microsoft.Windows.Photos", "4", true)]
    [InlineData("Microsoft.Windows.SecHealthUI", "Store", true)]
    [InlineData("Microsoft.Windows.ShellExperienceHost", "Store", true)]
    [InlineData("Microsoft.WindowsStore", "Store", true)]
    [InlineData("Microsoft.DesktopAppInstaller", "Store", true)]
    public void Ordinary_apps_with_windows_like_names_are_removable(string name, string signature, bool isProtected)
    {
        var json = $$"""[{"Name":"{{name}}","PackageFullName":"{{name}}_1_x64__abc","Publisher":"CN=Microsoft","Version":"1.0","IsFramework":false,"NonRemovable":false,"SignatureKind":{{(signature == "4" ? "4" : "\"" + signature + "\"")}}}]""";

        Assert.Equal(isProtected, Assert.Single(BloatwareAndTasksManager.ParseAppxJson(json)).IsProtectedSystem);
    }
}
