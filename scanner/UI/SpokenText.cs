using System.Windows;
using System.Windows.Controls;

namespace Fosheptic.Scanner.UI;

/// <summary>
/// A message that remembers both languages. Results of a tool stay on the page, and without this they would stay in the
/// language they were written in when the user switches.
/// </summary>
internal static class SpokenText
{
    private static readonly DependencyProperty BothProperty = DependencyProperty.RegisterAttached(
        "Both", typeof(Both), typeof(SpokenText), new PropertyMetadata(null));

    private sealed record Both(string Tr, string En);

    internal static void Say(this TextBlock text, string tr, string en)
    {
        text.SetValue(BothProperty, new Both(tr, en));
        text.Text = UiText.Pick(tr, en);
    }

    internal static void Say(this TextBox box, string tr, string en)
    {
        box.SetValue(BothProperty, new Both(tr, en));
        box.Text = UiText.Pick(tr, en);
    }

    /// <summary>Repeats the messages that are still shown in the language that is set now.</summary>
    internal static void Repeat(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            // Something else may have been written since; that is not ours to change.
            if (child.GetValue(BothProperty) is Both both)
            {
                if (child is TextBlock text && (text.Text == both.Tr || text.Text == both.En)) text.Text = UiText.Pick(both.Tr, both.En);
                else if (child is TextBox box && (box.Text == both.Tr || box.Text == both.En)) box.Text = UiText.Pick(both.Tr, both.En);
            }
            Repeat(child);
        }
    }
}
