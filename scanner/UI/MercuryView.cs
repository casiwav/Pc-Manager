using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace Fosheptic.Scanner.UI;

/// <summary>Shaders/Mercury.fx: a drop of liquid metal that reflects the church of the website.</summary>
internal sealed class MercuryEffect : ShaderEffect
{
    private static readonly PixelShader Program = Load();

    internal static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(MercuryEffect), 0);
    internal static readonly DependencyProperty RoomProperty = RegisterPixelShaderSamplerProperty("Room", typeof(MercuryEffect), 1, SamplingMode.Bilinear);
    internal static readonly DependencyProperty TimeProperty = Constant("Time", 0.0, 0);
    internal static readonly DependencyProperty PointerProperty = Constant("Pointer", new Point(9, 9), 1);
    internal static readonly DependencyProperty ReachProperty = Constant("Reach", 0.0, 2);
    internal static readonly DependencyProperty SplashProperty = Constant("Splash", 0.0, 3);
    internal static readonly DependencyProperty GlowProperty = Constant("Glow", new Point4D(), 4);
    internal static readonly DependencyProperty AspectProperty = Constant("Aspect", 1.0, 5);
    internal static readonly DependencyProperty PixelProperty = Constant("Pixel", .006, 6);

    internal MercuryEffect()
    {
        PixelShader = Program;
        var room = new ImageBrush(Picture("room.jpg")) { Stretch = Stretch.Fill };
        room.Freeze();
        SetValue(RoomProperty, room);
        foreach (var property in new[] { InputProperty, RoomProperty, TimeProperty, PointerProperty, ReachProperty, SplashProperty, GlowProperty, AspectProperty, PixelProperty })
            UpdateShaderValue(property);
    }

    private static DependencyProperty Constant<T>(string name, T start, int register) where T : notnull =>
        DependencyProperty.Register(name, typeof(T), typeof(MercuryEffect), new UIPropertyMetadata(start, PixelShaderConstantCallback(register)));

    private static PixelShader Load()
    {
        var shader = new PixelShader { UriSource = new Uri("pack://application:,,,/FOSHEPTIC;component/UI/Shaders/Mercury.ps"), ShaderRenderMode = ShaderRenderMode.HardwareOnly };
        shader.Freeze();
        return shader;
    }

    internal static BitmapImage Picture(string name)
    {
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.UriSource = new Uri($"pack://application:,,,/FOSHEPTIC;component/assets/metal/{name}");
        picture.EndInit();
        picture.Freeze();
        return picture;
    }
}

/// <summary>
/// Shows the drop. It moves only while its window is the active one, so a game in front is never slowed down, and
/// it is a still picture where Windows animations are off or the graphics card cannot draw it. It watches its own pace:
/// a card that cannot keep up gets a coarser, calmer drop, and after that the still picture.
/// </summary>
public sealed class MercuryView : Grid
{
    // The shader looks a little wider than the picture, see "q" in Mercury.fx.
    private const double View = 1;

    private readonly Image _still = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private readonly Rectangle _canvas = new() { Fill = Brushes.Black, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Grid _stage = new() { IsHitTestVisible = false };
    private MercuryEffect? _effect;
    private ClockController? _clock;
    private Window? _window;

    public MercuryView()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent; // so that the pointer is noticed between the drops as well
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(_still, BitmapScalingMode.HighQuality);
        Children.Add(_still);
        _stage.Children.Add(_canvas);
        Children.Add(_stage);
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        IsVisibleChanged += (_, _) => Follow();
        SizeChanged += (_, _) => Measure();
    }

    internal bool IsLive => _effect is not null;

    internal enum Pace { Full, Light, Still }

    // What this card can do is found out once and kept while the program runs.
    private static Pace _pace = SystemParameters.PowerLineStatus == PowerLineStatus.Offline ? Pace.Light : Pace.Full;

    /// <summary>The next pace after the middle one of the times between two pictures, in milliseconds. A single hitch changes nothing.</summary>
    internal static Pace Judge(Pace now, IReadOnlyCollection<double> times)
    {
        if (times.Count == 0) return now;
        var middle = times.Order().ElementAt(times.Count / 2);
        return now switch
        {
            Pace.Full when middle > 24 => Pace.Light,
            Pace.Light when middle > 42 => Pace.Still,
            _ => now
        };
    }

    private const int Skip = 150, Take = 120;
    private readonly List<double> _times = [];
    private int _seen;
    private TimeSpan _last;
    private bool _watching;

    private void Watch(bool on)
    {
        if (on == _watching) return;
        _watching = on;
        (_seen, _last) = (0, default);
        _times.Clear();
        if (on) CompositionTarget.Rendering += OnRendering;
        else CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        var at = ((RenderingEventArgs)args).RenderingTime;
        if (at == _last) return;
        if (_seen++ > Skip) _times.Add((at - _last).TotalMilliseconds); // the program is busy right after it opened
        _last = at;
        if (_times.Count < Take) return;
        var next = Judge(_pace, _times);
        Watch(false);
        _judged = next == _pace;
        if (_judged) return;
        _pace = next;
        Stop();
        Choose();
    }

    private bool _judged;

    internal static bool CanDraw => _pace != Pace.Still && SystemParameters.ClientAreaAnimation && RenderCapability.Tier >> 16 >= 2 &&
        RenderCapability.IsPixelShaderVersionSupported(3, 0) && RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly;

    /// <summary>The colour of the light from below and how fast the metal moves. 1 is calm.</summary>
    internal void SetMood(Color glow, double strength, double speed)
    {
        _glow = new Point4D(glow.ScR, glow.ScG, glow.ScB, strength);
        _speed = speed;
        if (_effect is null) return;
        _effect.SetValue(MercuryEffect.GlowProperty, _glow);
        if (_clock is not null) _clock.SpeedRatio = speed;
    }

    private Point4D _glow;
    private double _speed = 1;

    private void Attach()
    {
        if (_window is null && Window.GetWindow(this) is { } window)
        {
            _window = window;
            window.Activated += OnWindowChanged;
            window.Deactivated += OnWindowChanged;
            window.StateChanged += OnWindowChanged;
        }
        RenderCapability.TierChanged += OnWindowChanged;
        Choose();
    }

    private void Detach()
    {
        RenderCapability.TierChanged -= OnWindowChanged;
        if (_window is null) return;
        _window.Activated -= OnWindowChanged;
        _window.Deactivated -= OnWindowChanged;
        _window.StateChanged -= OnWindowChanged;
        _window = null;
        _clock?.Pause();
        Watch(false);
    }

    private void OnWindowChanged(object? sender, EventArgs args) => Choose();

    private void Choose()
    {
        if (CanDraw && _effect is null)
        {
            _effect = new MercuryEffect();
            _effect.SetValue(MercuryEffect.GlowProperty, _glow);
            var forever = new DoubleAnimation(0, 7200, TimeSpan.FromSeconds(7200)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(forever, _pace == Pace.Full ? 60 : 30);
            _stage.CacheMode = new BitmapCache(Sharpness);
            var clock = forever.CreateClock();
            _effect.ApplyAnimationClock(MercuryEffect.TimeProperty, clock);
            _clock = clock.Controller;
            if (_clock is not null) _clock.SpeedRatio = _speed;
            _canvas.Effect = _effect;
            Measure();
        }
        else if (!CanDraw && _effect is not null)
        {
            Stop();
        }
        if (_effect is null && _still.Source is null) _still.Source = MercuryEffect.Picture("mercury.png");
        _canvas.Visibility = _effect is null ? Visibility.Collapsed : Visibility.Visible;
        _still.Visibility = _effect is null ? Visibility.Visible : Visibility.Collapsed;
        Follow();
    }

    private static double Sharpness => _pace == Pace.Full ? .85 : .55;

    private void Stop()
    {
        _clock?.Remove();
        _canvas.Effect = null;
        _stage.CacheMode = null;
        _effect = null;
        _clock = null;
    }

    private void Follow()
    {
        if (_clock is null)
        {
            Watch(false);
            return;
        }
        if (IsVisible && _window is { IsActive: true, WindowState: not WindowState.Minimized })
        {
            _clock.Resume();
            Watch(!_judged);
        }
        else
        {
            _clock.Pause();
            Watch(false);
        }
    }

    private void Measure()
    {
        if (_effect is null || ActualHeight < 1) return;
        _effect.SetValue(MercuryEffect.AspectProperty, ActualWidth / ActualHeight);
        _effect.SetValue(MercuryEffect.PixelProperty, View * 2 / (ActualHeight * Sharpness));
    }

    private static DoubleAnimation Ease(double to, int milliseconds) => new(to, TimeSpan.FromMilliseconds(milliseconds))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };

    protected override void OnMouseMove(MouseEventArgs args)
    {
        base.OnMouseMove(args);
        if (_effect is null || ActualHeight < 1) return;
        var at = args.GetPosition(this);
        var to = new Point((at.X / ActualWidth * 2 - 1) * ActualWidth / ActualHeight * View, (1 - at.Y / ActualHeight * 2) * View);
        if ((double)_effect.GetValue(MercuryEffect.ReachProperty) < .02) _effect.BeginAnimation(MercuryEffect.PointerProperty, new PointAnimation(to, TimeSpan.Zero));
        else _effect.BeginAnimation(MercuryEffect.PointerProperty, new PointAnimation(to, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        _effect.BeginAnimation(MercuryEffect.ReachProperty, Ease(1, 420));
    }

    protected override void OnMouseLeave(MouseEventArgs args)
    {
        base.OnMouseLeave(args);
        _effect?.BeginAnimation(MercuryEffect.ReachProperty, Ease(0, 900));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs args)
    {
        base.OnMouseLeftButtonDown(args);
        Splash();
    }

    internal void Splash() =>
        _effect?.BeginAnimation(MercuryEffect.SplashProperty, new DoubleAnimationUsingKeyFrames
        {
            KeyFrames =
            {
                new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(170)), new CubicEase { EasingMode = EasingMode.EaseOut }),
                new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1900)), new CubicEase { EasingMode = EasingMode.EaseInOut })
            }
        });
}
