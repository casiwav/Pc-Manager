using System.Buffers.Binary;
using System.Text;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class WingetAliasTests
{
    private const string Family = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
    private const string Target = @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.27.0.0_x64__8wekyb3d8bbwe\winget.exe";

    private static byte[] Link(uint tag, string family, string target)
    {
        var texts = Encoding.Unicode.GetBytes($"{family}\0{family}!winget\0{target}\0" + "0\0");
        var data = new byte[12 + texts.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, tag);
        texts.CopyTo(data, 12);
        return data;
    }

    [Theory]
    [InlineData(0x8000001BU, Family, Target, true)]
    [InlineData(0xA000000CU, Family, Target, false)]
    [InlineData(0x8000001BU, "Other.App_8wekyb3d8bbwe", Target, false)]
    [InlineData(0x8000001BU, Family, @"C:\Users\Demo\winget.exe", false)]
    [InlineData(0x8000001BU, Family, @"C:\Program Files\WindowsApps\..\..\Users\winget.exe", false)]
    [InlineData(0x8000001BU, Family, @"C:\Program Files\WindowsApps\Other_1.0_x64__abc\winget.exe", false)]
    [InlineData(0x8000001BU, Family, @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.27.0.0_x64__8wekyb3d8bbwe\other.exe", false)]
    public void Only_the_link_to_microsofts_package_is_accepted(uint tag, string family, string target, bool accepted) =>
        Assert.Equal(accepted, WingetAlias.IsMicrosoftLink(Link(tag, family, target), @"C:\Program Files"));

    [Fact]
    public void An_ordinary_file_in_its_place_is_refused()
    {
        var file = Path.Combine(Path.GetTempPath(), $"winget-{Guid.NewGuid():N}.exe");
        File.WriteAllText(file, "x");
        try
        {
            using var alias = WingetAlias.Open(file);
            Assert.Null(alias);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
