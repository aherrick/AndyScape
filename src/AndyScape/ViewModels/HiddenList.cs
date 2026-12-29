using System.Collections.ObjectModel;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AndyScape.ViewModels;

/// <summary>Photos the user didn't want to see again, the latest first.</summary>
public sealed partial class HiddenList : ObservableObject
{
    private readonly RotationService _rotation;
    private readonly Func<Photo, bool> _belongs;

    public HiddenList(string title, RotationService rotation, Func<Photo, bool> belongs)
    {
        Title = title;
        _rotation = rotation;
        _belongs = belongs;
        Refresh();
    }

    public string Title { get; }

    public ObservableCollection<HiddenRow> Rows { get; } = [];

    public bool Any => Rows.Count > 0;

    /// <summary>Follows what was hidden or brought back in the meantime.</summary>
    public void Refresh()
    {
        var photos = _rotation.Settings.HiddenPhotos.Where(_belongs).ToArray();
        foreach (var row in Rows.Where(r => !photos.Contains(r.Photo)).ToArray())
        {
            Rows.Remove(row);
        }

        foreach (var photo in photos.Except(Rows.Select(r => r.Photo)).ToArray())
        {
            Rows.Insert(0, new HiddenRow(photo, this));
        }

        OnPropertyChanged(nameof(Any));
    }

    public void Show(Photo photo)
    {
        _ = _rotation.UnhideAsync(photo);
        Refresh();
    }
}

/// <summary>One of them, with the way back.</summary>
public sealed partial class HiddenRow(Photo photo, HiddenList list)
{
    public Photo Photo => photo;

    public string Title => photo.Title;

    public string Detail => photo.FilePath is { } file && photo.IsOwn ? file : RotationViewModel.CreditFor(photo);

    public bool HasPage => Work.WebPage(photo.PageUrl) is not null;

    public string OpenName => $"View {Title} on the web";

    public string ShowName => $"Show {Title} again";

    [RelayCommand]
    private void Open() => Work.OpenPage(photo.PageUrl);

    [RelayCommand]
    private void Show() => list.Show(photo);
}
