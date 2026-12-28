using FsCheck.Xunit;
using MensaStudio.Core;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class ApplyPlanSummarizerTests
{
    private const string Source = "C:\\photos";

    private static PhotoEntry Photo(string name, string? folder = null, int? rating = null, params string[] raws) =>
        new(name, raws, folder, rating);

    private static ApplyPlanSummary Summarize(string[] goodFiles, params PhotoEntry[] photos)
    {
        var session = new SessionSnapshot(Source, photos, null);
        var snapshot = new FolderSnapshot(
            Source,
            photos.SelectMany(p => p.RawSidecars.Prepend(p.FileName)).ToArray(),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { ["Good"] = goodFiles });
        return ApplyPlanSummarizer.Summarize(ApplyPlanner.Plan(session, snapshot), session);
    }

    [Fact]
    public void Counts_every_category()
    {
        var summary = Summarize(
            new[] { "b.jpg" },
            Photo("a.jpg", "Okay", null, "a.CR2", "a.dng"),
            Photo("b.jpg", "Good"),                          // conflicts with Good\b.jpg
            Photo("c.jpg", "okay"),
            Photo("d.jpg", null, 4, "d.CR2"),                // renamed in place
            Photo("e.jpg", null, null, "e.CR2"));            // unchanged, sidecar not counted

        Assert.Equal(new[] { ("Okay", 2), ("Good", 1) }, summary.MovesPerFolder);
        Assert.Equal(3, summary.SidecarCount);
        Assert.Equal(2, summary.UnassignedPhotoCount);
        Assert.Equal(1, summary.RenameCount);
        Assert.Equal(1, summary.ConflictCount);
    }

    [Fact]
    public void Plan_without_operations_still_counts_unassigned_photos()
    {
        var summary = Summarize(Array.Empty<string>(), Photo("a.jpg"), Photo("3_b.jpg", null, 3));

        Assert.Empty(summary.MovesPerFolder);
        Assert.Equal((0, 2, 0, 0),
            (summary.SidecarCount, summary.UnassignedPhotoCount, summary.RenameCount, summary.ConflictCount));
    }

    // Property 29: Preview summary counts equal plan counts (Req 14.2).
    [Property(MaxTest = 300)]
    public void Summary_counts_equal_plan_counts(byte[] seeds)
    {
        string?[] folders = { null, "Good", "good", "Okay", "OKAY" };
        var photos = (seeds ?? Array.Empty<byte>()).Select((b, i) => Photo(
            // Pairs such as 1_p0.jpg and 2_p0.jpg compete for the same target name.
            $"{i % 2 + 1}_p{i / 2}.jpg", folders[b % 5], b / 5 % 6 is > 0 and var r ? r : null,
            b >= 128 ? new[] { $"{i % 2 + 1}_p{i / 2}.CR2" } : Array.Empty<string>())).ToArray();
        var session = new SessionSnapshot(Source, photos, null);
        var plan = ApplyPlanner.Plan(session, new FolderSnapshot(
            Source, photos.Select(p => p.FileName).ToArray(), new Dictionary<string, IReadOnlyList<string>>()));

        var summary = ApplyPlanSummarizer.Summarize(plan, session);

        // Independent tally in one pass over the plan.
        var moves = new List<(string Folder, int Count)>();
        int sidecars = 0, renames = 0, conflicts = 0;
        foreach (var operation in plan.Operations)
        {
            sidecars += operation.Sidecars.Count;
            conflicts += operation.HasConflictSuffix ? 1 : 0;
            if (operation.DestinationFolder is not { } folder)
            {
                renames++;
                continue;
            }

            int index = moves.FindIndex(m => m.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                moves.Add((folder, 1));
            }
            else
            {
                moves[index] = (moves[index].Folder, moves[index].Count + 1);
            }
        }

        Assert.Equal(moves, summary.MovesPerFolder);
        Assert.Equal((sidecars, photos.Count(p => p.Folder is null), renames, conflicts),
            (summary.SidecarCount, summary.UnassignedPhotoCount, summary.RenameCount, summary.ConflictCount));
    }
}
