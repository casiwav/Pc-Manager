using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class SimpleViewTests
{
    [Fact]
    public void Expert_tabs_leave_but_a_page_that_is_open_keeps_its_tab()
    {
        WpfHost.Run(() =>
        {
            var window = new ScanWindow();
            var open = typeof(ScanWindow).GetMethod("SwitchTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Visibility Tab(string name) => ((RadioButton)window.FindName(name)!).Visibility;

            open.Invoke(window, ["findings"]);
            window.SetSimpleView(true);
            Assert.Equal(Visibility.Collapsed, Tab("SubSecIntel"));
            Assert.Equal(Visibility.Collapsed, Tab("SubSysDiff"));
            Assert.Equal(Visibility.Visible, Tab("SubSecFindings"));
            Assert.Equal(Visibility.Visible, Tab("SubCleanUndo"));

            // As Ctrl+K does.
            open.Invoke(window, ["intel"]);
            Assert.Equal(Visibility.Visible, Tab("SubSecIntel"));
            open.Invoke(window, ["findings"]);
            Assert.Equal(Visibility.Collapsed, Tab("SubSecIntel"));

            window.SetSimpleView(false);
            Assert.Equal(Visibility.Visible, Tab("SubSecIntel"));
            window.Close();
        });
    }
}
