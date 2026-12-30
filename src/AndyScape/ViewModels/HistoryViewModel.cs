using System.Collections.ObjectModel;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AndyScape.ViewModels;

/// <summary>The last photos shown, the latest first, without those the user hid. It lasts as long as its page is open.</summary>
public sealed class HistoryViewModel
{
    private readonly RotationService _rotation;
    private readonly PhotoHistory _history;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

    public HistoryViewModel(RotationService rotation, PhotoHistory history)
    {
        _rotation = rotation;
        _history = history;
        rotation.Changed += OnRotationChanged;
        Refresh();
    }

    public ObservableCollection<HistoryRow> Rows { get; } = [];

    public void Close() => _rotation.Changed -= OnRotationChanged;

    private void OnRotationChanged() => _dispatcher.TryEnqueue(Refresh);

    private void Refresh()
    {
        var photos = _history.Photos.ExceptBy(_rotation.Settings.HiddenPhotos.Select(p => p.Id), s => s.Photo.Id).ToArray();
        foreach (var row in Rows.ExceptBy(photos.Select(s => s.Photo.Id), r => r.Photo.Id).ToArray())
        {
            Rows.Remove(row);
        }

        // New ones come on top. One that was here already stays in its place, so that no row moves away under the mouse.
        foreach (var (at, photo) in photos.ExceptBy(Rows.Select(r => r.Photo.Id).ToArray(), s => s.Photo.Id).ToArray().Index())
        {
            Rows.Insert(at, new HistoryRow(photo, _rotation, _history));
        }

        var now = _rotation.Pause == PauseReason.DesktopChanged ? null : _rotation.Current?.Id;
        foreach (var row in Rows)
        {
            row.IsNow = row.Photo.Id == now;
        }
    }
}

/// <summary>One of them, with the way back.</summary>
public sealed partial class HistoryRow(ShownPhoto shown, RotationService rotation, PhotoHistory history) : ObservableObject
{
    private const int ImageWidth = 112;
    private bool _isLoading;

    public Photo Photo => shown.Photo;

    public string Title => Photo.Title;

    public string Detail => RotationViewModel.DetailFor(Photo);

    public string When { get; } = Describe(shown.ShownUtc.ToLocalTime());

    /// <summary>Loaded once someone looks, so a long list costs nothing.</summary>
    public BitmapImage? Image
    {
        get
        {
            if (!_isLoading)
            {
                _isLoading = true;
                _ = LoadImageAsync();
            }

            return field;
        }
        private set => SetProperty(ref field, value);
    }

    /// <summary>It's the one on the desktop.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEarlier), nameof(ShowName))]
    [NotifyCanExecuteChangedFor(nameof(ShowCommand))]
    public partial bool IsNow { get; set; }

    public bool IsEarlier => !IsNow;

    /// <summary>Why it didn't come back, until the next try.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string? Note { get; private set; }

    public bool HasNote => Note is not null;

    public string ShowName => IsNow ? $"{Title} is showing now" : $"Set {Title} as wallpaper";

    public string MenuName => $"Options for {Title}";

    public string SourceName => Work.SourceName(Photo);

    public bool HasSource => Work.HasSource(Photo);

    [RelayCommand(CanExecute = nameof(IsEarlier))]
    private async Task ShowAsync()
    {
        Note = null;
        var isShown = false;
        await Work.Run(async () => isShown = await rotation.ShowAgainAsync(Photo));
        Note = isShown ? null
            : rotation.Problem == Trouble.WindowsRefused ? "Windows didn’t accept the photo"
            : Photo.IsOwn ? "It’s not there anymore"
            : Network.IsOnline ? "Couldn’t load the photo" : "You’re offline";
    }

    [RelayCommand]
    private void OpenSource() => Work.OpenSource(Photo);

    [RelayCommand]
    private Task HideAsync() => rotation.HideAsync(Photo);

    private async Task LoadImageAsync()
    {
        // Windows or a network drive may take a moment to answer.
        if (await Task.Run(() => history.PictureOf(Photo)) is { } file)
        {
            Image = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = ImageWidth, UriSource = new Uri(file) };
        }
    }

    private static string Describe(DateTimeOffset time) => time.Date == DateTime.Today ? $"Today, {time:t}"
        : time.Date == DateTime.Today.AddDays(-1) ? $"Yesterday, {time:t}"
        : $"{time:MMMM d}, {time:t}";
}
