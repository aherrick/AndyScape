using System.Runtime.InteropServices;
using AndyScape.Models;
using AndyScape.Providers;

namespace AndyScape.Services;

/// <summary>Why a change didn't happen.</summary>
public enum Trouble
{
    NoPhoto,
    NoDarkPhoto,
    WindowsRefused,
}

/// <summary>
/// Changes the photo on time and keeps two more ready. It sleeps between changes: one timer set for the next change, no
/// polling. The timer and Next change the photo the same way, one at a time.
/// </summary>
public sealed class RotationService : IDisposable
{
    /// <summary>The hours when day and night begin.</summary>
    public const int Morning = 7, Evening = 19;

    private const int Ahead = 2;
    private const int Attempts = 6;
    private const int Tries = 30;
    private const int DarkOnDisk = 10;
    private static readonly TimeSpan[] Retries = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30)];

    private readonly SettingsService _store;
    private readonly PhotoPicker _picker;
    private readonly ImageCacheService _cache;
    private readonly LocalPhotos _own;
    private readonly PhotoHistory _history;
    private readonly IWallpaperService _wallpaper;
    private readonly TimeProvider _clock;

    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly SemaphoreSlim _downloading = new(1, 1);
    private readonly SemaphoreSlim _locking = new(1, 1);
    private readonly Lock _filling = new();
    private CancellationTokenSource _work = new();
    private CancellationTokenSource _search = new();
    private Task _fill = Task.CompletedTask;
    private bool _fillsNext;
    private Task _follow = Task.CompletedTask;
    private ITimer? _timer;
    private int _failures;

    // The last photo that had to come from the internet didn't.
    private bool _isOffline;

    public RotationService(SettingsService store, PhotoPicker picker, ImageCacheService cache, LocalPhotos own, PhotoHistory history, IWallpaperService wallpaper, TimeProvider clock)
    {
        _store = store;
        _picker = picker;
        _cache = cache;
        _own = own;
        _history = history;
        _wallpaper = wallpaper;
        _clock = clock;

        if (IsRotating && State.Baseline.Count == 0)
        {
            // Up to version 1.0.9 the first photo was only a preview, and the desktop was left alone until the user said so.
            State.Current = null;
        }

        // A new copy starts by finding a photo.
        IsBusy = IsRotating && State.Current is null;
        if (Settings.Hidden is { } ids)
        {
            Settings.HiddenPhotos = [.. picker.Find(ids)];
            Settings.Hidden = null;
            store.SaveSettings();
        }
    }

    /// <summary>Raised after anything shown to the user may have changed. Can come from any thread.</summary>
    public event Action? Changed;

    public Photo? Current => State.Current;

    public PauseReason Pause => State.Pause;

    public DateTimeOffset? NextChange => State.NextChangeUtc;

    /// <summary>A photo is being fetched or applied right now.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Why the last change didn't happen, or null if it did.</summary>
    public Trouble? Problem { get; private set; }

    public Settings Settings => _store.Settings;

    /// <summary>The picture now on the desktop when the user chose their own.</summary>
    public string? DesktopPath => _wallpaper.GetPaths()?.FirstOrDefault(p => p.Length > 0);

    /// <summary>Each photo goes on the lock screen too.</summary>
    public bool UsesLockScreen => State.LockScreen is not null;

    /// <summary>What's now going on in the background, for tests to wait on.</summary>
    internal Task Filling => Task.WhenAll(_fill, _follow, _history.Copying);

    private RotationState State => _store.State;

    private bool IsRotating => State.Pause == PauseReason.None;

    /// <summary>Only dark photos are wanted right now.</summary>
    private bool WantsDark => _clock.GetLocalNow().Hour is < Morning or >= Evening ? Settings.DarkAtNight : Settings.DarkByDay;

    /// <summary>Picks up where the last run left off. A change missed meanwhile happens once, now.</summary>
    public async Task InitializeAsync()
    {
        await _own.SetFoldersAsync(Settings.Folders);
        State.Upcoming = [.. State.Upcoming.Where(p => File.Exists(p.FilePath) && _picker.Suits(p))];
        if (State.Current is not { } photo)
        {
            // What's on the desktop makes way for the first photo. If another background is chosen before that comes, it stays.
            KeepDesktop();
            await CatchUpAsync();
            return;
        }

        if (_history.Photos.Count == 0)
        {
            // Up to version 1.0.11 only the IDs were kept.
            _history.Add(photo);
        }

        await WakeAsync();
        if (State.LockScreen is "")
        {
            // Up to version 1.0.4 the lock screen was left alone, so after an update it doesn't have the photo yet.
            _follow = FollowOnLockScreenAsync();
        }
    }

    public Task NextAsync() => IsBusy ? Task.CompletedTask : ChangeAsync();

    /// <summary>Puts an earlier photo back on the desktop, for one full interval. False if it can't be had anymore.</summary>
    public async Task<bool> ShowAgainAsync(Photo photo)
    {
        await _changing.WaitAsync();
        try
        {
            IsBusy = true;
            Changed?.Invoke();
            if (await _cache.DownloadAsync(photo, _work.Token) is not { } ready || !File.Exists(ready.FilePath) || !await ApplyAsync(ready))
            {
                return false;
            }

            // Someone chose it, so it may stay, however light it is.
            Follow(ready with { IsForNight = WantsDark });
            return true;
        }
        catch (OperationCanceledException)
        {
            // The rotation was paused before the photo was here.
            return false;
        }
        finally
        {
            IsBusy = false;
            _store.SaveState();
            _changing.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>Never shows a photo again. If it's the one showing, the next one comes right away.</summary>
    public Task HideAsync(Photo photo)
    {
        Settings.HiddenPhotos = [.. Settings.HiddenPhotos.Where(p => p.Id != photo.Id), photo];
        _store.SaveSettings();
        Changed?.Invoke();
        return IsBusy || photo.Id != State.Current?.Id ? Task.CompletedTask : Task.Run(() => ChangeAsync());
    }

    /// <summary>Lets a hidden photo come again, like any other.</summary>
    public Task UnhideAsync(Photo photo) => SetMixAsync(s => s.HiddenPhotos = [.. s.HiddenPhotos.Where(p => p.Id != photo.Id)]);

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

    /// <summary>
    /// Keeps what's on the desktop, whoever chose it, for one full interval. The next photo only comes right away if there was
    /// none yet, or if only dark ones are wanted and ours is too light.
    /// </summary>
    public async Task ResumeAsync()
    {
        await UpdateAsync(() =>
        {
            KeepDesktop();
            State.Pause = PauseReason.None;
            Problem = null;
            Schedule(Interval);
        });
        await CatchUpAsync();
    }

    public Task SetIntervalAsync(int minutes)
    {
        Settings.IntervalMinutes = minutes;
        _store.SaveSettings();
        return UpdateAsync(Reschedule);
    }

    /// <summary>When only dark photos come. If that's now and the one showing is too light, the next one comes right away.</summary>
    public Task SetDarkAsync(bool atNight, bool byDay)
    {
        Settings.DarkAtNight = atNight;
        Settings.DarkByDay = byDay;
        _store.SaveSettings();
        return Task.Run(async () =>
        {
            await UpdateAsync(Reschedule);
            await CatchUpAsync();
        });
    }

    /// <summary>
    /// Puts each photo on the lock screen too, or leaves that alone from now on. False when Windows didn't go along, or shows a
    /// slideshow there anyway.
    /// </summary>
    public async Task<bool> UseLockScreenAsync(bool on)
    {
        await UpdateAsync(() => State.LockScreen = on ? "" : null);
        if (!on)
        {
            return true;
        }

        var follow = FollowOnLockScreenAsync();
        _follow = follow;
        if (await follow)
        {
            return true;
        }

        await UpdateAsync(() => State.LockScreen = null);
        return false;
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
        await CatchUpAsync();
    }

    /// <summary>The internet is back: catch up if a change was waiting for it.</summary>
    public Task ReconnectedAsync()
    {
        if (_failures > 0 && IsRotating)
        {
            return UpdateAsync(() => Schedule(TimeSpan.Zero));
        }

        Fill();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Windows says the background may have changed. If someone chose another one, theirs stays. If it's another virtual
    /// desktop that came to the front, the current photo goes there too.
    /// </summary>
    public async Task DesktopChangedAsync()
    {
        if (!IsRotating)
        {
            if (State.Pause == PauseReason.DesktopChanged)
            {
                // Someone's own background is what's shown, and it may be another one now.
                Changed?.Invoke();
            }

            return;
        }

        await _changing.WaitAsync();
        try
        {
            if (!PauseIfDesktopChanged())
            {
                if (!IsBehind())
                {
                    return;
                }

                await ApplyAsync(State.Current!);
            }

            _store.SaveState();
        }
        finally
        {
            _changing.Release();
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        _work.Cancel();
        _timer?.Dispose();
    }

    private TimeSpan Interval => TimeSpan.FromMinutes(Settings.IntervalMinutes);

    private IEnumerable<Photo> InUse => State.Upcoming.Prepend(State.Current).OfType<Photo>();

    /// <summary>
    /// Photos shown before that are still on disk, the latest first. The user's own are left out: they get their turn without
    /// internet anyway, and a network drive may take long to say that it's gone.
    /// </summary>
    private IEnumerable<Photo> OnDisk => _history.Photos.Select(s => s.Photo).Where(p => !p.IsOwn && _picker.Suits(p) && File.Exists(p.FilePath));

    /// <summary>
    /// There's no photo yet, or only dark ones are wanted and the one showing is too light. What the user chose stays until the next
    /// change, however light it is: a photo they brought back, or a background of their own.
    /// </summary>
    private bool NeedsChange => IsRotating && (State.Current is not { } photo || (WantsDark && !photo.IsForNight && !Brightness.IsDark(photo.Brightness) && IsShowing));

    /// <summary>The current photo is on the desktop, rather than one the user chose and wanted to keep.</summary>
    private bool IsShowing => State.Baseline.Any(p => IsSame(p, State.Current?.FilePath));

    /// <summary>The timer went off, so it's time for the next photo, unless something came up.</summary>
    private bool IsDue()
    {
        // Timers are often a few milliseconds early, or Next was clicked just now. Then it's set again for the rest.
        if (_clock.GetUtcNow() < State.NextChangeUtc)
        {
            SetTimer();
            return false;
        }

        // By now, the rotation may have been paused.
        return IsRotating && !PauseIfDesktopChanged();
    }

    /// <param name="when">Asked when it's this change's turn. Without it, the change is what the user wants in any case.</param>
    private async Task ChangeAsync(Func<bool>? when = null)
    {
        await _changing.WaitAsync();
        try
        {
            if (when?.Invoke() == false)
            {
                return;
            }

            IsBusy = true;
            Problem = null;
            Changed?.Invoke();
            var stop = _work.Token;
            var photo = await TakeNextAsync(stop) ?? await TakeFromDiskAsync(stop);
            var isBackup = photo is null;
            photo ??= await TakeBackupAsync(stop);

            // It may have taken a while to download, and meanwhile someone paused the rotation or chose another background.
            if (stop.IsCancellationRequested || (when is not null && PauseIfDesktopChanged()))
            {
                return;
            }

            if (photo is null)
            {
                NothingToShow();
                return;
            }

            if (!await ApplyAsync(photo))
            {
                // To the back of the line, in case it's this photo that Windows has trouble with.
                State.Upcoming = [.. State.Upcoming, photo];
                Schedule(Interval);
                return;
            }

            Follow(photo, isBackup);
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
    }

    /// <summary>What follows once a photo is on the desktop.</summary>
    /// <param name="photo">The one that is.</param>
    /// <param name="isBackup">It's only there for want of another, so the next try comes soon.</param>
    private void Follow(Photo photo, bool isBackup = false)
    {
        // The desktop shows our photo again, so a pause for someone else's becomes an ordinary one.
        State.Pause = State.Pause == PauseReason.DesktopChanged ? PauseReason.User : State.Pause;
        State.Current = photo;
        State.Upcoming = [.. State.Upcoming.Where(p => p.Id != photo.Id)];
        _failures = 0;
        Log.Write($"{photo.Id} is on the desktop, brightness {photo.Brightness}: {photo.Title}");
        _history.Add(photo);
        if (isBackup)
        {
            NothingToShow();
        }
        else
        {
            Schedule(Interval);
        }

        Fill();
        _follow = FollowOnLockScreenAsync();
    }

    /// <summary>The first photo comes, or a dark one if that's wanted by now. Otherwise the ones for later are made ready.</summary>
    private async Task CatchUpAsync()
    {
        if (NeedsChange)
        {
            // Asked again when it's this one's turn, since Windows often reports waking up more than once.
            await ChangeAsync(() => NeedsChange && !PauseIfDesktopChanged());
        }
        else
        {
            Fill();
        }
    }

    private async Task FollowMixAsync()
    {
        await _own.SetFoldersAsync(Settings.Folders);
        await UpdateAsync(() => State.Upcoming = [.. State.Upcoming.Where(_picker.Suits)]);

        // If there was no photo at all, there may be one now.
        await CatchUpAsync();
    }

    private async Task<Photo?> TakeNextAsync(CancellationToken stop)
    {
        while (State.Upcoming is [var ready, ..])
        {
            State.Upcoming = [.. State.Upcoming.Skip(1)];
            if (File.Exists(ready.FilePath) && Suits(ready))
            {
                return ready;
            }
        }

        // What's wanted may change while a photo downloads, so check again before using it.
        for (var tries = 0; tries < 3; tries++)
        {
            if (await PrepareAsync(isAwaited: true, stop) is not { } photo)
            {
                return null;
            }

            if (Suits(photo))
            {
                return photo;
            }
        }

        return null;
    }

    /// <summary>
    /// When no new photo can be had, such as without internet, those still on disk come again. The one shown longest ago is first, so
    /// they all get their turn.
    /// </summary>
    private async Task<Photo?> TakeFromDiskAsync(CancellationToken stop)
    {
        var wantsDark = WantsDark;
        foreach (var photo in OnDisk.Reverse().Where(p => p.Id != State.Current?.Id && (!wantsDark || Brightness.IsDark(p.Brightness))))
        {
            if (await _cache.DownloadAsync(photo, stop) is { } ready)
            {
                Log.Write("No new photo could be had, so one that's still on disk comes again.");
                return ready with { IsForNight = wantsDark };
            }
        }

        return null;
    }

    /// <summary>
    /// The dark photo that comes with the app, in place of one that's too light. Null if a dark one is showing already, which may as
    /// well stay, or if the user hid this one.
    /// </summary>
    private async Task<Photo?> TakeBackupAsync(CancellationToken stop)
    {
        var hasDark = IsShowing && Brightness.IsDark(State.Current!.Brightness) && !IsHidden(State.Current);
        if (!WantsDark || hasDark || IsHidden(NasaProvider.DarkPhoto))
        {
            return null;
        }

        return await _cache.DownloadAsync(NasaProvider.DarkPhoto, stop) is { } photo ? photo with { IsForNight = true } : null;
    }

    private bool IsHidden(Photo photo) => Settings.HiddenPhotos.Any(p => p.Id == photo.Id);

    /// <summary>
    /// Whether a photo may come next, which can have changed since it was picked. Those picked for being dark aren't for when any
    /// photo will do.
    /// </summary>
    private bool Suits(Photo photo) => _picker.Suits(photo) && (WantsDark ? Brightness.IsDark(photo.Brightness) : !photo.IsForNight);

    /// <summary>Finds a photo that hasn't been shown lately and puts it on disk. Null when none could be had in time.</summary>
    /// <param name="isAwaited">The photo is wanted now, rather than for later.</param>
    /// <param name="stop">Ends it at once.</param>
    private async Task<Photo?> PrepareAsync(bool isAwaited, CancellationToken stop)
    {
        try
        {
            if (isAwaited)
            {
                // What's loading in the background makes way, and so does what was next in line. It goes on after the change.
                do
                {
                    await _search.CancelAsync();
                }
                while (!await _downloading.WaitAsync(100, stop));
            }
            else
            {
                await _downloading.WaitAsync(stop);
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            _search = new CancellationTokenSource();
            var wantsDark = WantsDark;

            // Some sites can take half a minute for each answer, which only matters if someone is waiting.
            var photo = await InTimeAsync(isAwaited ? TimeSpan.FromSeconds(45) : TimeSpan.FromMinutes(5), time => FindAsync(wantsDark, isAwaited, time), stop);
            if (photo is null && wantsDark)
            {
                photo = await InTimeAsync(isAwaited ? TimeSpan.FromSeconds(15) : TimeSpan.FromMinutes(5), FindEarlierAsync, stop);
            }

            _store.SaveBrightness();
            return photo is null ? null : photo with { IsForNight = wantsDark };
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

    /// <summary>What was found, or null if it took too long.</summary>
    private async Task<Photo?> InTimeAsync(TimeSpan limit, Func<CancellationToken, Task<Photo?>> find, CancellationToken stop)
    {
        using var time = new CancellationTokenSource(limit, _clock);
        using var any = CancellationTokenSource.CreateLinkedTokenSource(stop, time.Token, _search.Token);
        try
        {
            return await find(any.Token);
        }
        catch (OperationCanceledException) when (time.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Any photo, or a dark one if only those are wanted. Some mixes have few of them, such as tropical beaches, so this gives up
    /// after a number of tries. One that's too light never takes its place.
    /// </summary>
    private async Task<Photo?> FindAsync(bool wantsDark, bool isAwaited, CancellationToken cancellationToken)
    {
        if (State.Current is null && _store.History.Count == 0 && Suits(NasaProvider.FirstPhoto)
            && await _cache.DownloadAsync(NasaProvider.FirstPhoto, cancellationToken) is { } first)
        {
            return first;
        }

        // Those already known to be too light needn't be tried again.
        var skip = wantsDark ? _cache.UnusableOrLight : _cache.Unusable;
        var (failures, light) = (0, 0);
        await foreach (var candidate in _picker.CandidatesAsync([.. InUse], [.. skip], [.. _store.History], isAwaited, cancellationToken))
        {
            if (_isOffline && OnDisk.Any(p => p.Id == candidate.Id))
            {
                // Those come without internet too, but each in turn. Here, a category with few photos would soon bring one again.
                continue;
            }

            // The user's own cost nothing to measure. For others that takes a small download, so only if it matters.
            var photo = wantsDark || candidate.IsOwn ? await _cache.MeasureAsync(candidate, cancellationToken) : candidate;
            if (wantsDark && photo is not null && !Brightness.IsDark(photo.Brightness))
            {
                // The categories shown last come last, and at night those are the ones with dark photos. So each gets its turn.
                if (++light >= Math.Max(Tries, _picker.Round))
                {
                    break;
                }
            }
            else if (photo is not null && await _cache.DownloadAsync(photo, cancellationToken) is { } ready)
            {
                _isOffline = _isOffline && ready.IsOwn;
                return ready;
            }
            else if (!_cache.Unusable.Contains(candidate.Id))
            {
                // A photo of the wrong shape costs a moment. Several real failures mean the internet is the trouble.
                _isOffline = true;
                if (++failures == Attempts)
                {
                    break;
                }
            }
        }

        if (light > 0)
        {
            Log.Write($"None of {light} photos was dark enough.");
        }

        return null;
    }

    /// <summary>
    /// A dark photo from the history, the one from longest ago. In a week or two, every dark one may have been shown. All that's new
    /// is then too light, and there can be over a thousand of those to go through.
    /// </summary>
    private async Task<Photo?> FindEarlierAsync(CancellationToken cancellationToken)
    {
        HashSet<string> skip = [.. InUse.Select(p => p.Id), .. _cache.UnusableOrLight];
        var dark = _history.Photos.Select(s => s.Photo).Where(p => Brightness.IsDark(p.Brightness) && _picker.Suits(p) && !skip.Contains(p.Id));
        foreach (var photo in dark.Reverse().Take(Attempts))
        {
            if (await _cache.DownloadAsync(photo, cancellationToken) is { } ready && Brightness.IsDark(ready.Brightness) && File.Exists(ready.FilePath))
            {
                return ready;
            }
        }

        return null;
    }

    /// <summary>Tops up the photos waiting, in the background. Does nothing once enough are ready.</summary>
    private void Fill()
    {
        lock (_filling)
        {
            // One that hasn't begun will do. One that has may not notice what's missing now.
            if (State.Pause == PauseReason.None && !_fillsNext)
            {
                _fillsNext = true;
                var (before, stop) = (_fill, _work.Token);
                _fill = Task.Run(async () =>
                {
                    await before;
                    lock (_filling)
                    {
                        _fillsNext = false;
                    }

                    await FillAsync(stop);
                });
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
        while (State.Upcoming.Count(Suits) < Ahead && !stop.IsCancellationRequested)
        {
            if (await PrepareAsync(isAwaited: false, stop) is not { } photo)
            {
                break;
            }

            var added = false;
            await UpdateAsync(() =>
            {
                // Something else may have become current or been switched off while this one downloaded.
                if (!stop.IsCancellationRequested && Suits(photo) && photo.Id != State.Current?.Id && State.Upcoming.All(p => p.Id != photo.Id))
                {
                    State.Upcoming = [.. State.Upcoming, photo];
                    added = true;
                }
            });
            if (!added && Suits(photo))
            {
                break;
            }
        }

        // By evening the latest photos may all be light, so some dark ones are kept for a night without internet.
        var dark = Settings.DarkAtNight || Settings.DarkByDay ? OnDisk.Where(p => Brightness.IsDark(p.Brightness)).Take(DarkOnDisk) : [];

        // A virtual desktop whose photo is gone would turn black the next time Windows starts.
        _cache.Clean([.. InUse.Select(p => p.FilePath), .. State.Baseline, .. State.AllDesktops], dark.Select(p => p.FilePath));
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
            State.Baseline = _wallpaper.GetPaths() ?? [photo.FilePath!];
            State.AllDesktops = _wallpaper.GetAllPaths();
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

    /// <summary>
    /// Puts the current photo on the lock screen too, if the user wants that. If something else was chosen for it in Windows, that
    /// stays. The desktop doesn't wait for this, since Windows can take a few seconds.
    /// </summary>
    /// <returns>False when Windows shows something else there, or didn't take the photo.</returns>
    private async Task<bool> FollowOnLockScreenAsync()
    {
        await _locking.WaitAsync();
        try
        {
            if (State.Pause == PauseReason.DesktopChanged || State.LockScreen is not { } last || State.Current?.FilePath is not { } photo)
            {
                return true;
            }

            string? now = null;
            if (last.Length == 0 || _wallpaper.GetLockScreen() == last)
            {
                await _wallpaper.SetLockScreenAsync(photo);
                now = _wallpaper.GetLockScreen();
            }

            if (now is null)
            {
                Log.Write("Windows shows something else on the lock screen, so that's left alone from now on.");
            }

            // The user may have switched it off in the meantime.
            await UpdateAsync(() => State.LockScreen = UsesLockScreen ? now : null);
            return now is not null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The next photo may do better.
            Log.Write($"The lock screen couldn't be changed: {e.Message}");
            return false;
        }
        finally
        {
            _locking.Release();
        }
    }

    /// <summary>What's on the desktop now is fine. Only what's chosen from here on counts as a change by someone else.</summary>
    private void KeepDesktop()
    {
        State.Baseline = _wallpaper.GetPaths() ?? State.Baseline;
        State.AllDesktops = _wallpaper.GetAllPaths();
    }

    private void NothingToShow()
    {
        // A folder with a single photo has nothing to change to, and that's fine.
        if (Settings.Categories.Count == 0 && _own.Any && State.Current is { } only && _picker.Suits(only) && (!WantsDark || Brightness.IsDark(only.Brightness)))
        {
            Schedule(Interval);
            return;
        }

        Problem = WantsDark ? Trouble.NoDarkPhoto : Trouble.NoPhoto;
        Schedule(Retries[Math.Min(_failures++, Retries.Length - 1)]);
    }

    private bool PauseIfDesktopChanged()
    {
        if (FindNew() is not [_, ..] paths || paths.Any(IsOnAnotherDesktop))
        {
            return false;
        }

        Log.Write($"The background was changed outside AndyScape, so rotation is paused: {string.Join(", ", paths)}");
        State.Pause = PauseReason.DesktopChanged;
        State.NextChangeUtc = null;
        SetTimer();
        return true;
    }

    /// <summary>
    /// The virtual desktop in front still has an earlier background. After a resume that's fine until the next change, since
    /// the user's own choice is being kept.
    /// </summary>
    private bool IsBehind() => IsShowing && FindNew().Any(IsOnAnotherDesktop);

    /// <summary>What's on the desktop now but wasn't after our last change. Nothing, as long as we don't know what was there.</summary>
    private string[] FindNew() =>
        IsRotating && State.Baseline.Count > 0 && _wallpaper.GetPaths() is { } paths ? [.. paths.Where(p => !IsSame(p, State.Current?.FilePath) && !State.Baseline.Any(b => IsSame(b, p)))] : [];

    /// <summary>It was on some virtual desktop all along, so nobody chose it just now. That desktop came to the front.</summary>
    private bool IsOnAnotherDesktop(string path) => State.AllDesktops.Any(p => IsSame(p, path));

    private static bool IsSame(string path, string? other) => path.Equals(other, StringComparison.OrdinalIgnoreCase);

    private void Schedule(TimeSpan wait)
    {
        State.NextChangeUtc = IsRotating ? _clock.GetUtcNow() + wait : null;
        SetTimer();
    }

    /// <summary>For other settings. If no photo could be had, the next try comes sooner than the interval, so that one stays.</summary>
    private void Reschedule()
    {
        if (Problem == Trouble.NoDarkPhoto && !WantsDark)
        {
            // Any photo will do again.
            Problem = null;
        }

        if (Problem is Trouble.NoPhoto or Trouble.NoDarkPhoto)
        {
            SetTimer();
        }
        else
        {
            Schedule(Interval);
        }
    }

    /// <summary>When the next day or night begins, by the clocks here.</summary>
    private DateTimeOffset NextDayOrNight()
    {
        var now = _clock.GetLocalNow();
        var next = now.Date.AddHours(now.Hour < Morning ? Morning : now.Hour < Evening ? Evening : Morning + 24);

        // Twice a year, the clocks change before that.
        return new DateTimeOffset(next, _clock.LocalTimeZone.GetUtcOffset(next)).ToUniversalTime();
    }

    private void SetTimer()
    {
        _timer?.Dispose();
        _timer = null;
        if (IsRotating && State.NextChangeUtc is { } next)
        {
            var now = _clock.GetUtcNow();
            var longest = Interval > Retries[^1] ? Interval : Retries[^1];
            if (next - now > longest)
            {
                // The clock was set back in the meantime, perhaps by years.
                next = now + longest;
            }

            if (Settings.DarkAtNight != Settings.DarkByDay && NextDayOrNight() < next)
            {
                // The night gets a dark photo and the day any, even if they change only once a day.
                next = NextDayOrNight();
            }

            State.NextChangeUtc = next;
            _timer = _clock.CreateTimer(_ => _ = ChangeAsync(IsDue), null, next > now ? next - now : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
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
