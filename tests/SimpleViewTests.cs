using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class SimpleViewTests
{
    [Fact]
    public void Expert_tools_leave_the_menu_but_an_open_expert_page_keeps_its_place()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var open = typeof(ScanWindow).GetMethod("SwitchTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Visibility Tab(string name) => ((RadioButton)window.FindName(name)!).Visibility;

            open.Invoke(window, ["findings"]);
            window.SetSimpleView(true);
            Assert.Equal(Visibility.Collapsed, Tab("NavExpertHub"));
            Assert.Equal(Visibility.Visible, Tab("NavSystemHub"));
            Assert.Equal(Visibility.Visible, Tab("NavThemeStudio"));

            // As Ctrl+K does.
            open.Invoke(window, ["intel"]);
            Assert.Equal(Visibility.Visible, Tab("NavExpertHub"));
            open.Invoke(window, ["findings"]);
            Assert.Equal(Visibility.Collapsed, Tab("NavExpertHub"));

            window.SetSimpleView(false);
            Assert.Equal(Visibility.Visible, Tab("NavExpertHub"));
            window.Close();
        });
    }
}
