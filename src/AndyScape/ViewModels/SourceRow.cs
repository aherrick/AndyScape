using AndyScape.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AndyScape.ViewModels;

/// <summary>One source: how it's set up and how it's doing.</summary>
public sealed partial class SourceRow : ObservableObject
{
    private readonly SourceGroup? _group;
    private readonly string _setup;

    public SourceRow(PhotoSource source, bool isOn, SourceGroup group)
    {
        Source = source;
        var isFeed = source.Kind == SourceKind.Feed;
        Name = isFeed ? source.Name ?? source.Site : source.Kind == SourceKind.Commons ? source.Query : $"“{source.Query}”";
        _setup = isFeed ? "Feed at " + source.Query.Replace("https://", "").TrimEnd('/') : SourceType.Of(source).Name;
        Detail = _setup;
        Status = "";
        IsOn = isOn;
        _group = group;
    }

    public PhotoSource Source { get; }

    public string Name { get; }

    public string MenuName => $"Options for {Name}";

    public bool IsOwn => Source.IsOwn;

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    /// <summary>What it asks for, or why it got no answer.</summary>
    [ObservableProperty]
    public partial string Detail { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPhotos))]
    public partial int Photos { get; private set; }

    [ObservableProperty]
    public partial bool HasProblem { get; private set; }

    [ObservableProperty]
    public partial bool IsChecking { get; set; }

    public bool HasPhotos => Photos > 0;

    public void Show(SourceStatus status)
    {
        Photos = status.Photos?.Count ?? 0;
        HasProblem = status.Problem is not null;
        Detail = status.Problem ?? _setup;
        Status = status.WaitsUntilUtc is { } until ? $"Skipped until {until.ToLocalTime():t}"
            : status.AskedUtc?.ToLocalTime() is not { } asked ? "Not needed yet"
            : $"{(Photos == 1 ? "1 photo" : $"{Photos:N0} photos")} · {(asked.Date == DateTime.Today ? $"{asked:t}" : $"{asked:MMM d}")}";
    }

    partial void OnIsOnChanged(bool value) => _group?.Switch(this);

    [RelayCommand]
    private Task CheckAsync() => _group!.AskAsync(this);

    [RelayCommand]
    private void Open() => _group!.OpenPage(this);

    [RelayCommand]
    private void Remove() => _group!.Remove(this);
}
