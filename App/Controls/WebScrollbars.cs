namespace Accel.App.Controls;

/// <summary>
/// Scrollbars of the web views, drawn like Theme.xaml's own: no track or arrows, a thin muted thumb that
/// brightens under the pointer and turns apricot while dragged.
/// </summary>
internal static class WebScrollbars
{
    /// <summary>Windows' overlay scrollbars ignore the style below, so they are switched off.</summary>
    public const string BrowserArguments =
        "--disable-features=OverlayScrollbar,OverlayScrollbarWinStyle,OverlayScrollbarWinStyleAnimation";

    public const string Css =
        "::-webkit-scrollbar{width:10px;height:10px;background:transparent}"
        + "::-webkit-scrollbar-thumb{background:rgba(156,168,192,.35);border:2px solid transparent;"
        + "background-clip:padding-box;border-radius:6px;min-height:28px;min-width:28px}"
        + "::-webkit-scrollbar-thumb:hover{background-color:rgba(156,168,192,.7)}"
        + "::-webkit-scrollbar-thumb:active{background-color:rgba(245,184,143,.9)}"
        + "::-webkit-scrollbar-corner{background:transparent}";

    /// <summary>Adds <see cref="Css"/> to a page someone else wrote. It goes in first, so that a page which
    /// styles its own scrollbars keeps them.</summary>
    public static string InjectionScript =>
        "(()=>{const add=()=>{const s=document.createElement('style');s.textContent='" + Css + "';"
        + "const r=document.head||document.documentElement;r.insertBefore(s,r.firstChild);};"
        + "if(document.head)add();else addEventListener('DOMContentLoaded',add);})();";
}
