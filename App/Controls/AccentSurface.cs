namespace Accel.App.Controls;

using System.Windows;

/// <summary>
/// Marks the places painted with the solid accent: the focused session's row, the open tab, the focused graph card.
///
/// <para><see cref="IsOnProperty"/> is inherited down the element tree, so whatever sits on such a surface (text,
/// model badge, <see cref="EffortBarsControl"/>, <see cref="ActivityIndicator"/>) can switch to the dark
/// on-accent colour without knowing which surface it is on. Styles react with a plain property trigger; the two
/// self-drawn controls read it directly.</para>
///
/// <para><see cref="HighlightProperty"/> is not inherited: a row sets it on its own container to ask the theme's
/// template for the accent fill. Inheriting it would light up every child row of a tree item.</para>
/// </summary>
public static class AccentSurface
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn",
        typeof(bool),
        typeof(AccentSurface),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender, OnIsOnChanged));

    public static readonly DependencyProperty HighlightProperty = DependencyProperty.RegisterAttached(
        "Highlight",
        typeof(bool),
        typeof(AccentSurface),
        new FrameworkPropertyMetadata(false));

    public static bool GetIsOn(DependencyObject element) => (bool)element.GetValue(IsOnProperty);

    public static void SetIsOn(DependencyObject element, bool value) => element.SetValue(IsOnProperty, value);

    public static bool GetHighlight(DependencyObject element) => (bool)element.GetValue(HighlightProperty);

    public static void SetHighlight(DependencyObject element, bool value) => element.SetValue(HighlightProperty, value);

    private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // EffortBarsControl paints child rectangles rather than overriding OnRender, so it has to be told.
        if (d is EffortBarsControl bars)
        {
            bars.Repaint();
        }
    }
}
