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
    internal static readonly DependencyProperty[] Spheres = [.. Enumerable.Range(0, 7).Select(i => Constant("Sphere" + i, new Point4D(), 7 + i))];

    internal MercuryEffect()
    {
        PixelShader = Program;
        var room = new ImageBrush(Picture("room.jpg")) { Stretch = Stretch.Fill };
        room.Freeze();
        SetValue(RoomProperty, room);
        foreach (var property in (DependencyProperty[])[InputProperty, RoomProperty, TimeProperty, PointerProperty, ReachProperty, SplashProperty, GlowProperty, AspectProperty, PixelProperty, .. Spheres])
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
    // Half the height of the picture in the units of the drop, see "q" in Mercury.fx.
    private const double View = 1;
    // The drop never gets wider than this, even after a click. The rest of the control needs no drawing.
    internal const double Widest = 1.12;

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
        _effect?.SetValue(MercuryEffect.GlowProperty, _glow);
    }

    private Point4D _glow;
    private double _speed = 1;

    // The clock only says when the next picture is due; the time of the drop runs along with it, slower or faster.
    private static readonly DependencyProperty BeatProperty = DependencyProperty.Register("Beat", typeof(double), typeof(MercuryView),
        new PropertyMetadata(0.0, (view, args) => ((MercuryView)view).OnBeat((double)args.NewValue)));
    private double _beat, _time, _awake = 1;
    private long _touched = Environment.TickCount64;

    /// <summary>Without mouse or keyboard for this long nobody is looking, and the drop comes to rest.</summary>
    internal const int RestAfter = 30_000;

    /// <summary>How awake the drop is after the next picture: it falls asleep in three seconds and wakes in half of one.</summary>
    internal static double Drowse(double awake, long idle, double seconds) =>
        Math.Clamp(awake + (idle > RestAfter ? -seconds / 3 : seconds * 2), 0, 1);

    private void OnBeat(double beat)
    {
        var seconds = Math.Clamp(beat - _beat, 0, .1);
        _beat = beat;
        _awake = Drowse(_awake, Environment.TickCount64 - _touched, seconds);
        if (_awake <= 0) Follow();
        else Pose(_time + seconds * _speed * _awake * _awake * (3 - 2 * _awake));
    }

    private void OnTouched(object? sender, InputEventArgs args)
    {
        _touched = Environment.TickCount64;
        if (_awake > 0) return;
        _awake = .01;
        Follow();
    }

    /// <summary>Where the spheres are at a time. Here once per picture instead of once for each of its pixels.</summary>
    private void Pose(double t)
    {
        _time = t;
        if (_effect is null) return;
        var splash = (double)_effect.GetValue(MercuryEffect.SplashProperty);
        var reach = (double)_effect.GetValue(MercuryEffect.ReachProperty);
        var hand = (Point)_effect.GetValue(MercuryEffect.PointerProperty);
        _effect.SetValue(MercuryEffect.TimeProperty, t);
        for (var i = 0; i < 7; i++) _effect.SetValue(MercuryEffect.Spheres[i], Sphere(i, t, splash, hand, reach));
    }

    internal static Point4D Sphere(int i, double t, double splash, Point hand, double reach)
    {
        static double S(double x) => Math.Sin(x);
        static double C(double x) => Math.Cos(x);
        if (i == 0) return new(0, .015 * S(t * .9), 0, .40 - splash * .07);
        var (x, y, z, far, size) = i switch
        {
            1 => (C(t * .41), S(t * .53) * .75, S(t * .41) * .6, .46, .19),
            2 => (C(t * .33 + 2.1), S(t * .47 + 1.2) * .8, S(t * .33 + 2.1) * .6, .50, .16),
            3 => (C(-t * .37 + 4.2), S(t * .39 + 3.4) * .8, S(-t * .37 + 4.2) * .6, .52, .14),
            4 => (C(-t * .51 + 1), S(t * .61 + 5) * .85, S(-t * .51 + 1) * .5, .60, .085),
            5 => (S(t * .29) * .5, -.42 - .16 * S(t * .63), .1, 1, .10),
            _ => (C(t * .27 + 3) * .55, .50 + .12 * S(t * .57 + 2), -.1, 1, .075)
        };
        far *= 1 + splash * .55;
        (x, y, z) = (x * far, y * far, z * far);
        // It leans towards the hand, but nothing follows the hand.
        var (dx, dy) = (hand.X - x, hand.Y - y);
        var lean = reach * .34 * Math.Exp(-(dx * dx + dy * dy) * 2.2);
        return new(x + dx * lean, y + dy * lean, z, size);
    }

    private void Attach()
    {
        if (_window is null && Window.GetWindow(this) is { } window)
        {
            _window = window;
            window.Activated += OnWindowChanged;
            window.Deactivated += OnWindowChanged;
            window.StateChanged += OnWindowChanged;
            window.PreviewMouseMove += OnTouched;
            window.PreviewMouseDown += OnTouched;
            window.PreviewMouseWheel += OnTouched;
            window.PreviewKeyDown += OnTouched;
            window.PreviewTouchDown += OnTouched;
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
        _window.PreviewMouseMove -= OnTouched;
        _window.PreviewMouseDown -= OnTouched;
        _window.PreviewMouseWheel -= OnTouched;
        _window.PreviewKeyDown -= OnTouched;
        _window.PreviewTouchDown -= OnTouched;
        _window = null;
        _clock?.Pause();
        Watch(false);
    }

    private void OnWindowChanged(object? sender, EventArgs args)
    {
        _touched = Environment.TickCount64;
        _awake = Math.Max(_awake, .01);
        Choose();
    }

    private void Choose()
    {
        if (CanDraw && _effect is null)
        {
            _effect = new MercuryEffect();
            _effect.SetValue(MercuryEffect.GlowProperty, _glow);
            var forever = new DoubleAnimation(0, 7200, TimeSpan.FromSeconds(7200)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(forever, _pace == Pace.Full ? 60 : 30);
            _stage.CacheMode = Coarse ? new BitmapCache(Resolution) : null;
            var clock = forever.CreateClock();
            _beat = 0;
            ApplyAnimationClock(BeatProperty, clock);
            _clock = clock.Controller;
            _canvas.Effect = _effect;
            Measure();
            Pose(_time);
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

    private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleY;

    // Drawn straight to the window it is sharpest, and the picture in between is saved. A slow card and a very fine
    // screen get fewer pixels instead; there one and a half to a unit cannot be told from more.
    private bool Coarse => _pace != Pace.Full || Dpi > 1.5;

    // A cache does not know about the scale of the screen.
    private double Resolution => !Coarse ? Dpi : _pace == Pace.Full ? 1.5 : .55 * Math.Min(Dpi, 1.5);

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_effect is not null) _stage.CacheMode = Coarse ? new BitmapCache(Resolution) : null;
        Measure();
    }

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
        if (_awake > 0 && IsVisible && _window is { IsActive: true, WindowState: not WindowState.Minimized })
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
        _canvas.Width = Math.Min(ActualWidth, Math.Ceiling(ActualHeight * Widest));
        _effect.SetValue(MercuryEffect.AspectProperty, _canvas.Width / ActualHeight);
        _effect.SetValue(MercuryEffect.PixelProperty, View * 2 / (ActualHeight * Resolution));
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
