using System.Collections.ObjectModel;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;

namespace AndyScape.ViewModels;

/// <summary>Every source, by category. It lasts as long as its page is open.</summary>
public sealed partial class SourcesViewModel : ObservableObject
{
    private readonly RotationService _rotation;
    private readonly SourceLists _sources;
    private readonly SourceChecker _checker;
    private readonly CancellationTokenSource _closed = new();
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

    public SourcesViewModel(RotationService rotation, SourceLists sources, SourceChecker checker)
    {
        _rotation = rotation;
        _sources = sources;
        _checker = checker;
        Hidden = rotation.Settings.Hidden.Count;
        Groups = [.. sources.Categories.Select(Group)];
        sources.Asked += OnAsked;
    }

    public ObservableCollection<SourceGroup> Groups { get; }

    /// <summary>How many photos the user didn't want to see again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HiddenText), nameof(HasHidden))]
    public partial int Hidden { get; private set; }

    public string HiddenText => Hidden == 1 ? "1 photo is hidden." : $"{Hidden:N0} photos are hidden.";

    public bool HasHidden => Hidden > 0;

    public bool IsTaken(string name) => _sources.IsTaken(name);

    /// <summary>Tries out the first source of a new category and adds both. If that fails, says why.</summary>
    public async Task<string?> AddAsync(string name, SourceKind kind, string text, CancellationToken cancellationToken)
    {
        var group = Group(name.Trim());
        var problem = await group.AddAsync(kind, text, cancellationToken);
        if (problem is null)
        {
            Groups.Add(group);
        }

        return problem;
    }

    public void Close()
    {
        _sources.Asked -= OnAsked;
        _closed.Cancel();
    }

    [RelayCommand]
    private void ShowHidden()
    {
        _ = _rotation.SetMixAsync(s => s.Hidden = []);
        Hidden = 0;
    }

    private SourceGroup Group(string category) => new(category, _rotation, _sources, _checker, g => Groups.Remove(g), _closed.Token);

    // A site that's busy keeps all its sources waiting, in other categories too.
    private void OnAsked(PhotoSource source) => _dispatcher.TryEnqueue(() =>
    {
        foreach (var group in Groups.Where(g => g.Rows.Any(r => r.Source.Site == source.Site)))
        {
            _ = group.RefreshAsync();
        }
    });
}
