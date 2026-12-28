using System.Runtime.InteropServices;
using AndyScape.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace AndyScape.Views;

/// <summary>What a click on the tray icon shows: the photo and its story, by the clock. It goes away on a click elsewhere.</summary>
public sealed partial class FlyoutWindow : Window
{
    private const int Margin = 12;
    private const int SameClick = 300;

    private readonly Action _showWindow;
    private readonly Action _quit;
    private long _hiddenAt;

    public FlyoutWindow(RotationViewModel rotation, Action showWindow, Action quit)
    {
        Rotation = rotation;
        _showWindow = showWindow;
        _quit = quit;
        InitializeComponent();
        AppWindow.SetPresenter(OverlappedPresenter.CreateForContextMenu());
        AppWindow.IsShownInSwitchers = false;
        var round = 2;
        _ = DwmSetWindowAttribute(Handle, 33, round, sizeof(int)); // corner preference
        Activated += OnActivated;
    }

    public RotationViewModel Rotation { get; }

    private nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public void Toggle()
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

    public GridLength SecondColumn(bool isUsed) => isUsed ? new(1, GridUnitType.Star) : new(0);

    /// <summary>By the clock: the bottom right, unless the taskbar is at the top or on the left.</summary>
    private void Place(double contentHeight)
    {
        var scale = GetDpiForWindow(Handle) / 96.0;
        var display = DisplayArea.Primary;
        var area = display.WorkArea;
        var margin = (int)(Margin * scale);
        var width = (int)Math.Ceiling(Panel.Width * scale);
        var height = Math.Min((int)Math.Ceiling(contentHeight * scale), area.Height - (2 * margin));
        var x = area.X > display.OuterBounds.X ? area.X + margin : area.X + area.Width - width - margin;
        var y = area.Y > display.OuterBounds.Y ? area.Y + margin : area.Y + area.Height - height - margin;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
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

    private void OnBackgroundSettings(object sender, RoutedEventArgs e) => Work.OpenBackgroundSettings();

    private void OnExit(object sender, RoutedEventArgs e) => _quit();

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
