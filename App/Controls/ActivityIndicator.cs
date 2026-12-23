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
/// <item><b>Shell</b> - the square counterpart of the working ring: a violet three-quarter square outline that runs
/// round, when only a background command is running.</item>
/// <item><b>Idle</b> - a still, hollow, muted ring (the session is waiting for its next prompt).</item>
/// <item><b>None</b> - collapsed, takes no room.</item>
/// </list>
///
/// <para><see cref="Need"/> overrides all of the above when the session needs the user: <b>Blocked</b> is a
/// pulsing amber disc with a "!", <b>Finished</b> an amber ring with a dot, <b>Failed</b> a rose disc with a cross.</para>
///
/// <para>State is carried three ways - shape (open arc, open square, closed ring), motion, and colour - plus the tooltip and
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

    /// <summary>Why the session needs the user, if it does.</summary>
    public static readonly DependencyProperty NeedProperty = DependencyProperty.Register(
        nameof(Need),
        typeof(AttentionKind),
        typeof(ActivityIndicator),
        new FrameworkPropertyMetadata(AttentionKind.None, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnStateChanged));

    private const double Size = 12.0;
    private const double Thickness = 1.8;

    // Theme.xaml's TealBrush, TextMutedBrush and OnAccentBrush, frozen once - same convention as EffortBarsControl.
    private static readonly Pen WorkingPen = MakePen(Color.FromRgb(0x7F, 0xC4, 0xF0), roundCaps: true);
    private static readonly Pen IdlePen = MakePen(Color.FromRgb(0x9C, 0xA8, 0xC0), roundCaps: false);
    private static readonly Pen OnAccentWorkingPen = MakePen(Color.FromRgb(0x0B, 0x10, 0x1B), roundCaps: true);
    private static readonly Pen OnAccentIdlePen = MakePen(Color.FromRgb(0x0B, 0x10, 0x1B), roundCaps: false);
    private static readonly Pen AttentionPen = MakePen(Color.FromRgb(0xF6, 0xE0, 0x8C), roundCaps: false);
    private static readonly Pen CrossPen = MakePen(Color.FromRgb(0x0B, 0x10, 0x1B), roundCaps: true);
    private static readonly Brush FailedBrush = MakePen(Color.FromRgb(0xF5, 0x80, 0x8F), roundCaps: false).Brush;
    private static readonly Brush ShellBrush = MakePen(Color.FromRgb(0xC9, 0xB6, 0xF2), roundCaps: true).Brush;
    private static readonly Geometry SquareGeometry = MakeSquare();

    private const double SquareSide = Size - Thickness;
    private const double SquareCorner = 2.0;

    // The square's outline, in multiples of the pen thickness, which is what a DashStyle counts in.
    private const double SquarePerimeter = (4 * (SquareSide - 2 * SquareCorner) + 2 * Math.PI * SquareCorner) / Thickness;
    private static readonly Geometry RingGeometry = MakeRing();
    private static readonly Geometry ArcGeometry = MakeArc();

    private readonly RotateTransform _rotation = new();

    // Per instance, not frozen: its offset is what moves the open square round.
    private readonly DashStyle _squareDash = new(new[] { SquarePerimeter * 0.7, SquarePerimeter * 0.3 }, 0);
    private bool _animating;
    private bool _pulsing;
    private bool _running;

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

    public AttentionKind Need
    {
        get => (AttentionKind)GetValue(NeedProperty);
        set => SetValue(NeedProperty, value);
    }

    // What is drawn as activity: nothing of it shows through a need.
    private SessionActivity Shown => Need == AttentionKind.None ? State : SessionActivity.None;

    private bool IsShowingNothing => State == SessionActivity.None && Need == AttentionKind.None;

    protected override Size MeasureOverride(Size availableSize) =>
        IsShowingNothing ? new Size(0, 0) : new Size(Size, Size);

    protected override void OnRender(DrawingContext drawingContext)
    {
        bool onAccent = AccentSurface.GetIsOn(this);
        if (Need != AttentionKind.None)
        {
            DrawNeed(drawingContext, onAccent);
            return;
        }

        switch (State)
        {
            case SessionActivity.Working:
                drawingContext.DrawGeometry(null, onAccent ? OnAccentWorkingPen : WorkingPen, ArcGeometry);
                break;
            case SessionActivity.Shell:
                var square = new Pen(onAccent ? CrossPen.Brush : ShellBrush, Thickness)
                {
                    DashStyle = _squareDash,
                    DashCap = PenLineCap.Round,
                };
                drawingContext.DrawGeometry(null, square, SquareGeometry);
                break;
            case SessionActivity.Idle:
                drawingContext.DrawGeometry(null, onAccent ? OnAccentIdlePen : IdlePen, RingGeometry);
                break;
        }
    }

    // On the accent-filled focused row amber would not show: the marks are drawn dark there.
    private void DrawNeed(DrawingContext drawingContext, bool onAccent)
    {
        var center = new Point(Size / 2.0, Size / 2.0);
        switch (Need)
        {
            case AttentionKind.Finished:
                var pen = onAccent ? OnAccentIdlePen : AttentionPen;
                drawingContext.DrawGeometry(null, pen, RingGeometry);
                drawingContext.DrawEllipse(pen.Brush, null, center, 2, 2);
                break;
            case AttentionKind.Blocked:
                drawingContext.DrawEllipse(onAccent ? CrossPen.Brush : AttentionPen.Brush, null, center, Size / 2.0, Size / 2.0);
                var mark = onAccent ? AttentionPen.Brush : CrossPen.Brush;
                drawingContext.DrawRoundedRectangle(mark, null, new Rect(5, 2.5, 2, 4.5), 1, 1);
                drawingContext.DrawEllipse(mark, null, new Point(6, 9), 1.1, 1.1);
                break;
            case AttentionKind.Failed:
                drawingContext.DrawEllipse(onAccent ? CrossPen.Brush : FailedBrush, null, center, Size / 2.0, Size / 2.0);
                var cross = onAccent ? MakePen(Color.FromRgb(0xF5, 0x80, 0x8F), roundCaps: true) : CrossPen;
                drawingContext.DrawLine(cross, new Point(4, 4), new Point(8, 8));
                drawingContext.DrawLine(cross, new Point(8, 4), new Point(4, 8));
                break;
        }
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var indicator = (ActivityIndicator)d;

        indicator.Visibility = indicator.IsShowingNothing ? Visibility.Collapsed : Visibility.Visible;
        indicator.UpdateText();
        indicator.UpdateAnimation();
    }

    private void UpdateText()
    {
        var state = Shown;
        string? need = Need switch
        {
            AttentionKind.Blocked => "Waiting for your answer",
            AttentionKind.Failed => "Stopped on an error",
            AttentionKind.Finished => "Finished, not yet viewed",
            _ => null,
        };
        ToolTip = need ?? state switch
        {
            SessionActivity.Working => "Working",
            SessionActivity.Shell => "A command is still running",
            SessionActivity.Idle => "Idle - waiting for your next prompt",
            _ => null,
        };
        AutomationProperties.SetName(this, need ?? state switch
        {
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
        bool shouldRun = Shown == SessionActivity.Shell && IsVisible && IsLoaded;
        if (shouldRun != _running)
        {
            _running = shouldRun;
            _squareDash.BeginAnimation(
                DashStyle.OffsetProperty,
                shouldRun
                    ? new DoubleAnimation(0, -SquarePerimeter, new Duration(TimeSpan.FromSeconds(1.4)))
                    {
                        BeginTime = TimeSpan.FromMilliseconds(-(Environment.TickCount64 % 1400)),
                        RepeatBehavior = RepeatBehavior.Forever,
                    }
                    : null);
        }

        bool shouldPulse = Need == AttentionKind.Blocked && IsVisible && IsLoaded;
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

        bool shouldAnimate = Shown == SessionActivity.Working && IsVisible && IsLoaded;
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

    private static Geometry MakeSquare()
    {
        var geometry = new RectangleGeometry(
            new Rect(Thickness / 2, Thickness / 2, SquareSide, SquareSide), SquareCorner, SquareCorner);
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
