namespace MensaStudio.Core;

/// <summary>Counts shown in the Apply_Preview (Req 14.2).</summary>
/// <param name="MovesPerFolder">
/// Photos moved per destination folder, in plan order. Names are grouped OrdinalIgnoreCase and shown with the
/// spelling of the first occurrence.
/// </param>
/// <param name="SidecarCount">RAW_Sidecars moved or renamed.</param>
/// <param name="UnassignedPhotoCount">Photos in the Session without a Folder_Assignment, renamed or not.</param>
/// <param name="RenameCount">In-place renames.</param>
/// <param name="ConflictCount">Operations whose target names have a Conflict_Suffix.</param>
public sealed record ApplyPlanSummary(
    IReadOnlyList<(string Folder, int PhotoCount)> MovesPerFolder,
    int SidecarCount,
    int UnassignedPhotoCount,
    int RenameCount,
    int ConflictCount);

/// <summary>Derives the <see cref="ApplyPlanSummary"/> from an Apply_Plan.</summary>
public static class ApplyPlanSummarizer
{
    /// <param name="plan">The plan to summarize.</param>
    /// <param name="session">The snapshot <paramref name="plan"/> was computed from.</param>
    public static ApplyPlanSummary Summarize(ApplyPlan plan, SessionSnapshot session)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(session);

        // GroupBy keeps first-occurrence order and the first spelling as the key.
        var movesPerFolder = plan.Operations
            .Where(operation => operation.Kind == ApplyKind.Move)
            .GroupBy(operation => operation.DestinationFolder!, StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Key, group.Count()))
            .ToArray();

        return new ApplyPlanSummary(
            movesPerFolder,
            plan.Operations.Sum(operation => operation.Sidecars.Count),
            session.Photos.Count(photo => photo.Folder is null),
            plan.Operations.Count(operation => operation.Kind == ApplyKind.Rename),
            plan.Operations.Count(operation => operation.HasConflictSuffix));
    }
}
