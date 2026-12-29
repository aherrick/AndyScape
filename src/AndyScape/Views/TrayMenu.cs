using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;

namespace AndyScape.Views;

/// <summary>
/// The tray icon's right-click menu. A WinUI menu has to belong to a window, so there's one of a few pixels, which the menu
/// covers. The menu may be larger than its window, and Windows keeps it on the display.
/// </summary>
public sealed partial class TrayMenu : Window
{
    private const int Gap = 8;
    private const int Covered = 8;

    private readonly Border _mouse = new() { Width = 1, Height = 1, Margin = new(0, Covered, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    private MenuFlyout? _menu;

    public TrayMenu()
    {
        Content = new Grid { Children = { _mouse } };

        // Windows puts new icons among the hidden ones. Their panel stays open, and would cover the menu's last lines.
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;

        // With a border, Windows makes the window larger than asked, and it shows below the menu.
        presenter.SetBorderAndTitleBar(false, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        // The first time, the menu has to wait for its window.
        _mouse.Loaded += (_, _) => ShowMenu();
    }

    /// <summary>Opens a menu above a point on the taskbar, or beside it when the taskbar isn't at the bottom.</summary>
    public void Open(IEnumerable<MenuFlyoutItemBase> items, int x, int y)
    {
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        foreach (var item in items)
        {
            menu.Items.Add(item);
        }

        // It takes a moment to close, and the next one may be open by then. The window is null once the app is exiting.
        menu.Closed += (_, _) =>
        {
            if (menu == _menu)
            {
                AppWindow?.Hide();
            }
        };
        _menu = menu;

        var area = DisplayArea.GetFromPoint(new PointInt32(x, y), DisplayAreaFallback.Nearest).WorkArea;
        x = Math.Clamp(x, area.X + Gap, area.X + area.Width - Gap);
        y = Math.Clamp(y, area.Y + Gap, area.Y + area.Height - Gap);
        AppWindow.MoveAndResize(new RectInt32(x, y - Covered, 1, 1));
        AppWindow.Show();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (_mouse.IsLoaded)
        {
            ShowMenu();
        }
    }

    private void ShowMenu() => _menu?.ShowAt(_mouse, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
