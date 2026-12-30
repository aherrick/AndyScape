using System.Runtime.InteropServices;
using AndyScape.Services;
using AndyScape.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace AndyScape.Views;

/// <summary>The one window: the photo, the mix and the settings. Closing it hides it, and AndyScape goes on in the tray.</summary>
public sealed partial class MainWindow : Window
{
    private const int StartWidth = 700;

    // The title bar, the line that Windows draws above it, and room for what gets rounded.
    private const int BarHeight = 32 + 1 + Rounding;
    private const int Rounding = 2;

    private readonly Func<SourcesViewModel> _openSources;
    private readonly Func<HistoryViewModel> _openHistory;
    private Action? _closePage;

    // What the window got from here, in pixels, and the scale of the display at that time.
    private SizeInt32 _ownSize;
    private double _ownScale;

    public MainWindow(RotationViewModel rotation, SettingsViewModel settings, Updates updates, Func<SourcesViewModel> openSources, Func<HistoryViewModel> openHistory)
    {
        Rotation = rotation;
        Settings = settings;
        Updates = updates;
        _openSources = openSources;
        _openHistory = openHistory;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "andyscape.ico"));

        var page = (FrameworkElement)Content;
        page.ActualThemeChanged += (_, _) => ColorButtons(page.ActualTheme == ElementTheme.Dark);
        ColorButtons(page.ActualTheme == ElementTheme.Dark);
        AppWindow.Closing += OnClosing;

        // Without its content, there's nothing to measure yet.
        Bindings.Update();
        Fit();
    }

    public RotationViewModel Rotation { get; }

    public SettingsViewModel Settings { get; }

    public Updates Updates { get; }

    private nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private double Scale => GetDpiForWindow(Handle) / 96.0;

    /// <summary>What Windows counts as part of the window, though nobody sees it.</summary>
    private SizeInt32 Border => new(AppWindow.Size.Width - AppWindow.ClientSize.Width, AppWindow.Size.Height - AppWindow.ClientSize.Height);

    private double HeightWithoutPhoto => HomePanel.DesiredSize.Height - Photo.DesiredSize.Height;

    /// <summary>Brings the window to the front.</summary>
    public void Open()
    {
        Rotation.Show();
        Settings.Refresh();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        AppWindow.Show();

        // Not before: if the display's scale changed while the window was closed, Windows only says so now.
        Fit();
        Activate();
        SetForegroundWindow(Handle);
    }

    public void ShowSources()
    {
        // If they're there already, someone may be adding one.
        if (Page.Content is not SourcesView)
        {
            var view = new SourcesView(_openSources());
            ShowPage(view, SourcesLink, view.Close);
        }
    }

    public void ShowHistory()
    {
        if (Page.Content is not HistoryView)
        {
            var history = _openHistory();
            ShowPage(new HistoryView(history), HistoryButton, history.Close);
        }
    }

    /// <summary>
    /// Keeps the title bar's buttons readable when Windows turns dark or light while AndyScape is running. PreferredTheme would
    /// do that too, but on another thread, and sometimes that ends AndyScape: with every photo, if Windows takes its accent
    /// color from the background (Windows App SDK 2.7.2).
    /// </summary>
    private void ColorButtons(bool isDark)
    {
        var ink = isDark ? byte.MaxValue : byte.MinValue;
        var bar = AppWindow.TitleBar;
        bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Color.FromArgb(255, ink, ink, ink);

        // While another window is in front. Only the backgrounds can be see-through.
        var gray = (byte)(isDark ? 113 : 155);
        bar.ButtonInactiveForegroundColor = Color.FromArgb(255, gray, gray, gray);
        bar.ButtonHoverBackgroundColor = Color.FromArgb(15, ink, ink, ink);
        bar.ButtonPressedBackgroundColor = Color.FromArgb(10, ink, ink, ink);
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        AppWindow.Hide();
        Rotation.Hide();
        ClosePage();
    }

    private void OnPhotoSources(object sender, RoutedEventArgs e) => ShowSources();

    private void OnHistory(object sender, RoutedEventArgs e) => ShowHistory();

    /// <summary>Puts another page in place of the main one, until the user goes back.</summary>
    /// <param name="view">The page.</param>
    /// <param name="from">What leads to it. It gets the focus again.</param>
    /// <param name="close">What the page needs to do when it goes away.</param>
    private void ShowPage(UserControl view, Control from, Action close)
    {
        ClosePage();
        view.Loaded += (_, _) => view.Focus(FocusState.Programmatic);
        Page.Content = view;
        Home.Visibility = Visibility.Collapsed;
        AppTitleBar.IsBackButtonVisible = true;
        _closePage = () =>
        {
            close();
            Settings.Refresh();
            Page.Content = null;
            Home.Visibility = Visibility.Visible;
            AppTitleBar.IsBackButtonVisible = false;
            from.Focus(FocusState.Programmatic);
        };
    }

    private void ClosePage()
    {
        _closePage?.Invoke();
        _closePage = null;
    }

    private void OnBack(TitleBar sender, object args) => ClosePage();

    /// <summary>
    /// Alt+Left leads back too, unless there's a dialog or a menu on top of the page. As an accelerator it wouldn't in the photo
    /// history, where the list takes the arrow keys first.
    /// </summary>
    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_closePage is not null && e is { Key: VirtualKey.Left, KeyStatus.IsMenuKeyDown: true }
            && VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).All(p => p.Child is ToolTip))
        {
            e.Handled = true;
            ClosePage();
        }
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        // One dialog at a time.
        AddFolderButton.IsEnabled = false;
        var folder = await new FolderPicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.PicturesLibrary }.PickSingleFolderAsync();
        AddFolderButton.IsEnabled = true;
        if (folder is not null)
        {
            Settings.AddFolder(folder.Path);
        }
    }

    private void OnBackgroundSettings(object sender, RoutedEventArgs e) => Work.OpenBackgroundSettings();

    private void OnHomeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // In a narrow window, the symbols have to do.
        SecondLabel.Visibility = HistoryLabel.Visibility = e.NewSize.Width < 580 ? Visibility.Collapsed : Visibility.Visible;
        FitPhoto();
    }

    // Not at once: when the display's scale changes, the window itself is only about to follow.
    private void OnHomePanelSizeChanged(object sender, SizeChangedEventArgs e) => DispatcherQueue.TryEnqueue(Fit);

    private void Fit()
    {
        FitWindow();
        FitPhoto();
    }

    /// <summary>
    /// Keeps the window as tall as the main page, which grows with every folder and with more categories. At first it's in the
    /// middle of the display. Once the user has given it another size, that one stays.
    /// </summary>
    private void FitWindow()
    {
        // There's no window anymore once the app is exiting.
        if (AppWindow is not { Presenter: OverlappedPresenter { State: OverlappedPresenterState.Restored } presenter, ClientSize: var size })
        {
            return;
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var isNew = _ownScale == 0;
        var isOwn = isNew || HasOwnSize(size, presenter, area);
        presenter.PreferredMinimumWidth = Math.Min((int)(480 * Scale), area.Width);
        presenter.PreferredMinimumHeight = Math.Min((int)(400 * Scale), area.Height);
        if (!isOwn)
        {
            return;
        }

        var width = Math.Min((int)(StartWidth * Scale), area.Width);
        HomePanel.Measure(new(width / Scale, double.PositiveInfinity));
        var height = Math.Min((int)Math.Ceiling((BarHeight + HeightWithoutPhoto + Photo.MaxHeight) * Scale), area.Height);
        if (Scale == _ownScale && width == _ownSize.Width && Math.Abs(height - _ownSize.Height) <= Rounding * Scale)
        {
            return;
        }

        _ownSize = new(width, height);
        _ownScale = Scale;
        var x = isNew ? area.X + ((area.Width - width - Border.Width) / 2) : AppWindow.Position.X;
        var y = isNew ? area.Y + ((area.Height - height) / 2) : Math.Min(AppWindow.Position.Y, area.Y + area.Height - height);
        AppWindow.MoveAndResize(new RectInt32(x, y, width + Border.Width, height + Border.Height));
    }

    /// <summary>Whether it's still the size the window got from here, or what Windows made of that for another display.</summary>
    private bool HasOwnSize(SizeInt32 size, OverlappedPresenter presenter, RectInt32 area)
    {
        return IsOwn(size.Width, _ownSize.Width, (presenter.PreferredMinimumWidth ?? 0) - Border.Width, area.Width)
            && IsOwn(size.Height, _ownSize.Height, (presenter.PreferredMinimumHeight ?? 0) - Border.Height, area.Height);

        // Windows keeps to the scale and to the minimum the window had, and it may keep to the room there is. None of that to the pixel.
        bool IsOwn(int now, int own, int minimum, int room)
        {
            var change = Scale / _ownScale;
            var expected = Math.Max(own * change, minimum);
            var few = change == 1 && expected <= room ? 1 : 6 * Scale;
            return now <= expected + few && now >= Math.Min(expected, room) - few;
        }
    }

    /// <summary>In a window that's too low for everything, the photo makes room before the page has to scroll.</summary>
    private void FitPhoto()
    {
        if (AppWindow is { ClientSize.Height: > 0 and var height })
        {
            Photo.Height = Math.Max(0, (height / Scale) - BarHeight - HeightWithoutPhoto);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
