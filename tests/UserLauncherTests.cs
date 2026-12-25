using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class UserLauncherTests
{
    private static readonly string Tool = Path.Combine(Environment.SystemDirectory, "where.exe");

    private static InstalledProgramEntry Program(string uninstall, bool perUser) =>
        new("Example", "Maker", "1.0", string.Empty, uninstall, 0, perUser);

    [Fact]
    public void An_uninstaller_of_the_users_own_program_opens_with_the_users_rights()
    {
        (string File, string Arguments)? opened = null;
        var result = AppUninstallerAndLeftoverService.LaunchUninstaller(
            Program($"\"{Tool}\" /remove", perUser: true),
            (file, arguments) => { opened = (file, arguments); return true; });

        Assert.True(result.Success);
        Assert.Equal((Tool, "/remove"), opened);
    }

    [Fact]
    public void It_is_not_started_as_administrator_when_the_desktop_refuses()
    {
        var result = AppUninstallerAndLeftoverService.LaunchUninstaller(Program(Tool, perUser: true), (_, _) => false);
        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("ms-settings:windowsupdate", true)]
    [InlineData("https://www.nvidia.com/", true)]
    [InlineData("http://www.nvidia.com/", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    public void Settings_pages_and_secure_web_pages_open_and_nothing_else(string address, bool allowed)
    {
        string? opened = null;
        Assert.Equal(allowed, DriverAndWindowsUpdateService.OpenOfficialUrl(address, a => { opened = a; return true; }));
        Assert.Equal(allowed ? address : null, opened);
    }

    [Fact]
    public void A_file_in_the_users_folder_counts_as_the_users_own()
    {
        var inProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local", "x", "un.exe");
        Assert.True(AppUninstallerAndLeftoverService.RunsWithUserRights(Program(inProfile, perUser: false), inProfile));
        Assert.False(AppUninstallerAndLeftoverService.RunsWithUserRights(Program(Tool, perUser: false), Tool));
        Assert.True(AppUninstallerAndLeftoverService.RunsWithUserRights(Program(Tool, perUser: true), Tool));
    }
}
