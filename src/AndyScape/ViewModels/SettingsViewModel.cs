using System.Collections.ObjectModel;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace AndyScape.ViewModels;

/// <summary>The photo mix, the user's folders, how often to change and the switches. Everything applies at once.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private static readonly int[] Minutes = [15, 30, 60, 6 * 60, 24 * 60];

    private readonly RotationService _rotation;
    private readonly SourceLists _sources;
    private readonly LocalPhotos _own;
    private readonly StartupService _startup;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

    // While this class sets a value itself, there's nothing to apply.
    private bool _isLoading;

    public SettingsViewModel(RotationService rotation, SourceLists sources, LocalPhotos own, StartupService startup)
    {
        _rotation = rotation;
        _sources = sources;
        _own = own;
        _startup = startup;
        _isLoading = true;
        Note = "";
        Folders = [.. rotation.Settings.Folders.Select(Row)];
        IntervalIndex = Array.IndexOf(Minutes, rotation.Settings.IntervalMinutes);
        _isLoading = false;
        own.Changed += () => _dispatcher.TryEnqueue(DescribeFolders);
        startup.Changed += () => _dispatcher.TryEnqueue(ReadSwitches);
        rotation.Changed += () => _dispatcher.TryEnqueue(ReadSwitches);
        Refresh();
    }

    public ObservableCollection<MixTile> Tiles { get; } = [];

    public ObservableCollection<FolderRow> Folders { get; }

    public IReadOnlyList<string> Intervals { get; } = ["15 minutes", "30 minutes", "1 hour", "6 hours", "Daily"];

    [ObservableProperty]
    public partial int IntervalIndex { get; set; }

    /// <summary>When only dark photos come.</summary>
    public IReadOnlyList<string> DarkTimes { get; } = ["Never", "At night", "Always"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DarkDetail))]
    public partial int DarkIndex { get; set; }

    /// <summary>What that means.</summary>
    public string DarkDetail => DarkIndex switch
    {
        1 => $"From {new TimeOnly(RotationService.Evening, 0):t} to {new TimeOnly(RotationService.Morning, 0):t}",
        2 => "Day and night",
        _ => "Any photo can come at any time",
    };

    [ObservableProperty]
    public partial bool UsesLockScreen { get; set; }

    [ObservableProperty]
    public partial bool StartsWithWindows { get; set; }

    /// <summary>Why a change was turned down, until the next one.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; }

    public static string OnOrOff(bool isOn) => isOn ? "On" : "Off";

    /// <summary>Reads again what may have changed elsewhere, such as the categories on the page with the sources.</summary>
    public void Refresh()
    {
        ReadSwitches();
        ReadCategories();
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

    partial void OnDarkIndexChanged(int value)
    {
        if (!_isLoading && value >= 0)
        {
            _ = _rotation.SetDarkAsync(atNight: value > 0, byDay: value > 1);
        }
    }

    partial void OnUsesLockScreenChanged(bool value)
    {
        if (!_isLoading)
        {
            _ = UseLockScreenAsync(value);
        }
    }

    partial void OnStartsWithWindowsChanged(bool value)
    {
        if (!_isLoading)
        {
            Note = _startup.TrySet(value) ? "" : "Windows didn’t allow that.";
        }
    }

    private async Task UseLockScreenAsync(bool on)
    {
        Note = "";
        if (!await Task.Run(() => _rotation.UseLockScreenAsync(on)))
        {
            Note = "Windows didn’t allow that. Does your lock screen show a slideshow?";
        }
    }

    private void ReadSwitches() => Quietly(() =>
    {
        DarkIndex = _rotation.Settings.DarkByDay ? 2 : _rotation.Settings.DarkAtNight ? 1 : 0;
        UsesLockScreen = _rotation.UsesLockScreen;
        StartsWithWindows = _startup.IsOn;
    });

    private void ReadCategories()
    {
        var categories = _sources.Categories.ToArray();
        foreach (var tile in Tiles.Where(t => !categories.Contains(t.Category)).ToArray())
        {
            Tiles.Remove(tile);
        }

        foreach (var category in categories.Except(Tiles.Select(t => t.Category)).ToArray())
        {
            Tiles.Add(new MixTile(category, _rotation.Settings.Categories.Contains(category), t => OnMixChanged(() => t.IsOn = true)));
        }
    }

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
