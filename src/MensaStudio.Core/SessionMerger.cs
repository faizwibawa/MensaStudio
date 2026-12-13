namespace MensaStudio.Core;

/// <summary>Result of <see cref="SessionMerger.Merge"/>.</summary>
/// <param name="Session">The merged Session: exactly the scanned Photos in Natural_Sort_Order.</param>
/// <param name="DroppedCount">
/// Session_File entries that were dropped: entries matching no scanned Photo plus duplicate entries (Req 12.3).
/// </param>
/// <param name="Changed">
/// True when at least one Photo was added or one entry dropped, so the merged Session must be saved (Req 12.8).
/// </param>
public sealed record MergeResult(Session Session, int DroppedCount, bool Changed);

/// <summary>
/// Merges a parsed Session_File with a folder scan (Req 9.7, 9.9, 11.7–11.9, 12, 16.4, 16.5). Pure.
/// </summary>
public static class SessionMerger
{
    /// <summary>
    /// Builds the Session for <paramref name="scan"/>, restoring Folder_Assignments and Ratings from
    /// <paramref name="parse"/>.
    /// </summary>
    /// <param name="scan">The folder scan; its Photos are already in Natural_Sort_Order (Req 12.4).</param>
    /// <param name="parse">
    /// The parsed Session_File, or <c>null</c> when there is none or it could not be read (Req 11.11): every
    /// Photo is then added with no Folder_Assignment and its Rating seeded from its file name (Req 9.7).
    /// </param>
    /// <remarks>
    /// Names are matched OrdinalIgnoreCase including the extension. A Photo with a matching entry keeps that
    /// entry's Folder and Rating verbatim, including none, without re-seeding from the prefix (Req 9.9, 12.6);
    /// only the first matching entry is used (Req 12.7). Each Photo keeps its scanned file name (Req 12.5).
    /// The Current_Position is the Photo named by <c>#current=</c> (OrdinalIgnoreCase), else the first Photo
    /// (Req 11.8, 11.9).
    /// </remarks>
    public static MergeResult Merge(ScanResult scan, SessionParseResult? parse)
    {
        ArgumentNullException.ThrowIfNull(scan);

        IReadOnlyList<SessionRecord> records = parse?.Records.Entries ?? Array.Empty<SessionRecord>();

        // First record per name wins (Req 12.7); later duplicates are dropped.
        var byName = new Dictionary<string, SessionRecord>(records.Count, StringComparer.OrdinalIgnoreCase);
        int duplicateRecords = 0;
        foreach (SessionRecord record in records)
        {
            if (!byName.TryAdd(record.FileName, record))
            {
                duplicateRecords++;
            }
        }

        int duplicateLines = 0;
        if (parse is not null)
        {
            foreach (SkippedLine line in parse.Skipped)
            {
                if (line.Reason == SkipReason.DuplicateFileName)
                {
                    duplicateLines++;
                }
            }
        }

        var photos = new PhotoEntry[scan.Photos.Count];
        int added = 0;
        int matched = 0;
        int currentIndex = 0;
        string? currentName = parse?.Records.CurrentFileName;

        for (int i = 0; i < photos.Length; i++)
        {
            ScannedPhoto scanned = scan.Photos[i];

            if (byName.TryGetValue(scanned.FileName, out SessionRecord? record))
            {
                photos[i] = new PhotoEntry(scanned.FileName, scanned.RawSidecars, record.Folder, record.Rating);
                matched++;
            }
            else
            {
                int? seeded = RatingPrefixCodec.Extract(scanned.FileName).Rating;
                photos[i] = new PhotoEntry(scanned.FileName, scanned.RawSidecars, null, seeded);
                added++;
            }

            if (currentName is not null && string.Equals(scanned.FileName, currentName, StringComparison.OrdinalIgnoreCase))
            {
                currentIndex = i;
            }
        }

        int unmatchedRecords = byName.Count - matched;
        int dropped = unmatchedRecords + duplicateRecords + duplicateLines;

        var session = new Session(scan.SourceFolder, photos, currentIndex);
        return new MergeResult(session, dropped, added > 0 || dropped > 0);
    }
}
