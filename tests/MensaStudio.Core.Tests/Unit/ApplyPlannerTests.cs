using System.Diagnostics;
using FsCheck.Xunit;
using MensaStudio.Core;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class ApplyPlannerTests
{
    private const string Source = "C:\\photos";

    private static PhotoEntry Photo(string name, string? folder = null, int? rating = null, params string[] raws) =>
        new(name, raws, folder, rating);

    private static SessionSnapshot Session(params PhotoEntry[] photos) => new(Source, photos, null);

    /// <summary>Snapshot holding the session's own files plus extra ones ("name" or "Folder\name").</summary>
    private static FolderSnapshot Snapshot(SessionSnapshot session, params string[] extra)
    {
        var source = session.Photos.SelectMany(p => p.RawSidecars.Prepend(p.FileName)).ToList();
        var folders = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        source.AddRange(extra.Where(path => !path.Contains('\\')));
        foreach (var group in extra.Where(path => path.Contains('\\')).GroupBy(path => path.Split('\\')[0]))
        {
            folders[group.Key] = group.Select(path => path.Split('\\')[1]).ToArray();
        }

        return new FolderSnapshot(Source, source, folders);
    }

    private static ApplyPlan Plan(SessionSnapshot session, params string[] extra) =>
        ApplyPlanner.Plan(session, Snapshot(session, extra));

    private static string[] Targets(ApplyOperation operation) =>
        operation.Sidecars.Prepend(operation.Photo).Select(move => Path.GetRelativePath(Source, move.TargetPath)).ToArray();

    [Fact]
    public void Assigned_photo_moves_with_its_sidecars()
    {
        var operation = Assert.Single(Plan(Session(Photo("IMG_1.jpg", "Good", 5, "img_1.CR2", "IMG_1.dng"))).Operations);

        Assert.Equal(ApplyKind.Move, operation.Kind);
        Assert.Equal("Good", operation.DestinationFolder);
        Assert.Equal(5, operation.Rating);
        Assert.False(operation.HasConflictSuffix);
        Assert.Equal(new FileMove(Source + "\\IMG_1.jpg", Source + "\\Good\\5_IMG_1.jpg"), operation.Photo);
        Assert.Equal(
            new[]
            {
                new FileMove(Source + "\\img_1.CR2", Source + "\\Good\\5_img_1.CR2"),
                new FileMove(Source + "\\IMG_1.dng", Source + "\\Good\\5_IMG_1.dng"),
            },
            operation.Sidecars);
    }

    [Fact]
    public void Moved_photo_without_a_rating_loses_its_prefix()
    {
        Assert.Equal(new[] { "Good\\a.jpg" }, Targets(Assert.Single(Plan(Session(Photo("3_a.jpg", "Good"))).Operations)));
    }

    [Theory]
    [InlineData("a.jpg", 4, "4_a.jpg")]
    [InlineData("2_a.jpg", 4, "4_a.jpg")]
    [InlineData("2_a.jpg", null, "a.jpg")]
    public void Unassigned_photo_is_renamed_in_place(string name, int? rating, string target)
    {
        var operation = Assert.Single(Plan(Session(Photo(name, null, rating))).Operations);

        Assert.Equal(ApplyKind.Rename, operation.Kind);
        Assert.Null(operation.DestinationFolder);
        Assert.Equal(new[] { target }, Targets(operation));
    }

    [Fact]
    public void Photos_that_already_match_are_skipped_and_indexes_follow_the_session()
    {
        var plan = Plan(Session(Photo("a.jpg", null, null, "a.CR2"), Photo("3_b.jpg", null, 3), Photo("c.jpg", "Bad")));

        Assert.Equal(2, Assert.Single(plan.Operations).SessionIndex);
        Assert.Empty(Plan(Session()).Operations);
    }

    [Theory]
    [InlineData("IMG_0001.jpg", 3, "Good\\3_IMG_0001.jpg", "Good\\3_IMG_0001 (1).jpg")]
    [InlineData("IMG_0001 (1).jpg", null, "GOOD\\img_0001 (1).JPG", "Good\\IMG_0001 (1) (1).jpg")]
    public void Existing_file_forces_a_suffix(string name, int? rating, string existing, string target)
    {
        var operation = Assert.Single(Plan(Session(Photo(name, "Good", rating)), existing).Operations);

        Assert.True(operation.HasConflictSuffix);
        Assert.Equal(new[] { target }, Targets(operation));
    }

    [Fact]
    public void Sidecar_conflict_gives_the_photo_the_same_suffix()
    {
        var plan = Plan(Session(Photo("a.jpg", "Good", null, "a.CR2")), "Good\\a.cr2", "Good\\a (1).jpg");

        Assert.Equal(new[] { "Good\\a (2).jpg", "Good\\a (2).CR2" }, Targets(Assert.Single(plan.Operations)));
    }

    [Fact]
    public void Earlier_photo_gets_the_name_without_a_suffix()
    {
        var plan = Plan(Session(Photo("2_a.jpg", "Good", 5), Photo("a.jpg", "good", 5)));

        Assert.Equal(new[] { "Good\\5_a.jpg" }, Targets(plan.Operations[0]));
        Assert.Equal(new[] { "good\\5_a (1).jpg" }, Targets(plan.Operations[1]));
        Assert.Single(plan.FoldersToEnsure);
    }

    [Fact]
    public void Name_of_a_file_that_moves_away_is_still_taken()
    {
        // a.jpg leaves the folder, yet 3_a.jpg may not take its name.
        var plan = Plan(Session(Photo("3_a.jpg"), Photo("a.jpg", "Good")));

        Assert.Equal(new[] { "a (1).jpg" }, Targets(plan.Operations[0]));
    }

    [Fact]
    public void Sidecars_that_can_never_be_distinct_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => Plan(Session(Photo("a.jpg", "Good", 3, "a.CR2", "2_a.CR2"))));
    }

    [Fact]
    public void Ten_thousand_photos_are_planned_quickly()
    {
        var session = Session(Enumerable.Range(0, 10_000)
            .Select(i => Photo($"IMG_{i}.jpg", i % 3 == 0 ? null : "Good", i % 5 + 1, $"IMG_{i}.CR2")).ToArray());
        var snapshot = Snapshot(session, Enumerable.Range(0, 10_000).Select(i => $"Good\\{i % 5 + 1}_IMG_{i}.jpg").ToArray());

        var watch = Stopwatch.StartNew();
        var plan = ApplyPlanner.Plan(session, snapshot);

        Assert.Equal(10_000, plan.Operations.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Planning took {watch.Elapsed}.");
    }

    // Properties 25–28: kinds and names, uniqueness, minimal suffixes in Session order, determinism (Req 13).
    [Property(MaxTest = 500)]
    public void Plan_is_correct_unique_minimal_and_deterministic(
        byte[] sourceSeeds, byte[] goodSeeds, byte[] okaySeeds, byte[] choices)
    {
        // Small pools make collisions with existing files, moving files and other photos frequent.
        string[] stems = { "a", "3_a", "4_A", "a (1)", "3_a (1)", "b", "5_b", "a (2)" };
        string[] extensions = { ".jpg", ".JPEG", ".png", ".CR2", ".nef" };
        string[] Files(byte[]? seeds) => (seeds ?? Array.Empty<byte>())
            .Select(b => stems[b % stems.Length] + extensions[b / stems.Length % extensions.Length])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        int Choice(int i) => choices is { Length: > 0 } ? choices[i % choices.Length] + i : i;

        string[] sourceFiles = Files(sourceSeeds);
        string?[] folderPool = { null, "Good", "good", "Okay" };
        var photos = SidecarMatcher.Match(sourceFiles.Where(FileKinds.IsPhoto), sourceFiles.Where(FileKinds.IsRaw))
            .Select((p, i) => new PhotoEntry(
                p.FileName, p.RawSidecars, folderPool[Choice(i) % 4], Choice(i) / 4 % 6 is > 0 and var r ? r : null))
            .ToArray();
        var session = Session(photos);

        FolderSnapshot Build(Func<string[], IReadOnlyList<string>> order) => new(
            Source, order(sourceFiles),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["GOOD"] = order(Files(goodSeeds)),
                ["Okay"] = order(Files(okaySeeds)),
            });

        var plan = ApplyPlanner.Plan(session, Build(files => files));

        var occupied = sourceFiles.Select(f => $"{Source}\\{f}")
            .Concat(Files(goodSeeds).Select(f => $"{Source}\\Good\\{f}"))
            .Concat(Files(okaySeeds).Select(f => $"{Source}\\Okay\\{f}"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remaining = new Queue<ApplyOperation>(plan.Operations);

        for (int i = 0; i < photos.Length; i++)
        {
            var photo = photos[i];
            string[] sources = photo.RawSidecars.Prepend(photo.FileName).ToArray();
            if (photo.Folder is null && RatingPrefixCodec.Apply(photo.FileName, photo.Rating) == photo.FileName)
            {
                continue;
            }

            var operation = remaining.Dequeue();
            string directory = photo.Folder is null ? Source : $"{Source}\\{photo.Folder}";
            string[] Expected(int n) => sources
                .Select(name => RatingPrefixCodec.Apply(name, photo.Rating))
                .Select(name => $"{directory}\\{(n == 0 ? name : RatingPrefixCodec.WithConflictSuffix(name, n))}")
                .ToArray();

            var moves = operation.Sidecars.Prepend(operation.Photo).ToArray();
            string[] targets = moves.Select(move => move.TargetPath).ToArray();
            int suffix = Enumerable.Range(0, 100).First(n => Expected(n).SequenceEqual(targets, StringComparer.Ordinal));

            Assert.Equal((i, photo.FileName, photo.Folder, photo.Rating, suffix > 0),
                (operation.SessionIndex, operation.PhotoFileName, operation.DestinationFolder, operation.Rating, operation.HasConflictSuffix));
            Assert.Equal(photo.Folder is null ? ApplyKind.Rename : ApplyKind.Move, operation.Kind);
            Assert.Equal(sources.Select(name => $"{Source}\\{name}"), moves.Select(move => move.SourcePath));
            for (int smaller = 0; smaller < suffix; smaller++)
            {
                Assert.Contains(Expected(smaller), occupied.Contains);
            }

            Assert.All(targets, target => Assert.True(occupied.Add(target), $"Target already used: {target}"));
        }

        Assert.Empty(remaining);

        var again = ApplyPlanner.Plan(session, Build(files => files.Reverse().ToArray()));
        Assert.Equal(Describe(plan), Describe(again));
    }

    private static IEnumerable<string> Describe(ApplyPlan plan) => plan.Operations.Select(o =>
        $"{o with { Sidecars = Array.Empty<FileMove>() }} | {string.Join(", ", o.Sidecars)}");
}
