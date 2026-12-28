namespace MensaStudio.Core;

/// <summary>What an <see cref="ApplyOperation"/> does with a Photo (Req 13.11).</summary>
public enum ApplyKind
{
    /// <summary>Move into a direct subfolder of the Source_Folder (Req 13.1).</summary>
    Move,

    /// <summary>Rename in place within the Source_Folder (Req 13.2, 13.3).</summary>
    Rename,
}

/// <summary>One file going from one full path to another.</summary>
public sealed record FileMove(string SourcePath, string TargetPath);

/// <summary>The planned action for one Photo and its RAW_Sidecars (Req 13.11).</summary>
/// <param name="SessionIndex">Zero-based position of the Photo in the Session.</param>
/// <param name="PhotoFileName">Current file name of the Photo.</param>
/// <param name="Kind">Move or in-place rename.</param>
/// <param name="DestinationFolder">Destination folder name for a move; null for a rename.</param>
/// <param name="Photo">Source and target path of the Photo.</param>
/// <param name="Sidecars">Source and target path of each RAW_Sidecar.</param>
/// <param name="HasConflictSuffix">Whether a Conflict_Suffix was added to the target names.</param>
/// <param name="Rating">Rating of the Photo, or null.</param>
public sealed record ApplyOperation(
    int SessionIndex,
    string PhotoFileName,
    ApplyKind Kind,
    string? DestinationFolder,
    FileMove Photo,
    IReadOnlyList<FileMove> Sidecars,
    bool HasConflictSuffix,
    int? Rating);

/// <summary>All operations of one apply run, in Session order (Req 13.12).</summary>
public sealed record ApplyPlan(string SourceFolder, IReadOnlyList<ApplyOperation> Operations)
{
    /// <summary>
    /// Distinct destination folder paths in plan order, compared OrdinalIgnoreCase with the spelling of the first
    /// occurrence. Computed on each access. Folder names are not validated here (Req 15.11 leaves that to the executor).
    /// </summary>
    public IReadOnlyList<string> FoldersToEnsure =>
        Operations
            .Where(operation => operation.DestinationFolder is not null)
            .Select(operation => Path.Combine(SourceFolder, operation.DestinationFolder!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
