using System.Text;

namespace MensaStudio.Core;

/// <summary>Why a Session_File entry line was skipped (Req 10.6, 10.8).</summary>
public enum SkipReason
{
    /// <summary>The line does not have exactly three TAB-separated fields.</summary>
    WrongFieldCount,

    /// <summary>The file name field is empty.</summary>
    EmptyFileName,

    /// <summary>The rating field is neither empty nor a single digit 1–5.</summary>
    InvalidRating,

    /// <summary>The file name equals (OrdinalIgnoreCase) the name of an earlier kept entry.</summary>
    DuplicateFileName,
}

/// <summary>A skipped Session_File line and the reason it was skipped.</summary>
/// <param name="LineNumber">One-based line number in the Session_File text.</param>
/// <param name="Reason">Why the line was skipped.</param>
public sealed record SkippedLine(int LineNumber, SkipReason Reason);

/// <summary>Result of parsing Session_File text: the kept records and every skipped line in line order.</summary>
public sealed record SessionParseResult(SessionRecordSet Records, IReadOnlyList<SkippedLine> Skipped);

/// <summary>
/// Reads Session_File text into a <see cref="SessionRecordSet"/> (Req 10.4–10.6, 10.8).
/// </summary>
/// <remarks>
/// Accepts an optional UTF-8 byte order mark and CR LF or LF line endings (a trailing CR is stripped from each
/// line). Each line is classified by the first matching rule, in this order:
/// <list type="number">
/// <item>empty → ignored;</item>
/// <item>contains a TAB → entry line (never a <c>#current=</c> or comment line);</item>
/// <item>starts with <c>#current=</c> → the first such line sets the current file name, later ones are ignored;</item>
/// <item>starts with <c>#</c> → ignored (header or comment);</item>
/// <item>anything else → entry line (and is skipped as <see cref="SkipReason.WrongFieldCount"/>).</item>
/// </list>
/// Entry lines are checked for field count, empty name, rating and duplicate name, in that order.
/// </remarks>
public static class SessionFileParser
{
    private const char ByteOrderMark = '﻿';

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly byte[] Utf8Preamble = { 0xEF, 0xBB, 0xBF };

    /// <summary>Parses Session_File text, with or without a leading byte order mark.</summary>
    public static SessionParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        int start = text.Length > 0 && text[0] == ByteOrderMark ? 1 : 0;

        var entries = new List<SessionRecord>();
        var skipped = new List<SkippedLine>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? currentFileName = null;
        bool currentSeen = false;

        int lineNumber = 0;
        int position = start;
        while (position <= text.Length)
        {
            int newline = text.IndexOf('\n', position);
            int end = newline < 0 ? text.Length : newline;

            // Text after the final LF is not a line of its own when it is empty.
            if (newline < 0 && position == text.Length && lineNumber > 0)
            {
                break;
            }

            lineNumber++;
            int length = end - position;
            if (length > 0 && text[end - 1] == '\r')
            {
                length--;
            }

            ParseLine(text.AsSpan(position, length), lineNumber, entries, skipped, names, ref currentFileName, ref currentSeen);

            if (newline < 0)
            {
                break;
            }

            position = newline + 1;
        }

        return new SessionParseResult(new SessionRecordSet(entries, currentFileName), skipped);
    }

    /// <summary>
    /// Decodes <paramref name="content"/> as strict UTF-8 (optional BOM) and parses it.
    /// </summary>
    /// <param name="content">The raw Session_File bytes.</param>
    /// <param name="path">Session_File path reported in the exception; defaults to the Session_File name.</param>
    /// <exception cref="SessionFileReadException">The content is not valid UTF-8 (Req 11.11).</exception>
    public static SessionParseResult Parse(byte[] content, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        ReadOnlySpan<byte> bytes = content;
        if (bytes.StartsWith(Utf8Preamble))
        {
            bytes = bytes[Utf8Preamble.Length..];
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new SessionFileReadException(path ?? FileKinds.SessionFileName, "The file is not valid UTF-8 text.", ex);
        }

        return Parse(text);
    }

    private static void ParseLine(
        ReadOnlySpan<char> line,
        int lineNumber,
        List<SessionRecord> entries,
        List<SkippedLine> skipped,
        HashSet<string> names,
        ref string? currentFileName,
        ref bool currentSeen)
    {
        if (line.IsEmpty)
        {
            return;
        }

        if (line.IndexOf('\t') < 0)
        {
            if (line.StartsWith(SessionFilePrinter.CurrentPrefix, StringComparison.Ordinal))
            {
                if (!currentSeen)
                {
                    currentSeen = true;
                    currentFileName = line[SessionFilePrinter.CurrentPrefix.Length..].ToString();
                }

                return;
            }

            if (line[0] == '#')
            {
                return;
            }

            // A TAB-free line that is not a header or comment has one field.
            skipped.Add(new SkippedLine(lineNumber, SkipReason.WrongFieldCount));
            return;
        }

        int firstTab = line.IndexOf('\t');
        ReadOnlySpan<char> rest = line[(firstTab + 1)..];
        int secondTab = rest.IndexOf('\t');
        if (secondTab < 0 || rest[(secondTab + 1)..].IndexOf('\t') >= 0)
        {
            skipped.Add(new SkippedLine(lineNumber, SkipReason.WrongFieldCount));
            return;
        }

        ReadOnlySpan<char> name = line[..firstTab];
        ReadOnlySpan<char> folder = rest[..secondTab];
        ReadOnlySpan<char> ratingField = rest[(secondTab + 1)..];

        if (name.IsEmpty)
        {
            skipped.Add(new SkippedLine(lineNumber, SkipReason.EmptyFileName));
            return;
        }

        int? rating;
        if (ratingField.IsEmpty)
        {
            rating = null;
        }
        else if (ratingField.Length == 1 && ratingField[0] is >= '1' and <= '5')
        {
            rating = ratingField[0] - '0';
        }
        else
        {
            skipped.Add(new SkippedLine(lineNumber, SkipReason.InvalidRating));
            return;
        }

        string fileName = name.ToString();
        if (!names.Add(fileName))
        {
            skipped.Add(new SkippedLine(lineNumber, SkipReason.DuplicateFileName));
            return;
        }

        entries.Add(new SessionRecord(fileName, folder.IsEmpty ? null : folder.ToString(), rating));
    }
}
