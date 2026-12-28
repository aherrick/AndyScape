using AndyScape.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;

namespace AndyScape.ViewModels;

/// <summary>One category in the photo mix.</summary>
public sealed partial class MixTile : ObservableObject
{
    private readonly Action<MixTile>? _changed;

    public MixTile(PhotoCategory category, bool isOn, Action<MixTile> changed)
    {
        Category = category;
        (Name, Icon) = CategoryLook.For(category);
        IsOn = isOn;
        _changed = changed;
    }

    public PhotoCategory Category { get; }

    public string Name { get; }

    public Geometry Icon { get; }

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    partial void OnIsOnChanged(bool value) => _changed?.Invoke(this);
}
