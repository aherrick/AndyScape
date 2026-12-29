using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Input;
using AndyScape.Providers;
using AndyScape.ViewModels;
using AndyScape.Views;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Xaml.Controls;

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
    private readonly RelayCommand _open;
    private readonly RelayCommand _toggleStartup;
    private readonly AsyncRelayCommand _update;
    private readonly RelayCommand _exit;
    private readonly TaskbarIcon _icon;
    private TrayMenu? _menu;
    private string _text = "AndyScape";
    private int _turn;
    private Action<Point>? _answer;
    private long _answeredAt;

    public TrayService(RotationViewModel rotation, StartupService startup, Action<Point> toggleFlyout, Action showWindow, Action quit)
    {
        _rotation = rotation;
        _startup = startup;
        _open = new RelayCommand(showWindow);
        _toggleStartup = new RelayCommand(ToggleStartup);
        _update = new AsyncRelayCommand(UpdateAsync);
        _exit = new RelayCommand(quit);
        _icon = new TaskbarIcon { Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "andyscape.ico"), SmallIconSize()) };

        var clicks = _icon.TrayIcon.MessageWindow;
        clicks.MouseEventReceived += (_, e) => Answer(e.Point, e.MouseEvent switch
        {
            MouseEvent.IconLeftMouseUp => toggleFlyout,
            MouseEvent.IconDoubleClick => _ => showWindow(),
            MouseEvent.IconRightMouseUp => OpenMenu,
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

    public void Dispose()
    {
        _rotation.Hide();
        _icon.Dispose();
        _menu?.Close();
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
            answer(at);
        }
    }

    private void OpenMenu(Point at)
    {
        // Not made earlier, as Windows can't make its window while there's no taskbar.
        _menu ??= new TrayMenu();
        _menu.Open(MenuItems(), at.X, at.Y);
    }

    /// <summary>What can be done right now. The menu is made anew each time, so nothing has to keep it up to date.</summary>
    private IEnumerable<MenuFlyoutItemBase> MenuItems()
    {
        yield return Item("Open AndyScape", "\uE737", _open);
        yield return new MenuFlyoutSeparator();
        yield return Item(_rotation.Main.Name, _rotation.Main.Glyph, _rotation.Main.Command);
        if (_rotation.Other is { } other)
        {
            yield return Item(other.Name, other.Glyph, other.Command);
        }

        yield return Item(_rotation.SourceName, "\uE8A7", _rotation.OpenSourceCommand);
        yield return new MenuFlyoutSeparator();
        yield return new ToggleMenuFlyoutItem { Text = "Start with Windows", IsChecked = _startup.IsOn, Command = _toggleStartup };
        yield return Item("Check for updates", "\uE72C", _update);
        yield return new MenuFlyoutSeparator();
        yield return Item("Exit AndyScape", "\uEA39", _exit);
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
            Notify("Windows didn’t allow AndyScape to change that.");
        }
    }

    private async Task UpdateAsync()
    {
        var dispatcher = _icon.DispatcherQueue;
        if (await Task.Run(() => Updates.TryUpdateAsync(message => dispatcher.TryEnqueue(() => Notify(message)))))
        {
            _exit.Execute(null);
        }
    }

    private void Notify(string message) => Try(() => _icon.ShowNotification("AndyScape", message, respectQuietTime: false));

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

    private static MenuFlyoutItem Item(string text, string glyph, ICommand command) => new() { Text = text, Icon = new FontIcon { Glyph = glyph }, Command = command };

    /// <summary>The size of icons on the taskbar, which grows with the display's scale.</summary>
    private static Size SmallIconSize()
    {
        const int width = 49, height = 50;
        return new(GetSystemMetrics(width), GetSystemMetrics(height));
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
