using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FsCheck.Xunit;
using MensaStudio.Core;
using MensaStudio.Core.Tests.Fakes;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class ApplyLogTests
{
    private const string Source = "D:\\Shoot";
    private const string LogPath = Source + "\\" + FileKinds.ApplyLogFileName;

    private static readonly DateTime Time = new(2025, 3, 14, 18, 2, 11, 987);

    private static ApplyLogEntry Entry(
        ApplyLogAction action, ApplyLogOutcome outcome, string? reason = null, string target = "D:\\Shoot\\Good\\a.jpg") =>
        new(Time, action, "D:\\Shoot\\a.jpg", target, outcome, reason);

    [Theory]
    [InlineData(ApplyLogAction.CreateFolder, ApplyLogOutcome.Success, null, "CREATE_FOLDER", "SUCCESS")]
    [InlineData(ApplyLogAction.Move, ApplyLogOutcome.Failed, "In use.", "MOVE", "FAILED: In use.")]
    [InlineData(ApplyLogAction.Rename, ApplyLogOutcome.Success, "ignored", "RENAME", "SUCCESS")]
    [InlineData(ApplyLogAction.Skip, ApplyLogOutcome.Skipped, "photo move failed", "SKIP", "SKIPPED: photo move failed")]
    [InlineData(ApplyLogAction.Move, ApplyLogOutcome.Failed, null, "MOVE", "FAILED")]
    public void Formats_the_five_fields(
        ApplyLogAction action, ApplyLogOutcome outcome, string? reason, string actionText, string outcomeText)
    {
        Assert.Equal(
            $"2025-03-14 18:02:11\t{actionText}\tD:\\Shoot\\a.jpg\tD:\\Shoot\\Good\\a.jpg\t{outcomeText}",
            ApplyLogFormatter.Format(Entry(action, outcome, reason)));
    }

    [Fact]
    public void Time_does_not_depend_on_the_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // Uses the Buddhist calendar and would print the year 2568.
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            Assert.StartsWith("2025-03-14 18:02:11\t", ApplyLogFormatter.Format(Entry(ApplyLogAction.Move, ApplyLogOutcome.Success)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Property(MaxTest = 300)]
    public void Every_entry_is_one_line_with_five_fields(string? target, string? reason, byte action, byte outcome)
    {
        string line = ApplyLogFormatter.Format(
            Entry((ApplyLogAction)(action % 4), (ApplyLogOutcome)(outcome % 3), "a\tb\r\nc" + reason, "x\ty\rz\n" + target));

        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('\n', line);
        string[] fields = line.Split('\t');
        Assert.Equal(5, fields.Length);
        Assert.Matches("^(CREATE_FOLDER|MOVE|RENAME|SKIP)$", fields[1]);
        Assert.Matches(new Regex("^(SUCCESS|FAILED|SKIPPED)"), fields[4]);
    }

    [Fact]
    public void Writer_appends_after_existing_lines_and_flushes_each_line()
    {
        var fs = new InMemoryFileSystem();
        fs.AddFile(LogPath, "old line\r\n");

        using var log = ApplyLogWriter.Open(fs, Source);
        var first = Entry(ApplyLogAction.Move, ApplyLogOutcome.Success);
        log.Write(first);

        // Read before Dispose: the line is already in the file.
        Assert.Equal($"old line\r\n{ApplyLogFormatter.Format(first)}\r\n", Encoding.UTF8.GetString(fs.GetFileContent(LogPath)!));
    }

    [Fact]
    public void Open_failure_reports_the_path_and_reason()
    {
        var fs = new InMemoryFileSystem();
        fs.FailOpenAppendWhen(_ => true);

        var ex = Assert.Throws<ApplyLogOpenException>(() => ApplyLogWriter.Open(fs, Source));

        Assert.Equal(LogPath, ex.Path);
        Assert.False(string.IsNullOrWhiteSpace(ex.Reason));
    }
}

public sealed class ApplyLogIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MensaStudio.Tests", Guid.NewGuid().ToString("N"));

    public ApplyLogIntegrationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Appends_on_disk_as_utf8_without_bom_and_is_readable_while_open()
    {
        string path = Path.Combine(_root, FileKinds.ApplyLogFileName);
        var entry = new ApplyLogEntry(
            new DateTime(2025, 3, 14), ApplyLogAction.Move, "é.jpg", "写.jpg", ApplyLogOutcome.Success, null);
        string line = ApplyLogFormatter.Format(entry) + "\r\n";

        using (var log = ApplyLogWriter.Open(new PhysicalFileSystem(), _root))
        {
            log.Write(entry);
            using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Assert.Equal(Encoding.UTF8.GetByteCount(line), reader.Length);
        }

        using (var log = ApplyLogWriter.Open(new PhysicalFileSystem(), _root))
        {
            log.Write(entry);
        }

        Assert.Equal(Encoding.UTF8.GetBytes(line + line), File.ReadAllBytes(path));
    }

    [Fact]
    public void Locked_log_cannot_be_opened()
    {
        string path = Path.Combine(_root, FileKinds.ApplyLogFileName);
        using var locked = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(path, Assert.Throws<ApplyLogOpenException>(() => ApplyLogWriter.Open(new PhysicalFileSystem(), _root)).Path);
    }
}
