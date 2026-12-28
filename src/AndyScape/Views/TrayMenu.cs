using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;

namespace AndyScape.Views;

/// <summary>
/// The tray icon's right-click menu. A WinUI menu has to belong to a window, so there's one of a single pixel at the mouse.
/// The menu may be larger than that, and Windows keeps it on the display.
/// </summary>
public sealed partial class TrayMenu : Window
{
    private const int Gap = 8;

    private readonly MenuFlyout _menu;
    private readonly Grid _pixel = new();

    public TrayMenu(MenuFlyout menu)
    {
        _menu = menu;
        _menu.ShouldConstrainToRootBounds = false;
        _menu.Closed += (_, _) => AppWindow?.Hide(); // null once the app is exiting
        Content = _pixel;
        AppWindow.SetPresenter(OverlappedPresenter.CreateForContextMenu());
        AppWindow.IsShownInSwitchers = false;

        // The first time, the menu has to wait for its window.
        _pixel.Loaded += (_, _) => ShowMenu();
    }

    /// <summary>Opens the menu above a point on the taskbar, or beside it when the taskbar isn't at the bottom.</summary>
    public void Open(int x, int y)
    {
        var area = DisplayArea.GetFromPoint(new PointInt32(x, y), DisplayAreaFallback.Nearest).WorkArea;
        x = Math.Clamp(x, area.X + Gap, area.X + area.Width - Gap);
        y = Math.Clamp(y, area.Y + Gap, area.Y + area.Height - Gap);
        AppWindow.MoveAndResize(new RectInt32(x, y, 1, 1));
        AppWindow.Show();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (_pixel.IsLoaded)
        {
            ShowMenu();
        }
    }

    private void ShowMenu() => _menu.ShowAt(_pixel, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
