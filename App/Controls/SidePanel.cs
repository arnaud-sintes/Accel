namespace Accel.App.Controls;

using System.Windows;
using System.Windows.Controls;

/// <summary>
/// One of the two side panels of the main window: collapsed, its column shrinks to a narrow rail that only offers to
/// bring it back, and the centre takes the room. It comes back at the width it had.
/// </summary>
public sealed class SidePanel
{
    public const double RailWidth = 36;

    private readonly ColumnDefinition _column;
    private readonly ColumnDefinition _splitterColumn;
    private readonly UIElement _panel;
    private readonly UIElement _rail;
    private readonly UIElement _splitter;
    private GridLength _width;
    private double _minWidth;
    private double _splitterWidth;

    public SidePanel(
        ColumnDefinition column, ColumnDefinition splitterColumn, UIElement panel, UIElement rail, UIElement splitter)
    {
        _column = column;
        _splitterColumn = splitterColumn;
        _panel = panel;
        _rail = rail;
        _splitter = splitter;
    }

    public bool IsCollapsed { get; private set; }

    public void SetCollapsed(bool collapsed)
    {
        if (collapsed == IsCollapsed)
        {
            return;
        }

        IsCollapsed = collapsed;
        if (collapsed)
        {
            _width = _column.Width;
            _minWidth = _column.MinWidth;
            _splitterWidth = _splitterColumn.Width.Value;
            _column.MinWidth = 0;
            _column.Width = new GridLength(RailWidth);
            _splitterColumn.Width = new GridLength(0);
        }
        else
        {
            _column.Width = _width;
            _column.MinWidth = _minWidth;
            _splitterColumn.Width = new GridLength(_splitterWidth);
        }

        _panel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        _splitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        _rail.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
    }
}
