using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Input;
using AndyScape.Providers;
using AndyScape.ViewModels;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;

namespace AndyScape.Services;

/// <summary>
/// The icon by the clock: the photo's title on hover, the flyout on a click, the window on a double-click and a short menu on
/// a right-click.
/// </summary>
public sealed partial class TrayService : IDisposable
{
    // Windows cuts tooltips off at 127 characters.
    private const int TitleLength = 60;
    private const int PlaceLength = 28;
    private const int SameClick = 300;

    private readonly RotationViewModel _rotation;
    private readonly StartupService _startup;
    private readonly Updates _updates;
    private readonly RelayCommand _open;
    private readonly RelayCommand _openSources;
    private readonly RelayCommand _openHistory;
    private readonly RelayCommand _toggleStartup;
    private readonly RelayCommand _exit;
    private readonly TaskbarIcon _icon;
    private string _text = "AndyScape";
    private int _turn;
    private Action<Point>? _answer;
    private long _answeredAt;
    private Point? _menuAt;
    private bool _isMenuOpen;

    public TrayService(RotationViewModel rotation, StartupService startup, Updates updates, Action<Point> toggleFlyout, Action showWindow, Action showSources, Action showHistory, Action quit)
    {
        _rotation = rotation;
        _startup = startup;
        _updates = updates;
        _open = new RelayCommand(showWindow);
        _openSources = new RelayCommand(showSources);
        _openHistory = new RelayCommand(showHistory);
        _toggleStartup = new RelayCommand(ToggleStartup);
        _exit = new RelayCommand(quit);
        _icon = new TaskbarIcon { Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "andyscape.ico"), SmallIconSize()) };

        var clicks = _icon.TrayIcon.MessageWindow;
        clicks.MouseEventReceived += (_, e) => Answer(e.Point, e.MouseEvent switch
        {
            MouseEvent.IconLeftMouseUp => toggleFlyout,
            MouseEvent.IconDoubleClick => _ => showWindow(),
            MouseEvent.IconRightMouseUp => OpenMenu,
            MouseEvent.BalloonToolTipClicked when updates.HasNew && updates.InstallCommand.CanExecute(null) => _ => updates.InstallCommand.Execute(null),
            _ => null,
        });
        clicks.KeyboardEventReceived += (_, e) => Answer(e.Point, e.KeyboardEvent switch
        {
            KeyboardEvent.KeySelect => toggleFlyout,
            KeyboardEvent.ContextMenu => OpenMenu,
            _ => null,
        });
        clicks.TaskbarCreated += (_, _) => _ = ShowIconAsync();

        // To screen readers, an icon's first text is its name, and what comes later is added to it.
        _ = ShowIconAsync();
        rotation.PropertyChanged += (_, _) => Refresh();
        rotation.Show();
    }

    /// <summary>Closes the menu if there's one. Windows leaves it open when another program comes to the front.</summary>
    public void CloseMenu() => EndMenu();

    /// <summary>Shows a notification. If there's a new version, a click on it starts the update.</summary>
    public void Notify(string title, string text) => Try(() => _icon.ShowNotification(title, text, respectQuietTime: false));

    public void Dispose()
    {
        _rotation.Hide();
        _icon.Dispose();
    }

    /// <summary>
    /// Puts the icon on the taskbar, or only its newest text once it's there. Right after sign-in there may be no taskbar yet,
    /// or one too busy to answer, so this tries for about a minute. When Explorer starts a new taskbar, Windows says so.
    /// </summary>
    private async Task ShowIconAsync()
    {
        var turn = ++_turn;
        for (var wait = 1; wait < 100 && turn == _turn && !Try(ShowIcon); wait *= 2)
        {
            // It may be a new taskbar that doesn't know the icon, so the next try adds it again.
            _icon.TrayIcon.TryRemove();
            await Task.Delay(TimeSpan.FromSeconds(wait));
        }
    }

    private void ShowIcon()
    {
        _icon.TrayIcon.UpdateToolTip(_text);
        _icon.ForceCreate(enablesEfficiencyMode: false);
    }

    private void Answer(Point at, Action<Point>? answer)
    {
        // Windows reports a right-click twice, as one from the mouse and one from the keyboard.
        if (answer is not null && (answer != _answer || Environment.TickCount64 - _answeredAt > SameClick))
        {
            _answer = answer;
            _answeredAt = Environment.TickCount64;
            CloseMenu();
            answer(at);
        }
    }

    private void OpenMenu(Point at)
    {
        _menuAt = at;
        if (_isMenuOpen)
        {
            // The one that's still open is about to close. Then it's this one's turn.
            return;
        }

        _isMenuOpen = true;
        while (_menuAt is { } place)
        {
            _menuAt = null;
            ShowMenu(place);
        }

        _isMenuOpen = false;
    }

    /// <summary>Shows Windows' own kind of menu, as other tray icons do. It comes back once something was chosen, or nothing.</summary>
    private void ShowMenu(Point at)
    {
        var menu = new PopupMenu();
        foreach (var item in MenuItems())
        {
            menu.Items.Add(item);
        }

        // Only what's in front hears about a click elsewhere, which closes the menu.
        var window = _icon.TrayIcon.WindowHandle;
        WindowUtilities.SetForegroundWindow(window);
        FollowTheme();
        menu.Show(window, at.X, at.Y);
    }

    /// <summary>What can be done right now. The menu is made anew each time, so nothing has to keep it up to date.</summary>
    private IEnumerable<PopupItem> MenuItems()
    {
        yield return Item("Open AndyScape", _open);
        yield return Item("Photo sources", _openSources);
        yield return Item("Photo history", _openHistory);
        yield return new PopupMenuSeparator();
        yield return Item(_rotation.First.Name, _rotation.First.Command);
        if (_rotation.Second is { } second)
        {
            yield return Item(second.Name, second.Command);
        }

        yield return Item(_rotation.SourceName, _rotation.OpenSourceCommand);
        yield return Item("Don’t show this photo again", _rotation.HideCommand, _rotation.Photo);
        yield return new PopupMenuSeparator();
        yield return Item("Start with Windows", _toggleStartup, isChecked: _startup.IsOn);
        yield return new PopupMenuItem { Text = $"Version {_updates.Version}", Enabled = false };
        yield return Item(_updates.Name, _updates.InstallCommand);
        yield return new PopupMenuSeparator();
        yield return Item("Exit AndyScape", _exit);
    }

    private void Refresh()
    {
        _text = string.Join('\n', new[] { PhotoRules.Shorten(_rotation.Title, TitleLength), PhotoRules.Shorten(_rotation.Location, PlaceLength), _rotation.Status }.Where(line => line.Length > 0));
        _ = ShowIconAsync();
    }

    private void ToggleStartup()
    {
        if (!_startup.TrySet(!_startup.IsOn))
        {
            Notify("Start with Windows", "Windows didn’t allow AndyScape to change that.");
        }
    }

    /// <summary>Asks the taskbar for something. Photos keep changing whether or not it answers.</summary>
    private static bool Try(Action ask)
    {
        try
        {
            ask();
            return true;
        }
        catch (InvalidOperationException e)
        {
            Log.Write($"The taskbar didn't answer: {e.Message}");
            return false;
        }
    }

    private static PopupMenuItem Item(string text, ICommand command, object? parameter = null, bool isChecked = false) =>
        new(text, (_, _) => command.Execute(parameter)) { Enabled = command.CanExecute(parameter), Checked = isChecked };

    /// <summary>
    /// Menus stay light in a dark Windows unless an app asks for this. Windows has no documented way to, but many apps use
    /// this one, and so will the next version of H.NotifyIcon.
    /// </summary>
    private static void FollowTheme()
    {
        const int allowDark = 1;
        _ = SetPreferredAppMode(allowDark);
        FlushMenuThemes();
    }

    /// <summary>The size of icons on the taskbar, which grows with the display's scale.</summary>
    private static Size SmallIconSize()
    {
        const int width = 49, height = 50;
        return new(GetSystemMetrics(width), GetSystemMetrics(height));
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndMenu();

    [LibraryImport("uxtheme.dll", EntryPoint = "#135")]
    private static partial int SetPreferredAppMode(int mode);

    [LibraryImport("uxtheme.dll", EntryPoint = "#136")]
    private static partial void FlushMenuThemes();
}
