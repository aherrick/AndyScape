using AndyScape.Models;
using AndyScape.Services;
using Microsoft.UI.Dispatching;

namespace AndyScape.ViewModels;

/// <summary>Every source, by category. It lasts as long as its page is open.</summary>
public sealed class SourcesViewModel
{
    private readonly SourceLists _sources;
    private readonly CancellationTokenSource _closed = new();
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

    public SourcesViewModel(RotationService rotation, SourceLists sources, SourceChecker checker)
    {
        _sources = sources;
        Groups = [.. Enum.GetValues<PhotoCategory>().Select(c => new SourceGroup(c, rotation, sources, checker, _closed.Token))];
        sources.Asked += OnAsked;
    }

    public IReadOnlyList<SourceGroup> Groups { get; }

    public void Close()
    {
        _sources.Asked -= OnAsked;
        _closed.Cancel();
    }

    // A site that's busy keeps all its sources waiting, in other categories too.
    private void OnAsked(PhotoSource source) => _dispatcher.TryEnqueue(() =>
    {
        foreach (var group in Groups.Where(g => g.Rows.Any(r => r.Source.Site == source.Site)))
        {
            _ = group.RefreshAsync();
        }
    });
}
