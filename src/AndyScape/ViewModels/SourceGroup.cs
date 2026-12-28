using System.Collections.ObjectModel;
using AndyScape.Models;
using AndyScape.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace AndyScape.ViewModels;

/// <summary>A category and its sources. Changes apply at once.</summary>
public sealed partial class SourceGroup : ObservableObject
{
    private readonly RotationService _rotation;
    private readonly SourceLists _sources;
    private readonly SourceChecker _checker;
    private readonly CancellationToken _closed;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private bool _isPuttingBack;

    /// <param name="category">Whose sources these are.</param>
    /// <param name="rotation">Uses the sources.</param>
    /// <param name="sources">Asks the sources.</param>
    /// <param name="checker">Tries out new ones.</param>
    /// <param name="closed">Stops the questions still open when the page goes away.</param>
    public SourceGroup(PhotoCategory category, RotationService rotation, SourceLists sources, SourceChecker checker, CancellationToken closed)
    {
        Category = category;
        _rotation = rotation;
        _sources = sources;
        _checker = checker;
        _closed = closed;
        (Name, Icon) = CategoryLook.For(category);
        Summary = "";
        Note = "";
        Rows = [.. sources.All.Where(s => s.Category == category).Select(Row)];
        _ = RefreshAsync();
    }

    public PhotoCategory Category { get; }

    public string Name { get; }

    public Geometry Icon { get; }

    public string CheckName => $"Check the sources for {Name} now";

    public string AddName => $"Add a source for {Name}";

    public ObservableCollection<SourceRow> Rows { get; }

    [ObservableProperty]
    public partial string Summary { get; private set; }

    /// <summary>Why a change was turned down, until the next one.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; }

    /// <summary>Reads again how the sources are doing, without asking them.</summary>
    public async Task RefreshAsync()
    {
        var rows = Rows.ToArray();
        var statuses = await Task.Run(() => rows.Select(r => _sources.Status(r.Source)).ToArray());
        foreach (var (row, status) in rows.Zip(statuses))
        {
            row.Show(status);
        }

        Summarize();
    }

    /// <summary>Tries out a new source and adds it. If that fails, says why.</summary>
    public async Task<string?> AddAsync(SourceKind kind, string text, CancellationToken cancellationToken)
    {
        var (source, problem) = await Task.Run(() => _checker.CheckAsync(Category, kind, text, cancellationToken), cancellationToken);
        if (source is null)
        {
            return problem;
        }

        Note = "";
        _ = _rotation.SetMixAsync(s => s.OwnSources = [.. s.OwnSources, source]);
        Rows.Add(Row(source));
        await RefreshAsync();
        return null;
    }

    public void Switch(SourceRow row)
    {
        if (_isPuttingBack)
        {
            return;
        }

        if (!Rows.Any(r => r.IsOn))
        {
            KeepOne();

            // The check box has to finish its own change before it can be told to go back.
            _dispatcher.TryEnqueue(() =>
            {
                _isPuttingBack = true;
                row.IsOn = true;
                _isPuttingBack = false;
            });
            return;
        }

        Note = "";
        _ = _rotation.SetMixAsync(s => s.SourcesOff = row.IsOn ? Without(s.SourcesOff, row) : [.. s.SourcesOff, row.Source.Id]);
        Summarize();
    }

    public void Remove(SourceRow row)
    {
        if (!Rows.Any(r => r != row && r.IsOn))
        {
            KeepOne();
            return;
        }

        Note = "";
        Rows.Remove(row);
        _ = _rotation.SetMixAsync(s =>
        {
            s.OwnSources = [.. s.OwnSources.Where(o => o.Id != row.Source.Id)];
            s.SourcesOff = Without(s.SourcesOff, row);
        });
        Summarize();
    }

    /// <summary>Asks a source now. False if it didn't answer.</summary>
    public async Task<bool> AskAsync(SourceRow row)
    {
        var answered = false;
        row.IsChecking = true;
        await Work.Run(async () => answered = await _sources.AskAsync(row.Source, _closed) is not null);
        row.IsChecking = false;
        return answered;
    }

    public void OpenPage(SourceRow row) => Work.Open(new Uri(_sources.PageFor(row.Source)));

    /// <summary>What a source offered last time.</summary>
    public Task<IReadOnlyList<Photo>> PhotosAsync(SourceRow row) => Task.Run(() => _sources.Status(row.Source).Photos ?? []);

    [RelayCommand]
    private async Task CheckAsync()
    {
        HashSet<string> silent = [];
        foreach (var row in Rows.Where(r => r.IsOn).ToArray())
        {
            // When a site doesn't answer for one source, it won't for the next one either.
            if (!_closed.IsCancellationRequested && !silent.Contains(row.Source.Site) && !await AskAsync(row))
            {
                silent.Add(row.Source.Site);
            }
        }
    }

    private SourceRow Row(PhotoSource source) => new(source, _sources.IsOn(source.Id), this);

    private void KeepOne() => Note = $"Keep at least one on, or turn off {Name} in your photo mix.";

    private void Summarize()
    {
        var on = Rows.Where(r => r.IsOn).ToArray();
        var photos = on.Sum(r => r.Photos);
        var silent = on.Count(r => r.HasProblem);
        Summary = string.Join(" · ", new[]
        {
            _rotation.Settings.Categories.Contains(Category) ? null : "Not in your mix",
            on.Length < Rows.Count ? $"{on.Length} of {Rows.Count} sources" : Rows.Count == 1 ? "1 source" : $"{Rows.Count} sources",
            photos == 0 ? null : photos == 1 ? "1 photo" : $"{photos:N0} photos",
            silent == 0 ? null : $"{silent} not answering",
        }.OfType<string>());
    }

    private static IReadOnlyList<string> Without(IReadOnlyList<string> ids, SourceRow row) => [.. ids.Where(id => id != row.Source.Id)];
}
