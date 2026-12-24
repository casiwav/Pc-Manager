using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Fosheptic.Scanner;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class AccessibilityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_control_has_a_name_and_a_visible_keyboard_focus(bool inTurkish)
    {
        var unnamed = new List<string>();
        var invisible = new List<string>();
        WpfHost.Run(() =>
        {
            var turkish = UiText.IsTurkish;
            var window = new ScanWindow();
            try
            {
                UiText.IsTurkish = inTurkish;
                window.ApplyLanguage();
                foreach (var control in Controls(window))
                {
                    var peer = UIElementAutomationPeer.CreatePeerForElement(control);
                    if (string.IsNullOrWhiteSpace(peer?.GetName())) unnamed.Add(Describe(control));
                    if (control is not (TextBoxBase or DataGrid) && control.FocusVisualStyle is { } style &&
                        !ReferenceEquals(style, control.TryFindResource("FocusRing")))
                    {
                        invisible.Add(Describe(control));
                    }
                }
            }
            finally
            {
                window.Close();
                UiText.IsTurkish = turkish;
            }
        });

        Assert.True(unnamed.Count == 0, $"{unnamed.Count} without a name:\n" + string.Join("\n", unnamed));
        Assert.True(invisible.Count == 0, $"{invisible.Count} without a visible focus:\n" + string.Join("\n", invisible));
    }

    private static string Describe(Control c) => $"{c.GetType().Name} {c.Name} {AutomationProperties.GetName(c)}{(c as ContentControl)?.Content}".TrimEnd();

    private static IEnumerable<Control> Controls(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is Control { Focusable: true } control and (ButtonBase or TextBoxBase or Selector or RangeBase or Expander) and not ProgressBar)
                yield return control;
            foreach (var inner in Controls(child)) yield return inner;
        }
    }
}
