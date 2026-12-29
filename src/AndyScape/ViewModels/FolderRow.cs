using System.Diagnostics;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AndyScape.ViewModels;

/// <summary>One of the user's own folders.</summary>
public sealed partial class FolderRow : ObservableObject
{
    private readonly Action<FolderRow>? _changed;
    private readonly Action<FolderRow> _remove;

    public FolderRow(PhotoFolder folder, Action<FolderRow> changed, Action<FolderRow> remove)
    {
        Path = folder.Path;
        Name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder.Path)) is { Length: > 0 } name ? name : folder.Path;
        IsOn = folder.Enabled;
        IncludeSubfolders = folder.IncludeSubfolders;
        Detail = "";
        _remove = remove;
        _changed = changed;
    }

    public string Path { get; }

    public string Name { get; }

    public string MenuName => $"Options for {Name}";

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial bool IncludeSubfolders { get; set; }

    /// <summary>How many photos there are, or why there are none.</summary>
    [ObservableProperty]
    public partial string Detail { get; private set; }

    public PhotoFolder Folder => new(Path, IncludeSubfolders, IsOn);

    public void Describe(FolderContents contents)
    {
        var count = contents.Photos == 1 ? "1 photo" : $"{contents.Photos:N0} photos";
        Detail = contents.IsMissing ? "Can’t be found right now"
            : contents.WithoutCodec > 0 ? $"{count}, skipping {contents.WithoutCodec:N0} for lack of Microsoft’s HEVC Video Extensions"
            : contents.OnlineOnly > 0 ? $"{count}, skipping {contents.OnlineOnly:N0} kept online only"
            : contents.Photos == 0 ? "No photos yet" : count;
    }

    partial void OnIsOnChanged(bool value) => _changed?.Invoke(this);

    partial void OnIncludeSubfoldersChanged(bool value) => _changed?.Invoke(this);

    [RelayCommand]
    private void Open() => Process.Start("explorer.exe", $"\"{Path}\"");

    [RelayCommand]
    private void Remove() => _remove(this);
}
