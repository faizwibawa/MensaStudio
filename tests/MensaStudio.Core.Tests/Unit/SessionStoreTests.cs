using System.Text;
using FsCheck.Xunit;
using MensaStudio.Core;
using MensaStudio.Core.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

/// <summary>Wraps an <see cref="IFileSystem"/>, recording the time of each durable write and injecting write faults.</summary>
internal sealed class RecordingFileSystem : IFileSystem
{
    private readonly IFileSystem _inner;
    private readonly TimeProvider _time;

    public RecordingFileSystem(IFileSystem inner, TimeProvider time)
    {
        _inner = inner;
        _time = time;
    }

    public List<DateTimeOffset> WriteTimes { get; } = new();

    public bool FailWrites { get; set; }

    public int WriteAttempts { get; private set; }

    public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

    public bool FileExists(string path) => _inner.FileExists(path);

    public IReadOnlyList<string> EnumerateFileNames(string directory) => _inner.EnumerateFileNames(directory);

    public IReadOnlyList<string> EnumerateDirectoryNames(string directory) => _inner.EnumerateDirectoryNames(directory);

    public void CreateDirectory(string path) => _inner.CreateDirectory(path);

    public byte[] ReadAllBytes(string path) => _inner.ReadAllBytes(path);

    public void WriteAllBytesDurable(string path, byte[] content)
    {
        WriteAttempts++;
        if (FailWrites)
        {
            throw new IOException("Injected fault: disk full.");
        }

        WriteTimes.Add(_time.GetUtcNow());
        _inner.WriteAllBytesDurable(path, content);
    }

    public void ReplaceFile(string source, string destination) => _inner.ReplaceFile(source, destination);

    public void MoveFile(string source, string destination) => _inner.MoveFile(source, destination);

    public TextWriter OpenAppend(string path) => _inner.OpenAppend(path);
}

public class SessionStoreTests
{
    private const string Root = @"C:\photos";
    private static readonly string SessionPath = Path.Combine(Root, FileKinds.SessionFileName);
    private static readonly TimeSpan Ms100 = TimeSpan.FromMilliseconds(100);

    private sealed class Harness : IAsyncDisposable
    {
        public Harness()
        {
            Disk.AddDirectory(Root);
            Fs = new RecordingFileSystem(Disk, Time);
            Store = new SessionStore(Fs, Time);
            Session = NewSession();
            Store.Attach(Session);
            Store.SaveStatusChanged += (_, s) => { lock (Statuses) { Statuses.Add(s); } };
        }

        public FakeTimeProvider Time { get; } = new();

        public InMemoryFileSystem Disk { get; } = new();

        public RecordingFileSystem Fs { get; }

        public SessionStore Store { get; }

        public Session Session { get; }

        public List<SaveStatus> Statuses { get; } = new();

        public string? Content =>
            Disk.GetFileContent(SessionPath) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

        public async Task AdvanceAsync(TimeSpan by)
        {
            Time.Advance(by);
            await Store.WhenIdleAsync();
        }

        public string Expected() => Print(Session);

        public ValueTask DisposeAsync() => Store.DisposeAsync();
    }

    private static Session NewSession(string folder = Root) =>
        new(folder, new[]
        {
            new PhotoEntry("a.jpg", Array.Empty<string>(), null, null),
            new PhotoEntry("b.jpg", Array.Empty<string>(), "Good", 2),
            new PhotoEntry("c.jpg", Array.Empty<string>(), null, null),
        }, 0);

    private static string Print(Session session)
    {
        var snapshot = session.Snapshot();
        return SessionFilePrinter.Print(new SessionRecordSet(
            snapshot.Photos.Select(p => new SessionRecord(p.FileName, p.Folder, p.Rating)).ToArray(),
            snapshot.CurrentFileName));
    }

    [Fact]
    public async Task Saves_one_second_after_the_last_change()
    {
        await using var h = new Harness();

        h.Session.SetRating(4);
        Assert.True(h.Store.IsDirty);
        await h.AdvanceAsync(TimeSpan.FromMilliseconds(999));
        Assert.Null(h.Content);

        await h.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.Equal(h.Expected(), h.Content);
        Assert.False(h.Store.IsDirty);
        Assert.False(h.Disk.HasFile(Path.Combine(Root, FileKinds.SessionTempFileName)));
        Assert.Single(h.Fs.WriteTimes);
    }

    [Fact]
    public async Task Combines_rapid_changes_and_caps_the_wait_at_five_seconds()
    {
        await using var h = new Harness();

        for (int i = 0; i < 12; i++)
        {
            h.Session.MoveTo(i % 2 == 0 ? 1 : 0);
            await h.AdvanceAsync(TimeSpan.FromMilliseconds(500));
        }

        // Changes every 0.5 s from t = 0: the 5 s cap forces exactly one save at t = 5 s, then one more
        // 1 s after the last change at t = 5.5 s.
        // FakeTimeProvider fires timers with the clock at the end of an Advance, so step finely.
        for (int i = 0; i < 20; i++)
        {
            await h.AdvanceAsync(Ms100);
        }

        var start = h.Time.GetUtcNow() - TimeSpan.FromSeconds(8);
        Assert.Equal(
            new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6.5) },
            h.Fs.WriteTimes.Select(t => t - start));
        Assert.Equal(h.Expected(), h.Content);
    }

    [Fact]
    public async Task Failed_save_keeps_previous_file_reports_and_retries_on_next_change()
    {
        await using var h = new Harness();
        h.Session.SetRating(1);
        await h.AdvanceAsync(TimeSpan.FromSeconds(1));
        string previous = h.Content!;

        h.Fs.FailWrites = true;
        h.Session.SetRating(2);
        await h.AdvanceAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(previous, h.Content);
        Assert.True(h.Store.LastSaveFailed);
        Assert.True(h.Store.IsDirty);
        var failed = Assert.IsType<SaveStatus.Failed>(Assert.Single(h.Statuses));
        Assert.Equal(SessionPath, failed.Path);

        // No re-arm: time passing alone does not retry.
        int attempts = h.Fs.WriteAttempts;
        await h.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(attempts, h.Fs.WriteAttempts);

        h.Fs.FailWrites = false;
        h.Session.MoveTo(2);
        await h.AdvanceAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(h.Expected(), h.Content);
        Assert.False(h.Store.LastSaveFailed);
        Assert.False(h.Store.IsDirty);
        Assert.IsType<SaveStatus.Saved>(h.Statuses[^1]);
        Assert.Equal(2, h.Statuses.Count);
    }

    [Fact]
    public async Task Successful_saves_without_prior_failure_raise_no_status()
    {
        await using var h = new Harness();
        h.Session.SetRating(3);
        await h.AdvanceAsync(TimeSpan.FromSeconds(1));

        Assert.Empty(h.Statuses);
    }

    [Fact]
    public async Task Flush_writes_pending_changes_without_waiting_for_the_timer()
    {
        await using var h = new Harness();
        h.Session.SetFolder("Bad");

        var outcome = await h.Store.FlushAsync();

        Assert.True(outcome.Success);
        Assert.Equal(SessionPath, outcome.Path);
        Assert.Equal(h.Expected(), h.Content);

        // The cancelled timer does not save again.
        await h.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Single(h.Fs.WriteTimes);
    }

    [Fact]
    public async Task Flush_with_nothing_pending_writes_nothing()
    {
        await using var h = new Harness();

        var outcome = await h.Store.FlushAsync();

        Assert.True(outcome.Success);
        Assert.Equal(0, h.Fs.WriteAttempts);
    }

    [Fact]
    public async Task Flush_returns_failure_instead_of_throwing()
    {
        await using var h = new Harness();
        h.Fs.FailWrites = true;
        h.Session.SetRating(5);

        var outcome = await h.Store.FlushAsync();

        Assert.False(outcome.Success);
        Assert.IsType<IOException>(outcome.Error);
        Assert.True(h.Store.IsDirty);
    }

    [Fact]
    public async Task Merge_changes_are_saved_after_MarkDirty()
    {
        await using var h = new Harness();

        h.Store.MarkDirty();
        await h.AdvanceAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(h.Expected(), h.Content);
    }

    [Fact]
    public async Task SaveNow_writes_given_records_and_supersedes_pending_changes()
    {
        await using var h = new Harness();
        h.Session.SetRating(4);
        var records = new SessionRecordSet(new[] { new SessionRecord("3_x.jpg", null, 3) }, "3_x.jpg");

        var outcome = await h.Store.SaveNowAsync(Root, records);

        Assert.True(outcome.Success);
        Assert.Equal(SessionFilePrinter.Print(records), h.Content);
        Assert.False(h.Store.IsDirty);
        await h.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Single(h.Fs.WriteTimes);
    }

    [Fact]
    public async Task Attach_detaches_the_previous_session()
    {
        await using var h = new Harness();
        var other = NewSession(@"C:\other");
        h.Disk.AddDirectory(@"C:\other");
        h.Store.Attach(other);

        h.Session.SetRating(4);           // old session: ignored
        Assert.False(h.Store.IsDirty);

        other.SetRating(1);
        await h.AdvanceAsync(TimeSpan.FromSeconds(1));

        Assert.Null(h.Content);
        Assert.Equal(Print(other), Encoding.UTF8.GetString(h.Disk.GetFileContent(@"C:\other\" + FileKinds.SessionFileName)!));
    }

    /// <summary>Property 21: debounced saving meets the 1 s / 5 s timing bounds.</summary>
    [Property(MaxTest = 100)]
    public void Debounce_meets_timing_bounds(byte[] gapSeeds)
    {
        DebounceScenario(gapSeeds).GetAwaiter().GetResult();
    }

    private static async Task DebounceScenario(byte[] gapSeeds)
    {
        await using var h = new Harness();
        DateTimeOffset start = h.Time.GetUtcNow();

        // Change times in 100 ms ticks; gaps of 0..3 s.
        var changeTicks = new List<int>();
        int tick = 0;
        foreach (byte seed in gapSeeds.Take(15))
        {
            tick += seed % 31;
            changeTicks.Add(tick);
        }

        int end = (changeTicks.Count == 0 ? 0 : changeTicks[^1]) + 70;
        int next = 0;
        for (int t = 0; t <= end; t++)
        {
            while (next < changeTicks.Count && changeTicks[next] == t)
            {
                h.Session.SetRating((next % 5) + 1);   // consecutive values differ: always a change
                next++;
            }

            await h.AdvanceAsync(Ms100);
        }

        var saveTicks = h.Fs.WriteTimes.Select(w => (int)Math.Round((w - start) / Ms100)).ToList();

        // Each save covers the changes made before it since the previous save, and starts exactly at
        // min(last change + 1 s, first change + 5 s).
        int consumed = 0;
        foreach (int save in saveTicks)
        {
            int first = consumed;
            while (consumed < changeTicks.Count && changeTicks[consumed] < save)
            {
                consumed++;
            }

            Assert.True(consumed > first, $"save at tick {save} with no unsaved change");
            int expected = Math.Min(changeTicks[consumed - 1] + 10, changeTicks[first] + 50);
            Assert.Equal(expected, save);
        }

        Assert.Equal(changeTicks.Count, consumed);
        if (changeTicks.Count > 0)
        {
            Assert.Equal(h.Expected(), h.Content);
        }
        else
        {
            Assert.Null(h.Content);
        }
    }
}

/// <summary>SessionStore against a real temp folder (Req 11.3).</summary>
public sealed class SessionStoreIntegrationTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "MensaStudio.Tests", Guid.NewGuid().ToString("N"));

    public SessionStoreIntegrationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Atomic_save_replaces_file_and_failed_temp_write_keeps_previous_content()
    {
        var fs = new RecordingFileSystem(new PhysicalFileSystem(), TimeProvider.System);
        var session = new Session(_root, new[] { new PhotoEntry("a.jpg", Array.Empty<string>(), null, null) }, 0);
        await using var store = new SessionStore(fs, TimeProvider.System);
        store.Attach(session);
        string path = Path.Combine(_root, FileKinds.SessionFileName);

        session.SetRating(3);
        Assert.True((await store.FlushAsync()).Success);
        session.SetRating(4);
        Assert.True((await store.FlushAsync()).Success);   // replaces an existing file
        string saved = File.ReadAllText(path);
        Assert.Equal("# MensaStudio session v1\r\n#current=a.jpg\r\na.jpg\t\t4\r\n", saved);
        Assert.False(File.Exists(Path.Combine(_root, FileKinds.SessionTempFileName)));

        fs.FailWrites = true;
        session.SetRating(5);
        var outcome = await store.FlushAsync();

        Assert.False(outcome.Success);
        Assert.Equal(path, outcome.Path);
        Assert.Equal(saved, File.ReadAllText(path));
        Assert.True(store.LastSaveFailed);
    }
}
