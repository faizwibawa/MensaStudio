namespace MensaStudio.Core;

/// <summary>Computes the Apply_Plan (Req 13). Pure: performs no I/O and is deterministic (Req 13.10, 13.13).</summary>
public static class ApplyPlanner
{
    /// <summary>
    /// Plans a move for every Photo with a Folder_Assignment and an in-place rename for every other Photo whose
    /// file name does not match its Rating; RAW_Sidecars follow their Photo. No target equals a file in the
    /// snapshot, even one that the plan moves away, or another target, so execution never overwrites a file.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Files of one Photo would get the same target name whatever the Conflict_Suffix. This cannot happen for
    /// RAW_Sidecars found by <see cref="SidecarMatcher"/>, which share the Photo's full Base_Name.
    /// </exception>
    public static ApplyPlan Plan(SessionSnapshot session, FolderSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(snapshot);

        string source = session.SourceFolder;
        var taken = TakenPaths(source, snapshot);
        var operations = new List<ApplyOperation>();

        for (int i = 0; i < session.Photos.Count; i++)
        {
            PhotoEntry photo = session.Photos[i];
            string photoTarget = RatingPrefixCodec.Apply(photo.FileName, photo.Rating);

            if (photo.Folder is null && string.Equals(photoTarget, photo.FileName, StringComparison.Ordinal))
            {
                // Nothing to change; the sidecars stay untouched too (Req 13.5).
                continue;
            }

            string directory = photo.Folder is null ? source : Path.Combine(source, photo.Folder);
            var baseNames = new List<string>(1 + photo.RawSidecars.Count) { photoTarget };
            baseNames.AddRange(photo.RawSidecars.Select(raw => RatingPrefixCodec.Apply(raw, photo.Rating)));

            // The suffix goes before the extension, so names that are distinct now stay distinct with any suffix,
            // and equal names would stay equal and never resolve.
            if (baseNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != baseNames.Count)
            {
                throw new ArgumentException(
                    $"Photo '{photo.FileName}' and its RAW files would get the same target name.", nameof(session));
            }

            // Smallest suffix, shared by the photo and its sidecars, that makes every target free (Req 13.7).
            int suffix = 0;
            string[] targets = TargetPaths(directory, baseNames, suffix);
            while (targets.Any(taken.Contains))
            {
                targets = TargetPaths(directory, baseNames, ++suffix);
            }

            taken.UnionWith(targets);

            operations.Add(new ApplyOperation(
                i,
                photo.FileName,
                photo.Folder is null ? ApplyKind.Rename : ApplyKind.Move,
                photo.Folder,
                new FileMove(Path.Combine(source, photo.FileName), targets[0]),
                photo.RawSidecars.Select((raw, s) => new FileMove(Path.Combine(source, raw), targets[s + 1])).ToArray(),
                suffix > 0,
                photo.Rating));
        }

        return new ApplyPlan(source, operations);
    }

    private static HashSet<string> TakenPaths(string source, FolderSnapshot snapshot)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        taken.UnionWith(snapshot.SourceFileNames.Select(name => Path.Combine(source, name)));
        foreach (var (folder, names) in snapshot.SubfolderFileNames)
        {
            string directory = Path.Combine(source, folder);
            taken.UnionWith(names.Select(name => Path.Combine(directory, name)));
        }

        return taken;
    }

    private static string[] TargetPaths(string directory, List<string> baseNames, int suffix) =>
        baseNames
            .Select(name => Path.Combine(directory, suffix == 0 ? name : RatingPrefixCodec.WithConflictSuffix(name, suffix)))
            .ToArray();
}
