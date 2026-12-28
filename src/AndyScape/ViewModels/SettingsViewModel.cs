using System.Collections.ObjectModel;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace AndyScape.ViewModels;

/// <summary>The photo mix, the user's folders, how often to change and starting with Windows. Everything applies at once.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private static readonly int[] Minutes = [15, 30, 60, 6 * 60, 24 * 60];

    private readonly RotationService _rotation;
    private readonly LocalPhotos _own;
    private readonly StartupService _startup;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

    // While this class sets a value itself, there's nothing to apply.
    private bool _isLoading;

    public SettingsViewModel(RotationService rotation, LocalPhotos own, StartupService startup)
    {
        _rotation = rotation;
        _own = own;
        _startup = startup;
        _isLoading = true;
        Note = "";
        Tiles = [.. Enum.GetValues<PhotoCategory>().Select(c => new MixTile(c, rotation.Settings.Categories.Contains(c), t => OnMixChanged(() => t.IsOn = true)))];
        Folders = [.. rotation.Settings.Folders.Select(Row)];
        IntervalIndex = Array.IndexOf(Minutes, rotation.Settings.IntervalMinutes);
        _isLoading = false;
        own.Changed += () => _dispatcher.TryEnqueue(DescribeFolders);
        startup.Changed += () => _dispatcher.TryEnqueue(ReadStartup);
        Refresh();
    }

    public IReadOnlyList<MixTile> Tiles { get; }

    public ObservableCollection<FolderRow> Folders { get; }

    public IReadOnlyList<string> Intervals { get; } = ["15 minutes", "30 minutes", "1 hour", "6 hours", "Daily"];

    [ObservableProperty]
    public partial int IntervalIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartsText))]
    public partial bool StartsWithWindows { get; set; }

    public string StartsText => StartsWithWindows ? "On" : "Off";

    /// <summary>Why a change was turned down, until the next one.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; }

    /// <summary>Reads again what may have changed outside this window.</summary>
    public void Refresh()
    {
        ReadStartup();
        DescribeFolders();
    }

    public void AddFolder(string path)
    {
        if (Folders.FirstOrDefault(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } known)
        {
            known.IsOn = true;
            return;
        }

        Folders.Add(Row(new PhotoFolder(path)));
        ApplyMix();
    }

    partial void OnIntervalIndexChanged(int value)
    {
        if (!_isLoading && value >= 0)
        {
            _ = _rotation.SetIntervalAsync(Minutes[value]);
        }
    }

    partial void OnStartsWithWindowsChanged(bool value)
    {
        if (!_isLoading)
        {
            Note = _startup.TrySet(value) ? "" : "Windows didn’t allow that.";
        }
    }

    private void ReadStartup() => Quietly(() => StartsWithWindows = _startup.IsOn);

    private FolderRow Row(PhotoFolder folder) => new(folder, f => OnMixChanged(() => f.IsOn = true), Remove);

    private void OnMixChanged(Action putBack)
    {
        if (_isLoading)
        {
            return;
        }

        Note = "";
        if (IsEmpty(Folders))
        {
            Note = "Keep at least one on.";
            PutBack(putBack);
            return;
        }

        ApplyMix();
    }

    private void Remove(FolderRow row)
    {
        if (IsEmpty(Folders.Where(f => f != row)))
        {
            Note = "Keep at least one on.";
            return;
        }

        Folders.Remove(row);
        ApplyMix();
    }

    private void ApplyMix()
    {
        Note = "";
        _ = _rotation.SetMixAsync(s =>
        {
            s.Categories = [.. Tiles.Where(t => t.IsOn).Select(t => t.Category)];
            s.Folders = [.. Folders.Select(f => f.Folder)];
        });
    }

    private bool IsEmpty(IEnumerable<FolderRow> folders) => !Tiles.Any(t => t.IsOn) && !folders.Any(f => f.IsOn);

    private void DescribeFolders()
    {
        foreach (var row in Folders)
        {
            if (_own.Contents(row.Folder) is { } contents)
            {
                row.Describe(contents);
            }
        }
    }

    // The control has to finish its own change before it can be told to go back.
    private void PutBack(Action change) => _dispatcher.TryEnqueue(() => Quietly(change));

    private void Quietly(Action change)
    {
        _isLoading = true;
        change();
        _isLoading = false;
    }
}
