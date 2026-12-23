namespace Accel.App.Controls;

using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Accel.Metrics;

/// <summary>
/// The small working / shell / idle badge shown on a session row in panel A, and on its tab in panel C while
/// something runs.
///
/// <list type="bullet">
/// <item><b>Working</b> - a sky-blue three-quarter ring that turns.</item>
/// <item><b>Shell</b> - a violet <c>&gt;_</c> prompt that pulses: only a background command is running.</item>
/// <item><b>Idle</b> - a still, hollow, muted ring (the session is waiting for its next prompt).</item>
/// <item><b>None</b> - collapsed, takes no room.</item>
/// </list>
///
/// <para>State is carried three ways - shape (open arc vs closed ring), motion, and colour - plus the tooltip and
/// automation name, so it is never colour-only. The turning is a single <see cref="RotateTransform"/> animation
/// that only runs while the element is actually visible and loaded (a tree row that is scrolled away or a hidden
/// panel costs nothing). It turns even when Windows' "Animation effects" are off: the motion is what says the
/// session is busy, and it is 12 pixels wide.</para>
///
/// <para>Self-drawing (<see cref="OnRender"/>) rather than a template, like <see cref="EffortBarsControl"/>: a row
/// is created for every session on every rebuild, so each one stays as cheap as a single visual.</para>
/// </summary>
public sealed class ActivityIndicator : FrameworkElement
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State),
        typeof(SessionActivity),
        typeof(ActivityIndicator),
        new FrameworkPropertyMetadata(SessionActivity.None, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnStateChanged));

    /// <summary>Turns the idle ring amber with a dot in it: a session is waiting for the user.</summary>
    public static readonly DependencyProperty AttentionProperty = DependencyProperty.Register(
        nameof(Attention),
        typeof(bool),
        typeof(ActivityIndicator),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ActivityIndicator)d).UpdateText()));

    private const double Size = 12.0;
    private const double Thickness = 1.8;

    // Theme.xaml's TealBrush, TextMutedBrush and OnAccentBrush, frozen once - same convention as EffortBarsControl.
    private static readonly Pen WorkingPen = MakePen(Color.FromRgb(0x7F, 0xC4, 0xF0), roundCaps: true);
    private static readonly Pen IdlePen = MakePen(Color.FromRgb(0x9C, 0xA8, 0xC0), roundCaps: false);
    private static readonly Pen OnAccentWorkingPen = MakePen(Color.FromRgb(0x0B, 0x10, 0x1B), roundCaps: true);
    private static readonly Pen OnAccentIdlePen = MakePen(Color.FromRgb(0x0B, 0x10, 0x1B), roundCaps: false);
    private static readonly Pen AttentionPen = MakePen(Color.FromRgb(0xF6, 0xE0, 0x8C), roundCaps: false);
    private static readonly Pen ShellPen = MakePen(Color.FromRgb(0xC9, 0xB6, 0xF2), roundCaps: true);
    private static readonly Pen OnAccentShellPen = MakePen(Color.FromRgb(0x0B, 0x10, 0x1B), roundCaps: true);
    private static readonly Geometry PromptGeometry = MakePrompt();
    private static readonly Geometry RingGeometry = MakeRing();
    private static readonly Geometry ArcGeometry = MakeArc();

    private readonly RotateTransform _rotation = new();
    private bool _animating;
    private bool _pulsing;

    public ActivityIndicator()
    {
        // No fixed Width/Height: an explicit size would override MeasureOverride and make a "none" indicator
        // reserve room. The default state is None, so it starts collapsed (OnStateChanged never runs for it).
        Visibility = Visibility.Collapsed;
        VerticalAlignment = VerticalAlignment.Center;
        SnapsToDevicePixels = false;
        IsHitTestVisible = true; // so the tooltip works
        RenderTransform = _rotation;
        RenderTransformOrigin = new Point(0.5, 0.5);

        IsVisibleChanged += (_, _) => UpdateAnimation();
        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => UpdateAnimation();
    }

    public SessionActivity State
    {
        get => (SessionActivity)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public bool Attention
    {
        get => (bool)GetValue(AttentionProperty);
        set => SetValue(AttentionProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        State == SessionActivity.None ? new Size(0, 0) : new Size(Size, Size);

    protected override void OnRender(DrawingContext drawingContext)
    {
        bool onAccent = AccentSurface.GetIsOn(this);
        switch (State)
        {
            case SessionActivity.Working:
                drawingContext.DrawGeometry(null, onAccent ? OnAccentWorkingPen : WorkingPen, ArcGeometry);
                break;
            case SessionActivity.Shell:
                drawingContext.DrawGeometry(null, onAccent ? OnAccentShellPen : ShellPen, PromptGeometry);
                break;
            case SessionActivity.Idle when Attention:
                drawingContext.DrawGeometry(null, AttentionPen, RingGeometry);
                drawingContext.DrawEllipse(AttentionPen.Brush, null, new Point(Size / 2.0, Size / 2.0), 2, 2);
                break;
            case SessionActivity.Idle:
                drawingContext.DrawGeometry(null, onAccent ? OnAccentIdlePen : IdlePen, RingGeometry);
                break;
        }
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var indicator = (ActivityIndicator)d;
        var state = (SessionActivity)e.NewValue;

        indicator.Visibility = state == SessionActivity.None ? Visibility.Collapsed : Visibility.Visible;
        indicator.UpdateText();
        indicator.UpdateAnimation();
    }

    private void UpdateText()
    {
        var state = State;
        ToolTip = state switch
        {
            SessionActivity.Idle when Attention => "A session is waiting for you",
            SessionActivity.Working => "Working",
            SessionActivity.Shell => "A command is still running",
            SessionActivity.Idle => "Idle - waiting for your next prompt",
            _ => null,
        };
        AutomationProperties.SetName(this, state switch
        {
            SessionActivity.Idle when Attention => "Waiting for you",
            SessionActivity.Working => "Working",
            SessionActivity.Shell => "Running a command",
            SessionActivity.Idle => "Idle",
            _ => string.Empty,
        });
    }

    /// <summary>Runs the turning only while it can be seen and is wanted; stops it (and releases the clock)
    /// otherwise.</summary>
    private void UpdateAnimation()
    {
        bool shouldPulse = State == SessionActivity.Shell && IsVisible && IsLoaded;
        if (shouldPulse != _pulsing)
        {
            _pulsing = shouldPulse;
            BeginAnimation(
                OpacityProperty,
                shouldPulse
                    ? new DoubleAnimation(1, 0.35, new Duration(TimeSpan.FromSeconds(0.8)))
                    {
                        BeginTime = TimeSpan.FromMilliseconds(-(Environment.TickCount64 % 1600)),
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                    }
                    : null);
        }

        bool shouldAnimate = State == SessionActivity.Working && IsVisible && IsLoaded;
        if (shouldAnimate == _animating)
        {
            return;
        }

        _animating = shouldAnimate;
        if (shouldAnimate)
        {
            // Started "in the past" by the clock's own phase: panel A recreates its rows on a change, and a new
            // indicator must carry on turning where the old one was instead of jumping back to 12 o'clock.
            _rotation.BeginAnimation(
                RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(1.0)))
                {
                    BeginTime = TimeSpan.FromMilliseconds(-(Environment.TickCount64 % 1000)),
                    RepeatBehavior = RepeatBehavior.Forever,
                });
        }
        else
        {
            _rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            _rotation.Angle = 0;
        }
    }

    private static Pen MakePen(Color color, bool roundCaps)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, Thickness);
        if (roundCaps)
        {
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
        }

        pen.Freeze();
        return pen;
    }

    /// <summary>The <c>&gt;_</c> of a shell prompt.</summary>
    private static Geometry MakePrompt()
    {
        var geometry = Geometry.Parse("M 1.5,2.5 L 5,6 L 1.5,9.5 M 6.5,10 L 11,10");
        geometry.Freeze();
        return geometry;
    }

    private static Geometry MakeRing()
    {
        double r = (Size - Thickness) / 2.0;
        var geometry = new EllipseGeometry(new Point(Size / 2.0, Size / 2.0), r, r);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>A 270-degree arc starting at 12 o'clock, going clockwise.</summary>
    private static Geometry MakeArc()
    {
        double r = (Size - Thickness) / 2.0;
        var center = new Point(Size / 2.0, Size / 2.0);
        var start = new Point(center.X, center.Y - r);
        var end = new Point(center.X - r, center.Y); // 9 o'clock: 270 degrees clockwise from 12

        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, isLargeArc: true, SweepDirection.Clockwise, isStroked: true));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }
}
