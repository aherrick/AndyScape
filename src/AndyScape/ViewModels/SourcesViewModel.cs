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
        Groups = [.. sources.Categories.Select(Group)];
        OtherHidden = new("Other hidden photos", rotation, p => Groups.All(g => g.Category != p.Category));
        Groups.CollectionChanged += (_, _) => OtherHidden.Refresh();
        sources.Asked += OnAsked;
        rotation.Changed += OnRotationChanged;
    }

    public ObservableCollection<SourceGroup> Groups { get; }

    /// <summary>The user's own photos, and those whose category is gone.</summary>
    public HiddenList OtherHidden { get; }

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
        _rotation.Changed -= OnRotationChanged;
        _closed.Cancel();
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

    // A photo can be hidden from the tray while this page is open.
    private void OnRotationChanged() => _dispatcher.TryEnqueue(() =>
    {
        foreach (var list in Groups.Select(g => g.Hidden).Append(OtherHidden))
        {
            list.Refresh();
        }
    });
}
