namespace MensaStudio.Core;

/// <summary>Result of a Session_File save.</summary>
/// <param name="Success">True when the Session_File was written (or there was nothing to write).</param>
/// <param name="Path">Full path of the Session_File, or empty when no Session is attached.</param>
/// <param name="Error">The failure, when <paramref name="Success"/> is false.</param>
public sealed record SaveOutcome(bool Success, string Path, Exception? Error);

/// <summary>A change of the save state reported by <see cref="SessionStore.SaveStatusChanged"/> (Req 11.5, 11.6).</summary>
public abstract record SaveStatus
{
    // Only the nested records below may derive from SaveStatus.
    private SaveStatus()
    {
    }

    /// <summary>Full path of the Session_File concerned.</summary>
    public abstract string Path { get; }

    /// <summary>A save succeeded after one or more failed saves: remove the error indicator (Req 11.6).</summary>
    public sealed record Saved(string FilePath) : SaveStatus
    {
        public override string Path => FilePath;
    }

    /// <summary>A save failed: show the error indicator; the next change retries (Req 11.5).</summary>
    public sealed record Failed(string FilePath, Exception Error) : SaveStatus
    {
        public override string Path => FilePath;
    }
}

/// <summary>
/// Schedules and performs saving of the Session_File (Req 11.1–11.6, 1.5, 1.9, 12.8, 15.7).
/// </summary>
/// <remarks>
/// <para>
/// Every change of the attached <see cref="Session"/> (or an explicit <see cref="MarkDirty"/>) (re)arms a one-shot
/// timer that fires at <c>min(now + 1 s, firstDirty + 5 s)</c>, so changes less than 1 s apart are combined
/// and no unsaved change waits more than 5 s (Req 11.1, 11.2). The save runs on the thread pool: it takes a
/// <see cref="Session.Snapshot"/>, writes the printed text to <c>MensaStudio.session.txt.tmp</c> durably and
/// replaces the Session_File with it, so a failed write leaves the previous content intact (Req 11.3).
/// Saves are serialized.
/// </para>
/// <para>
/// A failed save marks the store dirty again, sets <see cref="LastSaveFailed"/> and raises
/// <see cref="SaveStatus.Failed"/>, but does not re-arm; the next change retries (Req 11.5). The first
/// successful save after a failure raises <see cref="SaveStatus.Saved"/> (Req 11.6).
/// <see cref="SaveStatusChanged"/> is raised on a thread-pool thread.
/// </para>
/// </remarks>
public sealed class SessionStore : IAsyncDisposable
{
    /// <summary>Quiet period after the most recent change before a save starts (Req 11.1).</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1);

    /// <summary>Longest time an unsaved change may wait for a save to start (Req 11.2).</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);

    private readonly IFileSystem _fs;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    private Session? _session;
    private int _generation;
    private bool _dirty;
    private DateTimeOffset? _firstDirtyAt;
    private ITimer? _timer;
    private bool _lastSaveFailed;
    private bool _disposed;
    private Task _saves = Task.CompletedTask;

    public SessionStore(IFileSystem fs, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(time);
        _fs = fs;
        _time = time;
    }

    /// <summary>Raised after a failed save and after the first successful save following a failure.</summary>
    public event EventHandler<SaveStatus>? SaveStatusChanged;

    /// <summary>True when the attached Session has changes not yet written to the Session_File.</summary>
    public bool IsDirty
    {
        get { lock (_gate) { return _dirty; } }
    }

    /// <summary>True when the most recent save of the attached Session failed.</summary>
    public bool LastSaveFailed
    {
        get { lock (_gate) { return _lastSaveFailed; } }
    }

    /// <summary>
    /// Makes <paramref name="session"/> the Session to save and subscribes to its changes. The previous Session is
    /// detached: its pending debounced save is cancelled and its unsaved changes are discarded, so callers flush
    /// it first (Req 1.5). The new Session starts clean with <see cref="LastSaveFailed"/> false.
    /// </summary>
    public void Attach(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            DetachLocked();
            _session = session;
            session.Changed += OnSessionChanged;
        }
    }

    /// <summary>Detaches the current Session (no-session state), discarding its pending debounced save.</summary>
    public void Detach()
    {
        lock (_gate)
        {
            DetachLocked();
        }
    }

    /// <summary>Records an unsaved change and (re)arms the debounce timer (Req 11.1, 11.2, 12.8).</summary>
    public void MarkDirty()
    {
        lock (_gate)
        {
            if (_session is null || _disposed)
            {
                return;
            }

            _dirty = true;
            DateTimeOffset now = _time.GetUtcNow();
            _firstDirtyAt ??= now;

            DateTimeOffset debounced = now + Debounce;
            DateTimeOffset capped = _firstDirtyAt.Value + MaxDelay;
            TimeSpan delay = (debounced < capped ? debounced : capped) - now;
            if (delay < TimeSpan.Zero)
            {
                delay = TimeSpan.Zero;
            }

            if (_timer is null)
            {
                _timer = _time.CreateTimer(OnTimer, _generation, delay, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _timer.Change(delay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <summary>
    /// Cancels the pending debounced save, waits for a save in progress, then saves if there are unsaved changes
    /// (Req 1.5, 11.4). Returns the failure instead of throwing (Req 1.9, 11.10).
    /// </summary>
    public Task<SaveOutcome> FlushAsync()
    {
        int generation;
        lock (_gate)
        {
            CancelTimerLocked();
            generation = _generation;
        }

        return TrackSave(SaveSessionAsync(generation));
    }

    /// <summary>
    /// Cancels pending debounced work and writes <paramref name="records"/> as the Session_File of
    /// <paramref name="sourceFolder"/> immediately (post-Apply rewrite, Req 15.7). On success the attached
    /// Session's unsaved changes are considered superseded.
    /// </summary>
    public Task<SaveOutcome> SaveNowAsync(string sourceFolder, SessionRecordSet records)
    {
        ArgumentNullException.ThrowIfNull(sourceFolder);
        ArgumentNullException.ThrowIfNull(records);

        int generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CancelTimerLocked();
            generation = _generation;
        }

        return TrackSave(SaveRecordsAsync(generation, sourceFolder, records));
    }

    /// <summary>
    /// Completes when no save is running or waiting to run. A debounce timer that has not fired yet does not
    /// count; tests advance the clock first, and callers wanting everything on disk use <see cref="FlushAsync"/>.
    /// </summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task saves;
            lock (_gate)
            {
                saves = _saves;
            }

            await saves.ConfigureAwait(false);

            lock (_gate)
            {
                if (ReferenceEquals(saves, _saves))
                {
                    return;
                }
            }
        }
    }

    /// <summary>Stops scheduling saves, detaches the Session and waits for a save in progress. Does not flush.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DetachLocked();
        }

        await WhenIdleAsync().ConfigureAwait(false);
    }

    private static string SessionFilePath(string folder) => Path.Combine(folder, FileKinds.SessionFileName);

    private void OnSessionChanged(object? sender, SessionChange e) => MarkDirty();

    private void OnTimer(object? state)
    {
        int generation = (int)state!;
        lock (_gate)
        {
            if (generation != _generation || _disposed)
            {
                return;
            }
        }

        TrackSave(Task.Run(() => SaveSessionAsync(generation)));
    }

    private Task<SaveOutcome> TrackSave(Task<SaveOutcome> save)
    {
        lock (_gate)
        {
            Task previous = _saves;
            _saves = Task.WhenAll(previous, save);
        }

        return save;
    }

    private void DetachLocked()
    {
        if (_session is not null)
        {
            _session.Changed -= OnSessionChanged;
            _session = null;
        }

        _timer?.Dispose();
        _timer = null;
        _generation++;
        _dirty = false;
        _firstDirtyAt = null;
        _lastSaveFailed = false;
    }

    private void CancelTimerLocked() => _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    /// <summary>Saves the attached Session if it is still the one of <paramref name="generation"/> and dirty.</summary>
    private async Task<SaveOutcome> SaveSessionAsync(int generation)
    {
        await _saveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string path;
            SessionSnapshot snapshot;
            lock (_gate)
            {
                if (_session is null || generation != _generation)
                {
                    return new SaveOutcome(true, _session is null ? string.Empty : SessionFilePath(_session.SourceFolder), null);
                }

                path = SessionFilePath(_session.SourceFolder);
                if (!_dirty)
                {
                    return new SaveOutcome(true, path, null);
                }

                // Snapshot and clear in one step: a change after this point marks the store dirty again.
                snapshot = _session.Snapshot();
                _dirty = false;
                _firstDirtyAt = null;
            }

            var records = new SessionRecordSet(
                snapshot.Photos.Select(p => new SessionRecord(p.FileName, p.Folder, p.Rating)).ToArray(),
                snapshot.CurrentFileName);

            // File I/O never runs on the caller's (UI) thread.
            Exception? error = await Task.Run(() => Write(snapshot.SourceFolder, records)).ConfigureAwait(false);
            return Complete(generation, path, error, restoreDirtyOnFailure: true);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async Task<SaveOutcome> SaveRecordsAsync(int generation, string sourceFolder, SessionRecordSet records)
    {
        await _saveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string path = SessionFilePath(sourceFolder);
            Exception? error = await Task.Run(() => Write(sourceFolder, records)).ConfigureAwait(false);

            if (error is null)
            {
                lock (_gate)
                {
                    if (generation == _generation)
                    {
                        _dirty = false;
                        _firstDirtyAt = null;
                    }
                }
            }

            return Complete(generation, path, error, restoreDirtyOnFailure: false);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>Atomic write: temp file durably, then replace (Req 11.3). Returns the failure, if any.</summary>
    private Exception? Write(string sourceFolder, SessionRecordSet records)
    {
        try
        {
            byte[] content = SessionFilePrinter.PrintBytes(records);
            string temp = Path.Combine(sourceFolder, FileKinds.SessionTempFileName);
            _fs.WriteAllBytesDurable(temp, content);
            _fs.ReplaceFile(temp, SessionFilePath(sourceFolder));
            return null;
        }
        catch (Exception ex)
        {
            // A background save must never crash the process; the failure is reported instead.
            return ex;
        }
    }

    private SaveOutcome Complete(int generation, string path, Exception? error, bool restoreDirtyOnFailure)
    {
        SaveStatus? status = null;
        lock (_gate)
        {
            if (generation == _generation)
            {
                if (error is null)
                {
                    if (_lastSaveFailed)
                    {
                        _lastSaveFailed = false;
                        status = new SaveStatus.Saved(path);
                    }
                }
                else
                {
                    if (restoreDirtyOnFailure)
                    {
                        // Keep the changes pending without re-arming; the next change retries (Req 11.5).
                        _dirty = true;
                    }

                    _lastSaveFailed = true;
                    status = new SaveStatus.Failed(path, error);
                }
            }
        }

        if (status is not null)
        {
            SaveStatusChanged?.Invoke(this, status);
        }

        return new SaveOutcome(error is null, path, error);
    }
}
