using System.Runtime.InteropServices;
using AndyScape.Models;
using AndyScape.Providers;

namespace AndyScape.Services;

/// <summary>Why a change didn't happen.</summary>
public enum Trouble
{
    NoPhoto,
    WindowsRefused,
}

/// <summary>
/// Changes the photo on time and keeps two more ready. It sleeps between changes: one timer set for the next change, no
/// polling. The timer, Next and Start all change the photo the same way, one at a time.
/// </summary>
public sealed class RotationService : IDisposable
{
    private const int Ahead = 2;
    private const int HistoryLength = 100;
    private const int Attempts = 6;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan[] Retries = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30)];

    private readonly SettingsService _store;
    private readonly PhotoPicker _picker;
    private readonly ImageCacheService _cache;
    private readonly LocalPhotos _own;
    private readonly IWallpaperService _wallpaper;
    private readonly TimeProvider _clock;

    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly SemaphoreSlim _downloading = new(1, 1);
    private readonly Lock _fillGate = new();
    private CancellationTokenSource _work = new();
    private Task _fill = Task.CompletedTask;
    private ITimer? _timer;
    private int _failures;

    public RotationService(SettingsService store, PhotoPicker picker, ImageCacheService cache, LocalPhotos own, IWallpaperService wallpaper, TimeProvider clock)
    {
        _store = store;
        _picker = picker;
        _cache = cache;
        _own = own;
        _wallpaper = wallpaper;
        _clock = clock;
    }

    /// <summary>Raised after anything shown to the user may have changed. Can come from any thread.</summary>
    public event Action? Changed;

    public Photo? Current => State.Current;

    public bool Started => State.Started;

    public PauseReason Pause => State.Pause;

    public DateTimeOffset? NextChange => State.NextChangeUtc;

    /// <summary>A photo is being fetched or applied right now.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Why the last change didn't happen, or null if it did.</summary>
    public Trouble? Problem { get; private set; }

    public Settings Settings => _store.Settings;

    /// <summary>The picture now on the desktop when the user chose their own.</summary>
    public string? DesktopPath => _wallpaper.GetPaths()?.FirstOrDefault(p => p.Length > 0);

    /// <summary>The background download now running, for tests to wait on.</summary>
    internal Task Filling => _fill;

    private RotationState State => _store.State;

    private bool IsRotating => State.Started && State.Pause == PauseReason.None;

    /// <summary>Picks up where the last run left off. A change missed meanwhile happens once, now.</summary>
    public async Task InitializeAsync()
    {
        await _own.SetFoldersAsync(Settings.Folders);
        State.Upcoming.RemoveAll(p => !File.Exists(p.FilePath) || !_picker.Suits(p));
        if (!State.Started && !File.Exists(State.Current?.FilePath))
        {
            State.Current = null;
            await ChangeAsync(scheduled: false);
            return;
        }

        SetTimer();
        Fill();
    }

    /// <summary>Puts the previewed photo on the desktop and begins rotating.</summary>
    public async Task StartAsync()
    {
        await _changing.WaitAsync();
        try
        {
            if (State.Started || State.Current is not { } photo || !await ApplyAsync(photo))
            {
                return;
            }

            State.Started = true;
            State.Pause = PauseReason.None;
            Schedule(Interval);
            _store.SaveState();
        }
        finally
        {
            _changing.Release();
            Changed?.Invoke();
        }

        Fill();
    }

    /// <summary>The next photo: on the desktop once started, before that only in the preview.</summary>
    public Task NextAsync() => IsBusy ? Task.CompletedTask : ChangeAsync(scheduled: false);

    public async Task PauseAsync()
    {
        await StopWorkAsync();
        await UpdateAsync(() =>
        {
            State.Pause = PauseReason.User;
            State.NextChangeUtc = null;
            SetTimer();
        });
    }

    /// <summary>Keeps what's on the desktop, whoever chose it, for one full interval.</summary>
    public async Task ResumeAsync()
    {
        await UpdateAsync(() =>
        {
            State.Baseline = _wallpaper.GetPaths() ?? State.Baseline;
            State.Pause = PauseReason.None;
            Problem = null;
            Schedule(Interval);
        });
        Fill();
    }

    public Task SetIntervalAsync(int minutes)
    {
        Settings.IntervalMinutes = minutes;
        _store.SaveSettings();
        return UpdateAsync(() =>
        {
            if (IsRotating)
            {
                Schedule(Interval);
            }
        });
    }

    /// <summary>
    /// Changes the categories, folders or sources. Photos waiting that no longer belong are dropped; the current one stays.
    /// </summary>
    public Task SetMixAsync(Action<Settings> change)
    {
        // Saved before anything slow, so quick clicks stay in order. What follows goes by the settings of that moment.
        change(Settings);
        _store.SaveSettings();
        return Task.Run(FollowMixAsync);
    }

    /// <summary>After sleep or a clock change, the timer is set again. If the time has passed, the photo changes once.</summary>
    public async Task WakeAsync()
    {
        await DesktopChangedAsync();
        await UpdateAsync(SetTimer);
    }

    /// <summary>The internet is back: catch up if a change was waiting for it.</summary>
    public Task ReconnectedAsync()
    {
        if (_failures > 0 && IsRotating)
        {
            return UpdateAsync(() => Schedule(TimeSpan.Zero));
        }

        if (!State.Started && State.Current is null && !IsBusy)
        {
            return ChangeAsync(scheduled: false);
        }

        Fill();
        return Task.CompletedTask;
    }

    /// <summary>Windows says the background may have changed. If someone else changed it, their choice stays.</summary>
    public Task DesktopChangedAsync() => IsRotating ? UpdateAsync(() => PauseIfDesktopChanged()) : Task.CompletedTask;

    public void Dispose()
    {
        _work.Cancel();
        _timer?.Dispose();
    }

    private TimeSpan Interval => TimeSpan.FromMinutes(Settings.IntervalMinutes);

    private IEnumerable<Photo> InUse => State.Upcoming.Prepend(State.Current).OfType<Photo>();

    private async Task ChangeAsync(bool scheduled)
    {
        await _changing.WaitAsync();
        try
        {
            // By the time it's the timer's turn, Next may have been clicked or the rotation paused.
            if (scheduled && (!IsRotating || _clock.GetUtcNow() < State.NextChangeUtc || PauseIfDesktopChanged()))
            {
                return;
            }

            IsBusy = true;
            Problem = null;
            Changed?.Invoke();
            var stop = _work.Token;
            var photo = await TakeNextAsync(stop);
            if (stop.IsCancellationRequested)
            {
                return;
            }

            if (photo is null)
            {
                NothingToShow();
                return;
            }

            if (State.Started && !await ApplyAsync(photo))
            {
                // To the back of the line, in case it's this photo that Windows has trouble with.
                State.Upcoming.Add(photo);
                Schedule(Interval);
                return;
            }

            // The desktop shows our photo again, so a pause for someone else's becomes an ordinary one.
            State.Pause = State.Pause == PauseReason.DesktopChanged ? PauseReason.User : State.Pause;
            State.Current = photo;
            _failures = 0;
            _store.History.Remove(photo.Id);
            _store.History.Add(photo.Id);
            _store.History.RemoveRange(0, Math.Max(0, _store.History.Count - HistoryLength));
            _store.SaveHistory();
            Schedule(Interval);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Whatever went wrong, the rotation must go on.
            Log.Write($"The change failed: {e}");
            NothingToShow();
        }
        finally
        {
            IsBusy = false;
            _store.SaveState();
            _changing.Release();
            Changed?.Invoke();
        }

        Fill();
    }

    private async Task FollowMixAsync()
    {
        await _own.SetFoldersAsync(Settings.Folders);
        await UpdateAsync(() => State.Upcoming.RemoveAll(p => !_picker.Suits(p)));
        if (!State.Started && State.Current is { } preview && !_picker.Suits(preview))
        {
            await ChangeAsync(scheduled: false);
        }
        else
        {
            Fill();
        }
    }

    private async Task<Photo?> TakeNextAsync(CancellationToken stop)
    {
        while (State.Upcoming is [var ready, ..])
        {
            State.Upcoming.RemoveAt(0);
            if (File.Exists(ready.FilePath) && _picker.Suits(ready))
            {
                return ready;
            }
        }

        // The mix may change while a photo downloads, so check again before using it.
        for (var tries = 0; tries < 3; tries++)
        {
            if (await PrepareAsync(stop) is not { } photo)
            {
                return null;
            }

            if (_picker.Suits(photo))
            {
                return photo;
            }
        }

        return null;
    }

    /// <summary>Finds a photo that hasn't been shown lately and puts it on disk. Null when none could be had in time.</summary>
    private async Task<Photo?> PrepareAsync(CancellationToken stop)
    {
        try
        {
            await _downloading.WaitAsync(stop);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            using var time = new CancellationTokenSource(Budget, _clock);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, time.Token);
            if (State.Current is null && _store.History.Count == 0 && Settings.Categories.Contains(PhotoCategory.Space)
                && await _cache.DownloadAsync(NasaProvider.FirstPhoto, either.Token) is { } first)
            {
                return first;
            }

            var failures = 0;
            await foreach (var candidate in _picker.CandidatesAsync([.. InUse], _cache.Unusable, [.. _store.History], either.Token))
            {
                if (candidate.IsOwn)
                {
                    return candidate;
                }

                if (await _cache.DownloadAsync(candidate, either.Token) is { } ready)
                {
                    return ready;
                }

                // A photo of the wrong shape costs a moment. Several real failures mean the internet is the trouble.
                if (!_cache.Unusable.Contains(candidate.Id) && ++failures == Attempts)
                {
                    break;
                }
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _downloading.Release();
        }
    }

    /// <summary>Tops up the photos waiting, in the background. Does nothing once enough are ready.</summary>
    private void Fill()
    {
        lock (_fillGate)
        {
            if (_fill.IsCompleted && State.Pause == PauseReason.None)
            {
                var stop = _work.Token;
                _fill = Task.Run(() => FillAsync(stop));
            }
        }
    }

    private async Task FillAsync(CancellationToken stop)
    {
        try
        {
            await FillUpAsync(stop);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Write($"Getting photos ready failed: {e}");
        }
    }

    private async Task FillUpAsync(CancellationToken stop)
    {
        while (State.Upcoming.Count < Ahead && !stop.IsCancellationRequested)
        {
            if (await PrepareAsync(stop) is not { } photo)
            {
                break;
            }

            var added = false;
            await UpdateAsync(() =>
            {
                // Something else may have become current or been switched off while this one downloaded.
                if (!stop.IsCancellationRequested && _picker.Suits(photo) && photo.Id != State.Current?.Id && State.Upcoming.All(p => p.Id != photo.Id))
                {
                    State.Upcoming.Add(photo);
                    added = true;
                }
            });
            if (!added && _picker.Suits(photo))
            {
                break;
            }
        }

        _cache.Clean(InUse);
    }

    private async Task StopWorkAsync()
    {
        var stopped = _work;
        _work = new CancellationTokenSource();
        await stopped.CancelAsync();
    }

    private async Task<bool> ApplyAsync(Photo photo)
    {
        try
        {
            await Task.Run(() => _wallpaper.Apply(photo.FilePath!));
            State.Baseline = _wallpaper.GetPaths() ?? [];
            Problem = null;
            return true;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            Log.Write($"Windows didn't accept {photo.FilePath}: {e.Message}");
            Problem = Trouble.WindowsRefused;
            return false;
        }
    }

    private void NothingToShow()
    {
        // A folder with a single photo has nothing to change to, and that's fine.
        if (Settings.Categories.Count == 0 && _own.Any)
        {
            Schedule(Interval);
            return;
        }

        Problem = Trouble.NoPhoto;
        Schedule(Retries[Math.Min(_failures++, Retries.Length - 1)]);
    }

    private bool PauseIfDesktopChanged()
    {
        if (!IsRotating || _wallpaper.GetPaths() is not { } paths || paths.All(IsOurs))
        {
            return false;
        }

        Log.Write($"The background was changed outside AndyScape, so rotation is paused: {string.Join(", ", paths)}");
        State.Pause = PauseReason.DesktopChanged;
        State.NextChangeUtc = null;
        SetTimer();
        return true;

        bool IsOurs(string path) => path.Equals(State.Current?.FilePath, StringComparison.OrdinalIgnoreCase) || State.Baseline.Contains(path, StringComparer.OrdinalIgnoreCase);
    }

    private void Schedule(TimeSpan wait)
    {
        State.NextChangeUtc = IsRotating ? _clock.GetUtcNow() + wait : null;
        SetTimer();
    }

    private void SetTimer()
    {
        _timer?.Dispose();
        _timer = null;
        if (IsRotating && State.NextChangeUtc is { } next)
        {
            var wait = next - _clock.GetUtcNow();
            _timer = _clock.CreateTimer(_ => _ = ChangeAsync(scheduled: true), null, wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task UpdateAsync(Action change)
    {
        await _changing.WaitAsync();
        try
        {
            change();
            _store.SaveState();
        }
        finally
        {
            _changing.Release();
        }

        Changed?.Invoke();
    }
}
