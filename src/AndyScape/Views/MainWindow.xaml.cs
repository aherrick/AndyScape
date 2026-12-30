using System.Runtime.InteropServices;
using AndyScape.Services;
using AndyScape.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;

namespace AndyScape.Views;

/// <summary>The one window: the photo, the mix and the settings. Closing it hides it, and AndyScape goes on in the tray.</summary>
public sealed partial class MainWindow : Window
{
    private const int StartWidth = 700;
    private const int StartHeight = 816;

    private readonly Func<SourcesViewModel> _openSources;

    public MainWindow(RotationViewModel rotation, SettingsViewModel settings, Updates updates, Func<SourcesViewModel> openSources)
    {
        Rotation = rotation;
        Settings = settings;
        Updates = updates;
        _openSources = openSources;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "andyscape.ico"));

        // Otherwise its buttons stay black when Windows turns dark while AndyScape is running.
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        AppWindow.Closing += OnClosing;
        SetStartSize();
    }

    public RotationViewModel Rotation { get; }

    public SettingsViewModel Settings { get; }

    public Updates Updates { get; }

    /// <summary>Brings the window to the front, at the photo sources if that's what was asked for.</summary>
    public void Open(bool atSources)
    {
        if (atSources)
        {
            ShowSources();
        }

        Rotation.Show();
        Settings.Refresh();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        AppWindow.Show();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        AppWindow.Hide();
        Rotation.Hide();
        CloseSources();
    }

    private void OnPhotoSources(object sender, RoutedEventArgs e) => ShowSources();

    private void ShowSources()
    {
        if (Page.Content is not null)
        {
            // They're there already, perhaps with one being added.
            return;
        }

        var view = new SourcesView(_openSources());
        view.Loaded += (_, _) => view.Focus(FocusState.Programmatic);
        Page.Content = view;
        Home.Visibility = Visibility.Collapsed;
        AppTitleBar.IsBackButtonVisible = true;
    }

    private void OnBack(TitleBar sender, object args) => CloseSources();

    private void OnBackKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CloseSources();
    }

    private void CloseSources()
    {
        if (Page.Content is SourcesView view)
        {
            view.Close();
            Settings.Refresh();
            Page.Content = null;
            Home.Visibility = Visibility.Visible;
            AppTitleBar.IsBackButtonVisible = false;
            SourcesLink.Focus(FocusState.Programmatic);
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

    /// <summary>In the middle of the display, and no larger than there's room for.</summary>
    private void SetStartSize()
    {
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(StartWidth * scale), area.Width);
        var height = Math.Min((int)(StartHeight * scale), area.Height);

        // Windows counts an invisible border as part of the window.
        width += AppWindow.Size.Width - AppWindow.ClientSize.Width;
        height += AppWindow.Size.Height - AppWindow.ClientSize.Height;
        AppWindow.MoveAndResize(new RectInt32(area.X + ((area.Width - width) / 2), area.Y + ((area.Height - height) / 2), width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(480 * scale), width);
            presenter.PreferredMinimumHeight = Math.Min((int)(400 * scale), height);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
