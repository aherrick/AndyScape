using System.Diagnostics;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AndyScape.ViewModels;

/// <summary>A button: its label, the full words for menus and screen readers, its symbol and what it does.</summary>
public sealed record Choice(string Text, string Name, string Glyph, IAsyncRelayCommand Command);

/// <summary>
/// The photo and the state of the rotation in words, with the actions that make sense right now. The window, the flyout
/// and the tray menu each have their own, which follows the rotation only while it's showing.
/// </summary>
public sealed partial class RotationViewModel : ObservableObject
{
    private readonly RotationService _rotation;
    private readonly int _imageWidth;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly Choice _start;
    private readonly Choice _next;
    private readonly Choice _nextPreview;
    private readonly Choice _tryAgain;
    private readonly Choice _pauseRotation;
    private readonly Choice _resume;
    private readonly Choice _resumeRotation;

    private Photo? _photo;
    private PauseReason _pause;
    private DateTimeOffset? _nextChange;
    private Trouble? _problem;
    private bool _isBusy;
    private bool _isShown;
    private string? _imagePath;

    /// <param name="rotation">The rotation to show.</param>
    /// <param name="imageWidth">How wide the photo is shown, or 0 to do without it.</param>
    public RotationViewModel(RotationService rotation, int imageWidth = 0)
    {
        _rotation = rotation;
        _imageWidth = imageWidth;
        _start = new("Start rotation", "Start rotation", "\uE768", StartCommand);
        _next = new("Next photo", "Next photo", "\uE893", NextCommand);
        _nextPreview = new("Next preview", "Next preview", "\uE893", NextCommand);
        _tryAgain = new("Try again", "Try again", "\uE72C", NextCommand);
        _pauseRotation = new("Pause", "Pause rotation", "\uE769", PauseCommand);
        _resume = new("Resume", "Resume rotation", "\uE768", ResumeCommand);
        _resumeRotation = _resume with { Text = _resume.Name };
    }

    public BitmapImage? Image { get; private set; }

    public bool HasImage => Image is not null;

    public bool IsStarted { get; private set; }

    public bool IsPreview => !IsStarted && _photo is not null;

    public bool IsLoading => _isBusy && _photo is null;

    /// <summary>The user chose another background in Windows, so that's what is shown.</summary>
    public bool IsTheirs => IsStarted && _pause == PauseReason.DesktopChanged;

    /// <summary>The photo of ours that's showing, or null when it's another background.</summary>
    public Photo? Photo => IsTheirs ? null : _photo;

    public bool HasPhoto => Photo is not null;

    public string Title => IsTheirs ? "Rotation paused" : _photo?.Title ?? (_isBusy ? "" : "Couldn’t load a photo");

    /// <summary>Whom to credit, or what happened when there's no photo of ours to credit anyone for.</summary>
    public string Credit => IsTheirs ? "You changed the background in Windows. We’ll keep your choice until you resume."
        : _photo is not null ? CreditFor(_photo)
        : _isBusy ? ""
        : Network.IsOnline ? "The photo sources didn’t answer. Try again in a moment." : "Check your internet connection, then try again.";

    public string Description => IsTheirs ? "" : _photo?.Description ?? "";

    public bool HasDescription => Description.Length > 0;

    public string Location => IsTheirs ? "" : _photo?.Location ?? "";

    public bool HasSource => !IsTheirs && (_photo?.IsOwn == true || SourcePage is not null);

    /// <summary>For menus and the small button, where the source goes without saying.</summary>
    public string SourceName => _photo?.IsOwn == true ? "Show in File Explorer" : "View this photo on the web";

    public string SourceLink => _photo?.IsOwn == true ? SourceName : $"Read more on {_photo?.Source}";

    public string? License => !IsTheirs && LicensePage is not null ? $"License: {_photo?.License}" : null;

    public bool HasLicense => License is not null;

    /// <summary>All is well: photos change on time.</summary>
    public bool IsRotating => IsStarted && _pause == PauseReason.None && _problem is null;

    public bool IsWaiting => IsStarted && !IsRotating;

    public string Status => _isBusy ? IsStarted ? "Changing…" : "Finding a photo…"
        : _problem is { } problem ? _nextChange is { } retry ? $"{Explain(problem)} · Retrying {When(retry)}" : Explain(problem)
        : !IsStarted ? _photo is null ? "" : "Your desktop hasn’t changed."
        : _pause != PauseReason.None ? "Automatic changes paused"
        : _nextChange is { } next ? $"Next change {When(next)}" : "";

    public Choice Main => IsTheirs ? _resumeRotation
        : IsStarted ? _next
        : _photo is null && !_isBusy ? _tryAgain : _start;

    public Choice? Other => IsTheirs || (!IsStarted && _photo is null) ? null
        : !IsStarted ? _nextPreview
        : _pause == PauseReason.None ? _pauseRotation : _resume;

    public bool HasOther => Other is not null;

    private bool CanStart => _photo is not null && !_isBusy;

    private bool CanChange => !_isBusy;

    private bool CanHide(Photo? photo) => photo is not null && !_isBusy;

    private Uri? SourcePage => Work.WebPage(_photo?.PageUrl);

    private Uri? LicensePage => Work.WebPage(_photo?.LicenseUrl);

    public void Show()
    {
        if (!_isShown)
        {
            _isShown = true;
            _rotation.Changed += OnRotationChanged;
        }

        Refresh();
    }

    /// <summary>Stops following the rotation and lets go of the picture, which is most of the memory a window needs.</summary>
    public void Hide()
    {
        _isShown = false;
        _rotation.Changed -= OnRotationChanged;
        _imagePath = null;
        Image = null;
        OnPropertyChanged(string.Empty);
    }

    private void OnRotationChanged() => _dispatcher.TryEnqueue(Refresh);

    private void Refresh()
    {
        if (!_isShown)
        {
            return;
        }

        IsStarted = _rotation.Started;
        _photo = _rotation.Current;
        _pause = _rotation.Pause;
        _nextChange = _rotation.NextChange;
        _problem = _rotation.Problem;
        _isBusy = _rotation.IsBusy;
        OnPropertyChanged(string.Empty);
        StartCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        HideCommand.NotifyCanExecuteChanged();
        OpenSourceCommand.NotifyCanExecuteChanged();
        if (_imageWidth > 0)
        {
            _ = LoadImageAsync(_photo, IsTheirs);
        }
    }

    private async Task LoadImageAsync(Photo? photo, bool isTheirs)
    {
        // Windows or a network drive may take a moment to answer.
        var path = await Task.Run(() => (isTheirs ? _rotation.DesktopPath : photo?.FilePath) is { } file && File.Exists(file) ? file : null);
        if (_isShown && photo == _photo && isTheirs == IsTheirs && path != _imagePath)
        {
            _imagePath = path;
            Image = path is null ? null : new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = _imageWidth, UriSource = new Uri(path) };
            OnPropertyChanged(nameof(Image));
            OnPropertyChanged(nameof(HasImage));
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync() => Work.Run(_rotation.StartAsync);

    [RelayCommand(CanExecute = nameof(CanChange))]
    private Task NextAsync() => Work.Run(_rotation.NextAsync);

    /// <param name="photo">The one the user meant, since the next may have come while a menu was open.</param>
    [RelayCommand(CanExecute = nameof(CanHide))]
    private Task HideAsync(Photo? photo) => photo is null ? Task.CompletedTask : _rotation.HideAsync(photo);

    [RelayCommand]
    private Task PauseAsync() => Work.Run(_rotation.PauseAsync);

    [RelayCommand]
    private Task ResumeAsync() => Work.Run(_rotation.ResumeAsync);

    [RelayCommand(CanExecute = nameof(HasSource))]
    private void OpenSource()
    {
        if (_photo?.IsOwn == true)
        {
            Process.Start("explorer.exe", $"/select,\"{_photo.FilePath}\"");
        }
        else
        {
            Work.Open(SourcePage);
        }
    }

    [RelayCommand]
    private void OpenLicense() => Work.Open(LicensePage);

    public static string CreditFor(Photo photo)
    {
        // "NASA, ESA, CSA, STScI" needs no "NASA" after it.
        var source = photo.Credit?.Contains(photo.Source, StringComparison.OrdinalIgnoreCase) == true ? null : photo.Source;
        return string.Join(" · ", new[] { photo.Credit, source, photo.Location, photo.License }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static string When(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        return local.Date > DateTime.Today ? $"tomorrow at {local:t}" : $"at {local:t}";
    }

    private string Explain(Trouble problem) => problem == Trouble.WindowsRefused ? "Windows didn’t accept the photo"
        : _rotation.Settings.Categories.Count == 0 ? "No photos found in your folders"
        : Network.IsOnline ? "Couldn’t load a photo" : "Offline";
}
