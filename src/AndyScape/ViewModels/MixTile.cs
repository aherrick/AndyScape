using AndyScape.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;

namespace AndyScape.ViewModels;

/// <summary>One category in the photo mix.</summary>
public sealed partial class MixTile : ObservableObject
{
    private readonly Action<MixTile>? _changed;

    public MixTile(string category, bool isOn, Action<MixTile> changed)
    {
        Category = category;
        Name = CategoryLook.For(category).Name;
        IsOn = isOn;
        _changed = changed;
    }

    public string Category { get; }

    public string Name { get; }

    /// <summary>A new one every time: tiles can't share it, and one that's out of sight still has its own.</summary>
    public Geometry Icon => CategoryLook.For(Category).Icon;

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    partial void OnIsOnChanged(bool value) => _changed?.Invoke(this);
}
