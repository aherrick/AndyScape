using System.Drawing;
using System.Runtime.InteropServices;
using AndyScape.Providers;
using AndyScape.ViewModels;
using AndyScape.Views;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AndyScape.Services;

/// <summary>The icon by the clock: the photo's title on hover, the flyout on a click and a short menu on a right-click.</summary>
public sealed partial class TrayService : IDisposable
{
    // Windows cuts tooltips off at 127 characters.
    private const int TitleLength = 60;
    private const int PlaceLength = 28;
    private const int SameClick = 300;

    private readonly RotationViewModel _rotation;
    private readonly StartupService _startup;
    private readonly Action _quit;
    private readonly TaskbarIcon _icon;
    private readonly MenuFlyout _choices;
    private readonly MenuFlyoutItem _main = new();
    private readonly MenuFlyoutItem _other = new();
    private readonly MenuFlyoutItem _source = new() { Icon = Symbol("\uE8A7") };
    private readonly ToggleMenuFlyoutItem _starts = new() { Text = "Start with Windows" };
    private TrayMenu? _menu;
    private string _text = "";
    private int _turn;
    private long _menuOpenedAt;

    public TrayService(RotationViewModel rotation, StartupService startup, Action toggleFlyout, Action showWindow, Action quit)
    {
        _rotation = rotation;
        _startup = startup;
        _quit = quit;
        _starts.Click += (_, _) => ToggleStartup();
        _icon = new TaskbarIcon
        {
            Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "andyscape.ico"), SmallIconSize()),
            LeftClickCommand = new RelayCommand(toggleFlyout),
            NoLeftClickDelay = true,
        };
        _choices = new MenuFlyout
        {
            Items =
            {
                new MenuFlyoutItem { Text = "Open AndyScape", Icon = Symbol("\uE737"), Command = new RelayCommand(showWindow) },
                new MenuFlyoutSeparator(),
                _main,
                _other,
                _source,
                new MenuFlyoutSeparator(),
                _starts,
                new MenuFlyoutItem { Text = "Check for updates", Icon = Symbol("\uE72C"), Command = new AsyncRelayCommand(UpdateAsync) },
                new MenuFlyoutSeparator(),
                new MenuFlyoutItem { Text = "Exit AndyScape", Icon = Symbol("\uEA39"), Command = new RelayCommand(quit) },
            },
        };

        var clicks = _icon.TrayIcon.MessageWindow;
        clicks.MouseEventReceived += (_, e) => OpenMenu(e.MouseEvent == MouseEvent.IconRightMouseUp, e.Point);
        clicks.KeyboardEventReceived += (_, e) => OpenMenu(e.KeyboardEvent == KeyboardEvent.ContextMenu, e.Point);
        clicks.TaskbarCreated += (_, _) => _ = ShowIconAsync();

        rotation.PropertyChanged += (_, _) => Refresh();
        rotation.Show();
    }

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

    private void OpenMenu(bool isAsked, Point at)
    {
        // Windows reports a right-click twice, as one from the mouse and one from the keyboard.
        if (isAsked && Environment.TickCount64 - _menuOpenedAt > SameClick)
        {
            _menuOpenedAt = Environment.TickCount64;

            // Task Manager and Windows Settings can change this too, so it's read again.
            _starts.IsChecked = _startup.IsOn;

            // Not made earlier, as Windows can't make its window while there's no taskbar.
            _menu ??= new TrayMenu(_choices);
            _menu.Open(at.X, at.Y);
        }
    }

    private void Refresh()
    {
        _text = string.Join('\n', new[] { PhotoRules.Shorten(_rotation.Title, TitleLength), PhotoRules.Shorten(_rotation.Location, PlaceLength), _rotation.Status }.Where(line => line.Length > 0));
        _ = ShowIconAsync();
        Show(_main, _rotation.Main);
        Show(_other, _rotation.Other);
        _source.Text = _rotation.SourceName;
        _source.Command = _rotation.OpenSourceCommand;
    }

    private void ToggleStartup()
    {
        if (!_startup.TrySet(!_startup.IsOn))
        {
            Notify("Windows didn’t allow AndyScape to change that.");
        }

        _starts.IsChecked = _startup.IsOn;
    }

    private async Task UpdateAsync()
    {
        var dispatcher = _icon.DispatcherQueue;
        if (await Task.Run(() => Updates.TryUpdateAsync(message => dispatcher.TryEnqueue(() => Notify(message)))))
        {
            _quit();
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

    private static void Show(MenuFlyoutItem item, Choice? choice)
    {
        item.Visibility = choice is null ? Visibility.Collapsed : Visibility.Visible;
        if (choice is not null)
        {
            item.Text = choice.Name;
            item.Icon = Symbol(choice.Glyph);
            item.Command = choice.Command;
        }
    }

    private static FontIcon Symbol(string glyph) => new() { Glyph = glyph };

    /// <summary>The size of icons on the taskbar, which grows with the display's scale.</summary>
    private static Size SmallIconSize()
    {
        const int width = 49, height = 50;
        return new(GetSystemMetrics(width), GetSystemMetrics(height));
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
