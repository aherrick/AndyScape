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
    private readonly Action<SourceGroup> _remove;
    private readonly CancellationToken _closed;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private bool _isPuttingBack;

    /// <param name="category">Whose sources these are.</param>
    /// <param name="rotation">Uses the sources.</param>
    /// <param name="sources">Asks the sources.</param>
    /// <param name="checker">Tries out new ones.</param>
    /// <param name="remove">Takes this off the page.</param>
    /// <param name="closed">Stops the questions still open when the page goes away.</param>
    public SourceGroup(string category, RotationService rotation, SourceLists sources, SourceChecker checker, Action<SourceGroup> remove, CancellationToken closed)
    {
        Category = category;
        _rotation = rotation;
        _sources = sources;
        _checker = checker;
        _remove = remove;
        _closed = closed;
        (Name, Icon) = CategoryLook.For(category);
        Summary = "";
        Note = "";
        Rows = [.. sources.All.Where(s => s.Category == category).Select(Row)];
        Hidden = new("Hidden photos", rotation, p => p.Category == category);
        Hidden.PropertyChanged += (_, _) => Summarize();
        _ = RefreshAsync();
    }

    public string Category { get; }

    public string Name { get; }

    /// <summary>One the user added, so they can remove it too.</summary>
    public bool IsOwn => !PhotoCategory.Shipped.Contains(Category);

    public Geometry Icon { get; }

    public string CheckName => $"Check the sources for {Name} now";

    public string AddName => $"Add a source for {Name}";

    public string RemoveName => $"Remove {Name} and its sources";

    public ObservableCollection<SourceRow> Rows { get; }

    public HiddenList Hidden { get; }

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
        cancellationToken.ThrowIfCancellationRequested();
        if (source is null)
        {
            return problem;
        }

        Note = "";
        _ = _rotation.SetMixAsync(s =>
        {
            s.OwnSources = [.. s.OwnSources, source];
            if (Rows.Count == 0)
            {
                // It's a new category, and that starts switched on.
                s.Categories = [.. s.Categories, Category];
            }
        });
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
    private void RemoveCategory()
    {
        var settings = _rotation.Settings;
        if (settings.Categories.All(c => c == Category) && !settings.Folders.Any(f => f.Enabled))
        {
            Note = "Turn on something else in your photo mix first.";
            return;
        }

        _ = _rotation.SetMixAsync(s =>
        {
            s.Categories = [.. s.Categories.Where(c => c != Category)];
            s.OwnSources = [.. s.OwnSources.Where(o => o.Category != Category)];
            s.SourcesOff = [.. s.SourcesOff.Except(Rows.Select(r => r.Source.Id))];
        });
        _remove(this);
    }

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

    private void KeepOne() => Note = IsOwn ? "Keep at least one on, or remove the category." : $"Keep at least one on, or turn off {Name} in your photo mix.";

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
            Hidden.Any ? $"{Hidden.Rows.Count:N0} hidden" : null,
            silent == 0 ? null : $"{silent} not answering",
        }.OfType<string>());
    }

    private static IReadOnlyList<string> Without(IReadOnlyList<string> ids, SourceRow row) => [.. ids.Where(id => id != row.Source.Id)];
}
