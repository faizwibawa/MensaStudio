using FsCheck.Xunit;
using MensaStudio.Core;
using MensaStudio.Core.Tests.Generators;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class SessionMergerTests
{
    private const string Root = @"C:\photos";

    private static ScanResult Scan(params string[] names) =>
        new(Root, SidecarMatcher.Match(names, Array.Empty<string>()), HasSessionFile: true);

    private static SessionParseResult Parsed(string? current, params SessionRecord[] entries) =>
        new(new SessionRecordSet(entries, current), Array.Empty<SkippedLine>());

    [Fact]
    public void Restores_matching_entries_verbatim_and_seeds_new_photos_from_prefix()
    {
        var scan = Scan("IMG_1.jpg", "3_IMG_2.jpg", "4_IMG_3.jpg", "IMG_4.jpg");
        var parse = Parsed(
            "img_1.JPG",
            new SessionRecord("IMG_1.JPG", "Good", 5),
            new SessionRecord("4_img_3.jpg", null, null),   // verbatim: no re-seeding from the 4_ prefix
            new SessionRecord("IMG_4.jpg", "Unsure", null));

        var result = SessionMerger.Merge(scan, parse);
        var photos = result.Session.Snapshot().Photos;

        // Natural order puts number tokens before letters, so prefixed names come first.
        Assert.Equal(new[] { "3_IMG_2.jpg", "4_IMG_3.jpg", "IMG_1.jpg", "IMG_4.jpg" }, photos.Select(p => p.FileName));
        Assert.Equal((null, (int?)3), (photos[0].Folder, photos[0].Rating));     // added, seeded
        Assert.Equal((null, (int?)null), (photos[1].Folder, photos[1].Rating));
        Assert.Equal(("Good", (int?)5), (photos[2].Folder, photos[2].Rating));
        Assert.Equal(("Unsure", (int?)null), (photos[3].Folder, photos[3].Rating));
        Assert.Equal(2, result.Session.CurrentIndex);
        Assert.Equal(0, result.DroppedCount);
        Assert.True(result.Changed);                                             // one photo was added
    }

    [Fact]
    public void Exact_match_is_unchanged_and_restores_current()
    {
        var scan = Scan("a.jpg", "b.jpg");
        var parse = Parsed("B.jpg", new SessionRecord("a.jpg", null, 2), new SessionRecord("b.jpg", "Bad", null));

        var result = SessionMerger.Merge(scan, parse);

        Assert.False(result.Changed);
        Assert.Equal(0, result.DroppedCount);
        Assert.Equal(1, result.Session.CurrentIndex);
    }

    [Fact]
    public void Drops_unknown_entries_and_counts_duplicate_lines()
    {
        var scan = Scan("a.jpg");
        var parse = new SessionParseResult(
            new SessionRecordSet(
                new[] { new SessionRecord("a.jpg", "Good", null), new SessionRecord("gone.jpg", "Bad", 1) },
                "gone.jpg"),
            new[] { new SkippedLine(5, SkipReason.DuplicateFileName), new SkippedLine(6, SkipReason.InvalidRating) });

        var result = SessionMerger.Merge(scan, parse);

        Assert.Equal(2, result.DroppedCount);   // gone.jpg + one duplicate line; invalid rating is not a drop
        Assert.True(result.Changed);
        Assert.Equal(0, result.Session.CurrentIndex);   // #current= names a dropped entry → first photo
        Assert.Equal("Good", result.Session[0].Folder);
    }

    [Fact]
    public void Duplicate_records_keep_the_first_and_count_as_dropped()
    {
        var scan = Scan("a.jpg");
        var parse = Parsed(null, new SessionRecord("a.jpg", "Good", 1), new SessionRecord("A.JPG", "Bad", 2));

        var result = SessionMerger.Merge(scan, parse);

        Assert.Equal(("Good", (int?)1), (result.Session[0].Folder, result.Session[0].Rating));
        Assert.Equal(1, result.DroppedCount);
    }

    [Fact]
    public void Null_parse_seeds_every_photo_and_keeps_sidecars()
    {
        var scan = new ScanResult(Root, SidecarMatcher.Match(new[] { "5_a.jpg", "b.jpg" }, new[] { "5_a.CR2" }), false);

        var result = SessionMerger.Merge(scan, null);

        Assert.Equal(new PhotoEntry("5_a.jpg", new[] { "5_a.CR2" }, null, 5), result.Session[0]);
        Assert.Equal(new PhotoEntry("b.jpg", Array.Empty<string>(), null, null), result.Session[1]);
        Assert.Equal(0, result.DroppedCount);
        Assert.True(result.Changed);
        Assert.Equal(Root, result.Session.SourceFolder);
    }

    [Fact]
    public void Empty_scan_gives_empty_session()
    {
        var result = SessionMerger.Merge(Scan(), Parsed("a.jpg", new SessionRecord("a.jpg", null, null)));

        Assert.Equal(0, result.Session.Count);
        Assert.Equal(-1, result.Session.CurrentIndex);
        Assert.Equal(1, result.DroppedCount);
    }

    /// <summary>Properties 22–24: contents, current position, dropped count and changed flag.</summary>
    [Property(Arbitrary = new[] { typeof(PhotoArbitraries) }, MaxTest = 300)]
    public void Merge_matches_reference_model(
        SessionRecordSet set, PhotoEntryList extras, bool[] keep, bool[] upper, byte duplicateLines, bool unknownCurrent)
    {
        var recordNames = new HashSet<string>(set.Entries.Select(e => e.FileName), StringComparer.OrdinalIgnoreCase);

        // Scanned names: a subset of the entry names with case changes, plus extra names absent from the file.
        var scannedNames = new List<string>();
        for (int i = 0; i < set.Entries.Count; i++)
        {
            if (keep.Length == 0 || keep[i % keep.Length])
            {
                string name = set.Entries[i].FileName;
                bool toUpper = upper.Length > 0 && upper[i % upper.Length];
                scannedNames.Add(toUpper ? name.ToUpperInvariant() : name);
            }
        }

        foreach (var extra in extras.Entries)
        {
            if (!recordNames.Contains(extra.FileName) && !scannedNames.Contains(extra.FileName, StringComparer.OrdinalIgnoreCase))
            {
                scannedNames.Add(extra.FileName);
            }
        }

        // Skip inputs where case folding made two names collide (cannot happen on one NTFS folder).
        if (scannedNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != scannedNames.Count)
        {
            return;
        }

        var scan = new ScanResult(Root, SidecarMatcher.Match(scannedNames, Array.Empty<string>()), true);
        string? current = unknownCurrent ? "not-in-folder.jpg" : set.CurrentFileName;
        int duplicates = duplicateLines % 4;
        var skipped = Enumerable.Range(1, duplicates).Select(n => new SkippedLine(n + 2, SkipReason.DuplicateFileName)).ToArray();
        var parse = new SessionParseResult(set with { CurrentFileName = current }, skipped);

        var result = SessionMerger.Merge(scan, parse);
        var photos = result.Session.Snapshot().Photos;

        // Property 22: exactly the scanned photos, in scan (natural) order, with the right values.
        Assert.Equal(scan.Photos.Select(p => p.FileName), photos.Select(p => p.FileName));
        int added = 0;
        foreach (var photo in photos)
        {
            var record = set.Entries.FirstOrDefault(e => string.Equals(e.FileName, photo.FileName, StringComparison.OrdinalIgnoreCase));
            if (record is not null)
            {
                Assert.Equal(record.Folder, photo.Folder);
                Assert.Equal(record.Rating, photo.Rating);
            }
            else
            {
                added++;
                Assert.Null(photo.Folder);
                Assert.Equal(RatingPrefixCodec.Extract(photo.FileName).Rating, photo.Rating);
            }
        }

        // Property 23: current position.
        int expectedCurrent = photos.Count == 0 ? -1 : 0;
        for (int i = 0; i < photos.Count; i++)
        {
            if (current is not null && string.Equals(photos[i].FileName, current, StringComparison.OrdinalIgnoreCase))
            {
                expectedCurrent = i;
            }
        }

        Assert.Equal(expectedCurrent, result.Session.CurrentIndex);

        // Property 24: dropped count and changed flag.
        int unmatched = set.Entries.Count(e => !scannedNames.Contains(e.FileName, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(unmatched + duplicates, result.DroppedCount);
        Assert.Equal(added > 0 || result.DroppedCount > 0, result.Changed);
    }
}
