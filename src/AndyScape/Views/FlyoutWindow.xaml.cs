using System.Drawing;
using System.Runtime.InteropServices;
using AndyScape.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace AndyScape.Views;

/// <summary>What a click on the tray icon shows: the photo and its story, by the clock. It goes away on a click elsewhere.</summary>
public sealed partial class FlyoutWindow : Window
{
    private const int Margin = 12;
    private const int TaskbarHeight = 48;
    private const int IconSize = 16;
    private const int SameClick = 300;

    private readonly Action _showWindow;
    private readonly Action _showHistory;
    private readonly Action _quit;
    private readonly DispatcherQueueTimer _doubleClick;
    private Point _icon;
    private long _hiddenAt;

    public FlyoutWindow(RotationViewModel rotation, Action showWindow, Action showHistory, Action quit)
    {
        Rotation = rotation;
        _showWindow = showWindow;
        _showHistory = showHistory;
        _quit = quit;
        InitializeComponent();

        // Some windows are always in front, such as a video that keeps playing in the corner.
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        try
        {
            AppWindow.IsShownInSwitchers = false;
        }
        catch (NotImplementedException)
        {
            // Another program took the place of Windows' taskbar, so there's none to keep it out of.
        }

        var round = 2;
        _ = DwmSetWindowAttribute(Handle, 33, round, sizeof(int)); // corner preference
        Activated += OnActivated;

        _doubleClick = DispatcherQueue.CreateTimer();
        _doubleClick.Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime());
        _doubleClick.IsRepeating = false;
        _doubleClick.Tick += (_, _) => Cover.Visibility = Visibility.Collapsed;
    }

    public RotationViewModel Rotation { get; }

    private nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public void Toggle(Point icon)
    {
        // Clicking the tray icon takes the focus away first, which already hid the flyout. That same click shouldn't reopen it.
        if (AppWindow.IsVisible || Environment.TickCount64 - _hiddenAt < SameClick)
        {
            Hide();
            return;
        }

        Rotation.Show();
        Bindings.Update();
        Panel.Measure(new(Panel.Width, double.PositiveInfinity));
        Place(Panel.DesiredSize.Height);
        _icon = icon;
        Cover.Visibility = Visibility.Visible;
        _doubleClick.Start();
        AppWindow.Show();
        Activate();
        SetForegroundWindow(Handle);
    }

    public void Hide()
    {
        // Null once the app is exiting.
        if (AppWindow?.IsVisible == true)
        {
            _hiddenAt = Environment.TickCount64;
            AppWindow.Hide();
            Rotation.Hide();
        }
    }

    /// <summary>A button on its own takes the whole width.</summary>
    public int FirstSpan(bool hasSecond) => hasSecond ? 1 : 2;

    /// <summary>By the clock: the bottom right, unless the taskbar is at the top or on the left.</summary>
    private void Place(double contentHeight)
    {
        // The display's scale rather than the window's: while it's hidden, a window may not hear of a new one.
        var display = DisplayArea.Primary;
        _ = GetDpiForMonitor(Win32Interop.GetMonitorFromDisplayId(display.DisplayId), 0, out var dpi, out _);
        var scale = dpi / 96.0;
        var area = display.WorkArea;
        if (area == display.OuterBounds)
        {
            // The taskbar hides itself. Its place stays free, though: it's still there after a click on the icon.
            area.Height -= (int)(TaskbarHeight * scale);
        }

        // Windows counts the thin line around the window as part of it. Without that, the panel wouldn't quite fit, and it would
        // scroll by a pixel or two.
        var line = AppWindow.Size.Width - AppWindow.ClientSize.Width;
        var margin = (int)(Margin * scale);
        var width = (int)Math.Ceiling(Panel.Width * scale) + line;
        var height = Math.Min((int)Math.Ceiling(contentHeight * scale) + line, area.Height - (2 * margin));
        var x = area.X > display.OuterBounds.X ? area.X + margin : area.X + area.Width - width - margin;
        var y = area.Y > display.OuterBounds.Y ? area.Y + margin : area.Y + area.Height - height - margin;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    /// <summary>
    /// The hidden icons are right where this opens, so the second half of a double-click on one lands here. It's for the icon,
    /// not for the button that's now in its place.
    /// </summary>
    private void OnCover(object sender, PointerRoutedEventArgs e)
    {
        // What comes first may still have the pointer's place from the last time this was open, so Windows is asked instead.
        _ = GetCursorPos(out var pointer);
        if (Math.Max(Math.Abs(pointer.X - _icon.X), Math.Abs(pointer.Y - _icon.Y)) > IconSize * Cover.XamlRoot.RasterizationScale)
        {
            Cover.Visibility = Visibility.Collapsed;
        }
        else if (e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            _showWindow();
        }
    }

    private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e) => Place(e.NewSize.Height);

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            Hide();
        }
    }

    private void OnEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Hide();
    }

    private void OnOpen(object sender, RoutedEventArgs e) => _showWindow();

    private void OnHistory(object sender, RoutedEventArgs e) => _showHistory();

    private void OnBackgroundSettings(object sender, RoutedEventArgs e) => Work.OpenBackgroundSettings();

    private void OnExit(object sender, RoutedEventArgs e) => _quit();

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);

    [LibraryImport("user32.dll")]
    private static partial int GetCursorPos(out Pointer pointer);

    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    private record struct Pointer(int X, int Y);
}
