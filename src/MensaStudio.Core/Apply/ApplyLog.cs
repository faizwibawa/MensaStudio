using System.Globalization;
using System.Security;

namespace MensaStudio.Core;

/// <summary>Action recorded in the Apply_Log (Req 15.3).</summary>
public enum ApplyLogAction
{
    CreateFolder,
    Move,
    Rename,
    Skip,
}

/// <summary>Outcome recorded in the Apply_Log (Req 15.3).</summary>
public enum ApplyLogOutcome
{
    Success,
    Failed,
    Skipped,
}

/// <summary>One Apply_Log line.</summary>
/// <param name="LocalTime">Local date and time; logged to the second.</param>
/// <param name="Reason">Why the action failed or was skipped; not logged for a success.</param>
public sealed record ApplyLogEntry(
    DateTime LocalTime,
    ApplyLogAction Action,
    string SourcePath,
    string TargetPath,
    ApplyLogOutcome Outcome,
    string? Reason);

/// <summary>Formats Apply_Log lines: time, action, source, target and outcome, separated by TABs.</summary>
public static class ApplyLogFormatter
{
    /// <summary>
    /// Returns the line without its line end. TAB, CR and LF inside paths and reasons become spaces, so an entry is
    /// always one line with five fields.
    /// </summary>
    public static string Format(ApplyLogEntry e)
    {
        ArgumentNullException.ThrowIfNull(e);

        string action = e.Action switch
        {
            ApplyLogAction.CreateFolder => "CREATE_FOLDER",
            ApplyLogAction.Move => "MOVE",
            ApplyLogAction.Rename => "RENAME",
            ApplyLogAction.Skip => "SKIP",
            _ => throw new ArgumentOutOfRangeException(nameof(e), e.Action, "Unknown action."),
        };

        string outcome = e.Outcome switch
        {
            ApplyLogOutcome.Success => "SUCCESS",
            ApplyLogOutcome.Failed => "FAILED",
            ApplyLogOutcome.Skipped => "SKIPPED",
            _ => throw new ArgumentOutOfRangeException(nameof(e), e.Outcome, "Unknown outcome."),
        };

        if (e.Outcome != ApplyLogOutcome.Success && !string.IsNullOrEmpty(e.Reason))
        {
            outcome += ": " + OneField(e.Reason);
        }

        string time = e.LocalTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return string.Join('\t', time, action, OneField(e.SourcePath), OneField(e.TargetPath), outcome);
    }

    private static string OneField(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}

/// <summary>Receives Apply_Log entries.</summary>
public interface IApplyLogWriter : IDisposable
{
    /// <summary>Appends one line and flushes it, so the log is complete even if the application stops.</summary>
    void Write(ApplyLogEntry entry);
}

/// <summary>Appends to the Apply_Log of a Source_Folder, keeping its existing lines (Req 15.3).</summary>
public sealed class ApplyLogWriter : IApplyLogWriter
{
    private readonly TextWriter _writer;

    private ApplyLogWriter(TextWriter writer) => _writer = writer;

    /// <summary>Opens the log for appending, creating it when absent.</summary>
    /// <exception cref="ApplyLogOpenException">The log cannot be opened (Req 15.12).</exception>
    public static ApplyLogWriter Open(IFileSystem fs, string sourceFolder)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(sourceFolder);

        string path = Path.Combine(sourceFolder, FileKinds.ApplyLogFileName);
        try
        {
            return new ApplyLogWriter(fs.OpenAppend(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            throw new ApplyLogOpenException(path, ex);
        }
    }

    public void Write(ApplyLogEntry entry)
    {
        _writer.Write(ApplyLogFormatter.Format(entry) + "\r\n");
        _writer.Flush();
    }

    public void Dispose() => _writer.Dispose();
}
