using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace Fosheptic.Scanner.UI;

/// <summary>
/// Keeps a control from starting the same slow job twice. The control ignores clicks and shows a busy cursor until disposed.
/// Its IsEnabled value is left alone, because the jobs themselves set it.
/// </summary>
internal sealed class BusyButton : IDisposable
{
    private static readonly ConditionalWeakTable<object, BusyButton> Held = [];

    private readonly FrameworkElement? _element;
    private readonly bool _hitTest;
    private readonly bool _focusable;
    private readonly double _opacity;

    private BusyButton(FrameworkElement? element)
    {
        _element = element;
        if (element is null) return;
        _hitTest = element.IsHitTestVisible;
        _focusable = element.Focusable;
        _opacity = element.Opacity;
        element.IsHitTestVisible = false;
        element.Focusable = false;
        element.Opacity = _opacity * 0.6;
        Mouse.OverrideCursor = Cursors.AppStarting;
    }

    /// <summary>Returns null when the control is already busy. A sender that is not a control is never blocked.</summary>
    internal static BusyButton? Hold(object? sender)
    {
        if (sender is not FrameworkElement element || element is Window) return new BusyButton(null);
        if (Held.TryGetValue(element, out _)) return null;
        var busy = new BusyButton(element);
        Held.Add(element, busy);
        return busy;
    }

    public void Dispose()
    {
        if (_element is null || !Held.Remove(_element)) return;
        _element.IsHitTestVisible = _hitTest;
        _element.Focusable = _focusable;
        _element.Opacity = _opacity;
        if (!Held.Any()) Mouse.OverrideCursor = null;
    }
}
