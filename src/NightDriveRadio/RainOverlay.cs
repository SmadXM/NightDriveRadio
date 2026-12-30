using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NightDriveRadio;

/// <summary>
/// A deliberately light, purely cosmetic windshield layer. Everything is drawn
/// into its own bounds; it does not own the audio engine or intercept input.
/// </summary>
public sealed class RainOverlay : FrameworkElement
{
    private const int ParticleCapacity = 92;
    private const int SnowCapacity = 66;
    private const double DefaultWindshieldBottom = .645;
    private const double DefaultWindshieldLeftBottom = .115;
    private const double BaseWiperPivotX = .285;
    private const double BaseWiperRadiusX = .43;
    private const double BaseWiperRadiusY = .44;

    private double WiperPivotX => Math.Max(BaseWiperPivotX, WindshieldLeftBottom + .025);
    private double WiperPivotY => WindshieldBottom - .010;
    private double WiperRadiusX => BaseWiperRadiusX;
    private double WiperRadiusY => BaseWiperRadiusY * WindshieldBottom / DefaultWindshieldBottom;

    public static readonly DependencyProperty RainIntensityProperty =
        DependencyProperty.Register(nameof(RainIntensity), typeof(double), typeof(RainOverlay),
            new FrameworkPropertyMetadata(.46, FrameworkPropertyMetadataOptions.AffectsRender,
                OnOptionChanged, CoerceIntensity));

    public static readonly DependencyProperty SnowModeProperty =
        DependencyProperty.Register(nameof(SnowMode), typeof(bool), typeof(RainOverlay),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnOptionChanged));

    public static readonly DependencyProperty TrafficIntensityProperty =
        DependencyProperty.Register(nameof(TrafficIntensity), typeof(double), typeof(RainOverlay),
            new FrameworkPropertyMetadata(.5, FrameworkPropertyMetadataOptions.AffectsRender,
                OnOptionChanged, CoerceIntensity));

    public static readonly DependencyProperty WindshieldBottomProperty =
        DependencyProperty.Register(nameof(WindshieldBottom), typeof(double), typeof(RainOverlay),
            new FrameworkPropertyMetadata(DefaultWindshieldBottom,
                FrameworkPropertyMetadataOptions.AffectsRender, OnOptionChanged, CoerceWindshieldBottom));

    public static readonly DependencyProperty WindshieldLeftBottomProperty =
        DependencyProperty.Register(nameof(WindshieldLeftBottom), typeof(double), typeof(RainOverlay),
            new FrameworkPropertyMetadata(DefaultWindshieldLeftBottom,
                FrameworkPropertyMetadataOptions.AffectsRender, OnOptionChanged, CoerceWindshieldLeftBottom));

    public static readonly DependencyProperty MotionEnabledProperty =
        DependencyProperty.Register(nameof(MotionEnabled), typeof(bool), typeof(RainOverlay),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender, OnOptionChanged));

    public static readonly DependencyProperty WipersProperty =
        DependencyProperty.Register(nameof(Wipers), typeof(bool), typeof(RainOverlay),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnOptionChanged));

    public double RainIntensity
    {
        get => (double)GetValue(RainIntensityProperty);
        set => SetValue(RainIntensityProperty, value);
    }

    /// <summary>Render gentle drifting snow instead of glass droplets; both use RainIntensity as precipitation density.</summary>
    public bool SnowMode
    {
        get => (bool)GetValue(SnowModeProperty);
        set => SetValue(SnowModeProperty, value);
    }

    /// <summary>Distant vehicle-light frequency and restrained brightness, independent of precipitation.</summary>
    public double TrafficIntensity
    {
        get => (double)GetValue(TrafficIntensityProperty);
        set => SetValue(TrafficIntensityProperty, value);
    }

    /// <summary>Normalized lower extent of the glass, measured from the top of the selected scene.</summary>
    public double WindshieldBottom
    {
        get => (double)GetValue(WindshieldBottomProperty);
        set => SetValue(WindshieldBottomProperty, value);
    }

    /// <summary>Normalized lower-left glass boundary; narrows the clip around angled pillars/dashboard.</summary>
    public double WindshieldLeftBottom
    {
        get => (double)GetValue(WindshieldLeftBottomProperty);
        set => SetValue(WindshieldLeftBottomProperty, value);
    }

    public bool MotionEnabled
    {
        get => (bool)GetValue(MotionEnabledProperty);
        set => SetValue(MotionEnabledProperty, value);
    }

    public bool Wipers
    {
        get => (bool)GetValue(WipersProperty);
        set => SetValue(WipersProperty, value);
    }

    public void SetWeather(double intensity, bool wipers)
    {
        // SetCurrentValue also works when these properties are bound by the
        // host, rather than tearing down an existing data binding.
        SetCurrentValue(RainIntensityProperty, intensity);
        SetCurrentValue(WipersProperty, wipers);
    }

    private readonly DispatcherTimer _timer;
    private readonly Random _random = new(0x4E4452);
    private readonly RainDrop[] _drops = new RainDrop[ParticleCapacity];
    // Separate seed keeps the established rain and traffic random streams
    // unchanged when a new snow scene is first selected.
    private readonly Random _snowRandom = new(0x534E4F57);
    private readonly SnowFlake[] _flakes = new SnowFlake[SnowCapacity];
    private readonly Dictionary<(int Tone, int Width), Pen> _pens = new();
    private readonly TrafficLight[] _traffic = new TrafficLight[2];
    private Window? _window;
    private Geometry? _windscreen;
    private Size _clipSize;
    private long _lastTick;
    private double _clock;
    private double _nextTraffic = 5.2;
    private double _sweepTime = 0;
    private double _wiperAngle = .075;
    private bool _sweeping;
    private static readonly Brush DropBody = BrushOf(27, 119, 160, 183);
    private static readonly Brush DropShade = BrushOf(65, 8, 24, 35);
    private static readonly Brush DropSpecular = BrushOf(86, 190, 218, 227);
    private static readonly Brush DropCore = BrushOf(36, 209, 224, 231);
    private static readonly Brush FarSnow = BrushOf(101, 209, 224, 232);
    private static readonly Brush NearSnow = BrushOf(134, 232, 240, 244);
    private static readonly Brush SnowSoft = Glow(222, 234, 241);
    private static readonly Brush RedGlow = Glow(228, 90, 72);
    private static readonly Brush WhiteGlow = Glow(212, 219, 228);
    private static readonly Brush RedCore = BrushOf(107, 248, 121, 94);
    private static readonly Brush WhiteCore = BrushOf(120, 224, 232, 241);
    private static readonly Brush[] Ink =
    {
        BrushOf(57, 147, 181, 202), // fine rain reflection
        BrushOf(29, 11, 25, 38),    // adjacent dark edge of RainDrop
        BrushOf(69, 204, 223, 229), // short specular bead
        BrushOf(53, 206, 229, 244), // moving headlight smear
        BrushOf(49, 248, 109, 87),  // moving taillight smear
        BrushOf(202, 10, 15, 20),   // rubber blade
        BrushOf(115, 113, 127, 139),// tiny metal edge
        BrushOf(155, 11, 20, 26)    // wiper stalk
    };

    public RainOverlay()
    {
        Focusable = false;
        IsHitTestVisible = false;
        ClipToBounds = true;
        for (var i = 0; i < _drops.Length; i++) _drops[i] = NewDrop(true);
        for (var i = 0; i < _flakes.Length; i++) _flakes[i] = NewFlake(true);
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1.0 / 24.0)
        };
        _timer.Tick += OnTick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnVisibilityChanged;
    }

    private static object CoerceIntensity(DependencyObject obj, object value)
    {
        var intensity = (double)value;
        return double.IsFinite(intensity) ? Math.Clamp(intensity, 0, 1) : 0d;
    }

    private static object CoerceWindshieldBottom(DependencyObject obj, object value)
    {
        double bottom = (double)value;
        return double.IsFinite(bottom) ? Math.Clamp(bottom, .50, .65) : DefaultWindshieldBottom;
    }

    private static object CoerceWindshieldLeftBottom(DependencyObject obj, object value)
    {
        double left = (double)value;
        return double.IsFinite(left) ? Math.Clamp(left, .05, .38) : DefaultWindshieldLeftBottom;
    }

    private static void OnOptionChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        var overlay = (RainOverlay)obj;
        if (args.Property == WindshieldBottomProperty || args.Property == WindshieldLeftBottomProperty)
        {
            // The same layout size can display a different scene. Invalidate
            // the cached polygon immediately, independent of resize events.
            overlay._windscreen = null;
        }
        if (args.Property == WipersProperty && !overlay.Wipers)
        {
            overlay._sweepTime = 0;
            overlay._sweeping = false;
            overlay._wiperAngle = .075;
        }
        if (args.Property == TrafficIntensityProperty)
        {
            double before = (double)args.OldValue;
            double after = overlay.TrafficIntensity;
            if (after <= 0)
            {
                // A dry, traffic-free scene must immediately remove any
                // previously active light, not leave a fading ghost.
                if (overlay._traffic is not null) Array.Clear(overlay._traffic);
                overlay._nextTraffic = overlay._clock + 5.2;
            }
            else if (before <= 0)
                overlay._nextTraffic = overlay._clock + 4.5;
            else
            {
                double remaining = Math.Max(0, overlay._nextTraffic - overlay._clock);
                overlay._nextTraffic = overlay._clock + Math.Clamp(remaining * before / after, 0, 245);
            }
        }
        // Dependency property callbacks can occur during construction/XAML
        // initialization, before the timer has been made.
        if (overlay._timer is not null) overlay.UpdateTimer();
        overlay.InvalidateVisual();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        // IsVisible alone does not reliably indicate a minimized WPF window.
        // Observe the window state too, and release the subscription on unload.
        var window = Window.GetWindow(this);
        if (!ReferenceEquals(window, _window))
        {
            DetachWindow();
            _window = window;
            if (_window is not null)
            {
                _window.StateChanged += OnWindowStateChanged;
                _window.Closed += OnWindowClosed;
            }
        }
        UpdateTimer();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        StopTimer();
        DetachWindow();
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => UpdateTimer();

    private void OnWindowStateChanged(object? sender, EventArgs args) => UpdateTimer();

    private void OnWindowClosed(object? sender, EventArgs args)
    {
        StopTimer();
        DetachWindow();
    }

    private void DetachWindow()
    {
        if (_window is { } w)
        {
            w.StateChanged -= OnWindowStateChanged;
            w.Closed -= OnWindowClosed;
        }
        _window = null;
    }

    private bool CanAnimate => IsLoaded && IsVisible && MotionEnabled
        && (RainIntensity > .001 || TrafficIntensity > 0 || Wipers)
        && ActualWidth > 1 && ActualHeight > 1
        && (_window is null || _window.WindowState != WindowState.Minimized);

    private void UpdateTimer()
    {
        if (CanAnimate)
        {
            if (!_timer.IsEnabled)
            {
                _lastTick = Stopwatch.GetTimestamp();
                _timer.Start();
            }
        }
        else StopTimer();
    }

    private void StopTimer()
    {
        _timer.Stop();
        _lastTick = 0;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _windscreen = null;
        UpdateTimer();
        InvalidateVisual();
    }

    private void OnTick(object? sender, EventArgs args)
    {
        if (!CanAnimate)
        {
            StopTimer();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (_lastTick == 0) _lastTick = now;
        double dt = Math.Clamp((now - _lastTick) / (double)Stopwatch.Frequency, 0, .10);
        _lastTick = now;
        if (dt <= 0) return;
        _clock += dt;

        if (Wipers)
        {
            double period = 4.7 - 2.45 * RainIntensity;
            _sweepTime = (_sweepTime + dt) % period;
            // Smooth round trip, followed by a quiet parked interval.
            double oldAngle = _wiperAngle;
            const double sweepDuration = 1.46;
            _sweeping = _sweepTime < sweepDuration;
            double phase = _sweeping ? _sweepTime / sweepDuration : 0;
            _wiperAngle = .075 + 1.235 * Math.Pow(Math.Sin(Math.PI * phase), 1.16);
            if (_sweeping && !SnowMode) ClearSweptDrops(oldAngle, _wiperAngle);
        }

        if (RainIntensity > .001 && SnowMode)
        {
            for (int i = 0; i < _flakes.Length; i++)
            {
                ref var flake = ref _flakes[i];
                // Far flakes drift more slowly; closer flakes cross the
                // windshield faster, with nonuniform gentle wind.
                flake.Y += flake.Fall * dt;
                flake.X += (flake.Drift + flake.Waver * Math.Sin(.84 * _clock + flake.Phase)) * dt;
                if (flake.Y > WindshieldBottom + .035 || flake.X < .025 || flake.X > .975)
                    flake = NewFlake(false);
            }
        }
        else if (RainIntensity > .001)
        {
            double flow = .52 + .74 * RainIntensity;
            for (var i = 0; i < _drops.Length; i++)
            {
                ref var RainDrop = ref _drops[i];
                RainDrop.DryFor = Math.Max(0, RainDrop.DryFor - dt);
                RainDrop.Y += RainDrop.Speed * flow * dt;
                RainDrop.X += (RainDrop.Drift + .0022 * Math.Sin(_clock * .42 + RainDrop.Phase)) * dt;
                if (RainDrop.Y > WindshieldBottom + .035 || RainDrop.X < .035 || RainDrop.X > .965)
                    RainDrop = NewDrop(false);
            }
        }

        for (var i = 0; i < _traffic.Length; i++)
        {
            ref var light = ref _traffic[i];
            if (!light.Active) continue;
            light.Age += dt;
            if (light.Age >= light.Duration) light.Active = false;
        }
        if (TrafficIntensity > 0 && _clock >= _nextTraffic)
        {
            // Distant lamps are deliberately infrequent, visual punctuations
            // rather than a procession of brightly drawn artificial cars.
            int free = Array.FindIndex(_traffic, t => !t.Active);
            if (free >= 0)
                _traffic[free] = new TrafficLight
                {
                    Active = true,
                    Oncoming = _random.NextDouble() > .52,
                    Age = 0,
                    Duration = 5.8 + _random.NextDouble() * 3.8,
                    Lateral = .91 + _random.NextDouble() * .22
                };
            // The default .5 reproduces the original occasional service.
            // Even at maximum, there are never more than two distant pairs.
            double spread = Math.Clamp(.5 / TrafficIntensity, .70, 12.0);
            _nextTraffic = _clock + (9.5 + _random.NextDouble() * 13.0) * spread;
        }
        InvalidateVisual();
    }

    private RainDrop NewDrop(bool initial)
    {
        var r = _random.NextDouble();
        bool runner = r < .24;
        return new RainDrop
        {
            X = .075 + _random.NextDouble() * .85,
            Y = initial ? .03 + _random.NextDouble() * (WindshieldBottom - .055) : -.055 + _random.NextDouble() * .055,
            Speed = runner ? .065 + _random.NextDouble() * .085 : .006 + _random.NextDouble() * .028,
            Drift = (_random.NextDouble() - .5) * (runner ? .011 : .004),
            Radius = .65 + Math.Pow(_random.NextDouble(), 2.1) * 1.7,
            Length = runner ? 5.4 + _random.NextDouble() * 12.8 : 1.2 + _random.NextDouble() * 3.1,
            Phase = _random.NextDouble() * Math.PI * 2,
            DryFor = 0,
            Runner = runner,
            Strength = .37 + _random.NextDouble() * .63
        };
    }

    private SnowFlake NewFlake(bool initial)
    {
        bool near = _snowRandom.NextDouble() < .24;
        return new SnowFlake
        {
            X = .075 + _snowRandom.NextDouble() * .85,
            Y = initial ? .03 + _snowRandom.NextDouble() * (WindshieldBottom - .055) : -.055 + _snowRandom.NextDouble() * .045,
            Fall = near ? .060 + _snowRandom.NextDouble() * .063 : .018 + _snowRandom.NextDouble() * .035,
            Drift = (_snowRandom.NextDouble() - .28) * (near ? .054 : .021),
            Waver = (near ? .014 : .0065) * (.5 + _snowRandom.NextDouble()),
            Radius = near ? .92 + _snowRandom.NextDouble() * 1.24 : .34 + _snowRandom.NextDouble() * .43,
            Phase = _snowRandom.NextDouble() * Math.PI * 2,
            Strength = .44 + _snowRandom.NextDouble() * .56,
            Near = near
        };
    }

    private void ClearSweptDrops(double oldAngle, double newAngle)
    {
        double low = Math.Min(oldAngle, newAngle) - .045;
        double high = Math.Max(oldAngle, newAngle) + .045;
        for (int i = 0; i < _drops.Length; i++)
        {
            ref var d = ref _drops[i];
            double x = (d.X - WiperPivotX) / WiperRadiusX;
            double y = (WiperPivotY - d.Y) / WiperRadiusY;
            double r = Math.Sqrt(x * x + y * y);
            if (r < .22 || r > 1.08) continue;
            double angle = Math.Atan2(y, x);
            if (angle >= low && angle <= high) d.DryFor = 1.16 + d.Strength * .57;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth, height = ActualHeight;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 1 || height <= 1) return;
        double scale = Math.Clamp(Math.Min(width / 1050, height / 680), .55, 1.80);

        // Only the upper windshield area is painted: the radio panel, dash
        // instrumentation and all lower buttons are left pixel-for-pixel intact.
        dc.PushClip(Windscreen(width, height));
        DrawTraffic(dc, width, height, scale);
        if (SnowMode) DrawSnow(dc, width, height, scale);
        else DrawDrops(dc, width, height, scale);
        if (Wipers) DrawWiper(dc, width, height, scale);
        dc.Pop();
    }

    private Geometry Windscreen(double width, double height)
    {
        if (_windscreen is not null && _clipSize.Width == width && _clipSize.Height == height)
            return _windscreen;
        double bottom = WindshieldBottom;
        double shoulderY = bottom - .112;
        double left = WindshieldLeftBottom;
        double leftShift = left - DefaultWindshieldLeftBottom;
        // A more intruding lower-left cockpit pillar gradually narrows
        // the lower section, rather than abruptly cutting at the bottom.
        double leftMid = Math.Clamp(.054 + leftShift * .35, .038, .30);
        double leftShoulder = Math.Clamp(.054 + leftShift * .68, .038, .38);
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(new Point(.105 * width, .027 * height), true, true);
            g.LineTo(new Point(.895 * width, .027 * height), true, false);
            g.LineTo(new Point(.946 * width, .22 * height), true, false);
            g.LineTo(new Point(.946 * width, shoulderY * height), true, false);
            g.LineTo(new Point(.885 * width, bottom * height), true, false);
            g.LineTo(new Point(left * width, bottom * height), true, false);
            g.LineTo(new Point(leftShoulder * width, shoulderY * height), true, false);
            g.LineTo(new Point(leftMid * width, .22 * height), true, false);
        }
        path.Freeze();
        _clipSize = new Size(width, height);
        return _windscreen = path;
    }

    private void DrawDrops(DrawingContext dc, double width, double height, double scale)
    {
        double intensity = RainIntensity;
        if (intensity <= .001) return;
        double count = ParticleCapacity * intensity;
        int n = Math.Min(ParticleCapacity, (int)Math.Ceiling(count));
        for (var i = 0; i < n; i++)
        {
            ref var d = ref _drops[i];
            if (d.Y < -.01 || d.Y > WindshieldBottom + .01) continue;
            double edgeFade = Math.Clamp(Math.Min(d.Y / .025, (WindshieldBottom - d.Y) / .025), 0, 1);
            double densityFade = Math.Clamp(count - i, 0, 1);
            double wiped = Math.Clamp(1 - d.DryFor / 1.35, .02, 1);
            double opacity = edgeFade * densityFade * wiped * d.Strength * (.53 + .40 * intensity);
            if (opacity < .015) continue;

            var p = new Point(d.X * width, d.Y * height);
            double r = d.Radius * scale;
            double tail = d.Length * scale;
            double slant = (d.Drift * 190 + .09 * Math.Sin(d.Phase + _clock * .32)) * scale;
            dc.PushOpacity(opacity);
            if (d.Runner)
            {
                // Dim convex tail immediately above the bead, with a much
                // thinner refracted highlight. Keep strokes near vertical.
                dc.DrawLine(PenOf(1, .95 * scale),
                    new Point(p.X + .5 * scale - slant, p.Y - tail),
                    new Point(p.X + .30 * scale, p.Y));
                dc.DrawLine(PenOf(0, .60 * scale),
                    new Point(p.X - slant, p.Y - tail * .84),
                    new Point(p.X, p.Y - r * .24));
            }
            dc.DrawEllipse(DropShade, null, new Point(p.X + .55 * scale, p.Y + .62 * scale),
                r * .76, r * 1.20);
            dc.DrawEllipse(DropBody, null, p, r * .77, r * 1.12);
            dc.DrawEllipse(DropCore, null, new Point(p.X + r * .12, p.Y + r * .40),
                r * .42, r * .29);
            // A small upper-left specular spot reads as a RainDrop, not snowfall.
            dc.DrawEllipse(DropSpecular, null, new Point(p.X - r * .30, p.Y - r * .43),
                Math.Max(.28 * scale, r * .24), Math.Max(.25 * scale, r * .31));
            if (r > 1.35 * scale)
                dc.DrawLine(PenOf(2, .40 * scale), new Point(p.X - r * .48, p.Y - r * .13),
                    new Point(p.X - r * .40, p.Y - r * .50));
            dc.Pop();
        }
    }

    private void DrawSnow(DrawingContext dc, double width, double height, double scale)
    {
        if (RainIntensity <= .001) return;
        double count = SnowCapacity * RainIntensity;
        int n = Math.Min(SnowCapacity, (int)Math.Ceiling(count));
        for (int i = 0; i < n; i++)
        {
            ref var f = ref _flakes[i];
            if (f.Y < -.01 || f.Y > WindshieldBottom + .01) continue;
            double edge = Math.Clamp(Math.Min(f.Y / .035, (WindshieldBottom - f.Y) / .04), 0, 1);
            double density = Math.Clamp(count - i, 0, 1);
            // Real flakes are irregular points and softly defocused near
            // specks, not opaque circles or long rainfall-style streaks.
            double flutter = .88 + .12 * Math.Sin(1.7 * _clock + f.Phase);
            double alpha = edge * density * f.Strength * flutter * (.55 + .31 * RainIntensity);
            if (alpha < .015) continue;
            var p = new Point(f.X * width, f.Y * height);
            double r = f.Radius * scale;
            double flatten = .74 + .26 * Math.Sin(.9 * _clock + f.Phase);
            dc.PushOpacity(alpha);
            if (f.Near)
            {
                dc.DrawEllipse(SnowSoft, null, p, r * 1.35, r * 1.50);
                dc.DrawEllipse(NearSnow, null, p, r * .50, r * .63 * flatten);
            }
            else
                dc.DrawEllipse(FarSnow, null, p, Math.Max(.28 * scale, r * .85), Math.Max(.30 * scale, r * flatten));
            dc.Pop();
        }
    }

    private void DrawTraffic(DrawingContext dc, double width, double height, double scale)
    {
        double intensity = TrafficIntensity;
        if (intensity <= 0) return;
        foreach (var light in _traffic)
        {
            if (!light.Active) continue;
            double t = Math.Clamp(light.Age / light.Duration, 0, 1);
            double fade = Math.Sin(Math.PI * t);
            if (fade <= 0) continue;
            // One oncoming pair on the left, or receding tail lamps on the
            // right. Increase the apparent separation toward the viewer.
            double depth = light.Oncoming ? .14 + .86 * t : .92 - .80 * t;
            double perspective = depth * depth;
            double direction = light.Oncoming ? -1 : 1;
            double x = (.50 + direction * (.021 + .112 * perspective) * light.Lateral) * width;
            // The distant pair must reach its closest visual point before
            // the dashboard. The original rain scene retains .570 exactly.
            double nearestY = Math.Min(.570, WindshieldBottom - .050);
            double y = (.365 + (nearestY - .365) * perspective) * height;
            double lampGap = (1.45 + 6.1 * perspective) * scale;
            double radius = (.63 + 1.62 * perspective) * scale;
            double smear = (3.0 + 5.5 * perspective) * scale;
            Brush glow = light.Oncoming ? WhiteGlow : RedGlow;
            Brush core = light.Oncoming ? WhiteCore : RedCore;
            dc.PushOpacity(fade * (.39 + .32 * depth) * (.77 + .46 * intensity));
            for (int i = -1; i <= 1; i += 2)
            {
                var p = new Point(x + i * lampGap * .5, y);
                dc.DrawEllipse(glow, null, p, radius * 2.9, radius * 1.59);
                double trailDirection = light.Oncoming ? -direction : direction;
                dc.DrawLine(PenOf(light.Oncoming ? 3 : 4, .44 * scale),
                    new Point(p.X + trailDirection * smear, p.Y - smear * .18),
                    p);
                dc.DrawEllipse(core, null, p, Math.Max(.45 * scale, radius * .62),
                    Math.Max(.33 * scale, radius * .45));
            }
            dc.Pop();
        }
    }

    private void DrawWiper(DrawingContext dc, double width, double height, double scale)
    {
        // The wiper geometry is in the same normalized frame as the windshield.
        // Keep the parked position almost below the lower clip edge.
        double angle = _wiperAngle;
        var pivot = new Point(WiperPivotX * width, WiperPivotY * height);
        double dx = Math.Cos(angle) * WiperRadiusX * width;
        double dy = -Math.Sin(angle) * WiperRadiusY * height;
        var arm = new Point(pivot.X + dx * .53, pivot.Y + dy * .53);
        var bladeA = new Point(pivot.X + dx * .31, pivot.Y + dy * .31);
        var bladeB = new Point(pivot.X + dx * .97, pivot.Y + dy * .97);
        dc.PushOpacity(_sweeping ? .92 : .66);
        dc.DrawLine(PenOf(7, 2.2 * scale), pivot, arm);
        dc.DrawLine(PenOf(5, 3.2 * scale), bladeA, bladeB);
        dc.DrawLine(PenOf(6, .75 * scale),
            new Point(bladeA.X - .35 * scale, bladeA.Y - .40 * scale),
            new Point(bladeB.X - .35 * scale, bladeB.Y - .40 * scale));
        dc.Pop();
    }

    private Pen PenOf(int tone, double width)
    {
        int bucket = Math.Clamp((int)Math.Round(width * 8), 1, 96);
        var key = (tone, bucket);
        if (_pens.TryGetValue(key, out var pen)) return pen;
        pen = new Pen(Ink[tone], bucket / 8d)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return _pens[key] = pen;
    }

    private static Brush BrushOf(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush Glow(byte r, byte g, byte b)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(95, r, g, b), 0),
            new(Color.FromArgb(41, r, g, b), .45),
            new(Color.FromArgb(0, r, g, b), 1)
        });
        brush.Freeze();
        return brush;
    }

    private struct RainDrop
    {
        public double X, Y, Speed, Drift, Radius, Length, Phase, DryFor, Strength;
        public bool Runner;
    }

    private struct SnowFlake
    {
        public double X, Y, Fall, Drift, Waver, Radius, Phase, Strength;
        public bool Near;
    }

    private struct TrafficLight
    {
        public bool Active, Oncoming;
        public double Age, Duration, Lateral;
    }
}


