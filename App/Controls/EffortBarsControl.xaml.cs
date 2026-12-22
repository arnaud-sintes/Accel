namespace Accel.App.Controls;

using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Accel.Metrics;

/// <summary>
/// The effort badge: <see cref="Level"/> (straight from <see cref="EffortBarLevel.Resolve(string?)"/>, 0 for
/// unknown) drawn as rising signal bars - see EffortBarsControl.xaml's comment.
/// </summary>
public partial class EffortBarsControl : UserControl
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level),
        typeof(int),
        typeof(EffortBarsControl),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender, OnLevelChanged));

    /// <summary>One bar per tier of the ladder Claude Code offers (low to max).</summary>
    private const int BarCount = 5;

    private const double BarWidth = 2;
    private const double BarGap = 1;
    private const double ShortestBar = 4;
    private const double HeightStep = 2;

    // Theme.xaml's TextPrimaryBrush, StrokeStrongBrush and SignalVioletBrush - then OnAccentBrush and
    // AccentPressedBrush for a badge sitting on the accent - frozen once (same convention as ActivityIndicator).
    private static readonly SolidColorBrush LitBrush = Freeze(Color.FromRgb(0xEF, 0xF2, 0xF8));
    private static readonly SolidColorBrush DimBrush = Freeze(Color.FromRgb(0x66, 0x76, 0x9A));
    private static readonly SolidColorBrush UltraBrush = Freeze(Color.FromRgb(0xC3, 0xB5, 0xF5));
    private static readonly SolidColorBrush OnAccentLitBrush = Freeze(Color.FromRgb(0x0B, 0x10, 0x1B));
    private static readonly SolidColorBrush OnAccentDimBrush = Freeze(Color.FromRgb(0xC2, 0x86, 0x5F));

    private int _level;

    public EffortBarsControl()
    {
        InitializeComponent();
        for (int i = 0; i < BarCount; i++)
        {
            var bar = new Rectangle { Width = BarWidth };
            Canvas.SetLeft(bar, i * (BarWidth + BarGap));
            Canvas.SetBottom(bar, 0);
            Bars.Children.Add(bar);
        }

        ApplyLevel(0);
    }

    public int Level
    {
        get => (int)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    private static void OnLevelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EffortBarsControl control)
        {
            control.ApplyLevel((int)e.NewValue);
        }
    }

    /// <summary>Redraws in the colours of the surface the badge now sits on (see <see cref="AccentSurface"/>).</summary>
    internal void Repaint() => ApplyLevel(_level);

    private void ApplyLevel(int level)
    {
        _level = level;
        bool onAccent = AccentSurface.GetIsOn(this);
        int clamped = Math.Clamp(level, 0, EffortBarLevel.MaxBars);
        bool beyondTheLadder = clamped > BarCount;

        for (int i = 0; i < BarCount; i++)
        {
            var bar = (Rectangle)Bars.Children[i];
            bar.Height = beyondTheLadder ? Bars.Height : ShortestBar + i * HeightStep;
            bar.Fill = onAccent
                ? (beyondTheLadder || i < clamped ? OnAccentLitBrush : OnAccentDimBrush)
                : beyondTheLadder ? UltraBrush : i < clamped ? LitBrush : DimBrush;
        }

        AutomationProperties.SetName(this, clamped == 0
            ? "Effort level unknown"
            : $"Effort level {clamped} of {EffortBarLevel.MaxBars}");
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
