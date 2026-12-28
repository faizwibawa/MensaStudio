using System.Security;

namespace MensaStudio.Core;

/// <summary>File names present when the Apply_Plan is computed (Req 13.10).</summary>
/// <param name="SourceFolder">Full path of the Source_Folder.</param>
/// <param name="SourceFileNames">Names of all files directly inside the Source_Folder, of any type.</param>
/// <param name="SubfolderFileNames">
/// Names of all files directly inside each destination subfolder that exists, keyed by folder name (OrdinalIgnoreCase).
/// </param>
public sealed record FolderSnapshot(
    string SourceFolder,
    IReadOnlyList<string> SourceFileNames,
    IReadOnlyDictionary<string, IReadOnlyList<string>> SubfolderFileNames);

/// <summary>Reads the <see cref="FolderSnapshot"/> the Apply_Planner works from. Never changes the file system.</summary>
public static class ApplySnapshotReader
{
    /// <summary>
    /// Reads the names directly inside the Source_Folder and inside each existing direct subfolder named by a
    /// Folder_Assignment. Subfolders are found by listing the Source_Folder, so an assignment such as <c>..</c>
    /// or an absolute path never causes a read elsewhere.
    /// </summary>
    /// <exception cref="FolderReadException">One of the folders cannot be read (Req 14.7).</exception>
    public static FolderSnapshot Read(IFileSystem fs, SessionSnapshot session)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(session);

        string sourceFolder = session.SourceFolder;
        var assigned = session.Photos
            .Select(photo => photo.Folder)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var sourceFileNames = ReadNames(sourceFolder, fs.EnumerateFileNames);
        var subfolders = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

        if (assigned.Count > 0)
        {
            foreach (string name in ReadNames(sourceFolder, fs.EnumerateDirectoryNames).Where(assigned.Contains))
            {
                subfolders[name] = ReadNames(Path.Combine(sourceFolder, name), fs.EnumerateFileNames);
            }
        }

        return new FolderSnapshot(sourceFolder, sourceFileNames, subfolders);
    }

    private static IReadOnlyList<string> ReadNames(string folder, Func<string, IReadOnlyList<string>> enumerate)
    {
        try
        {
            return enumerate(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            throw new FolderReadException(folder, ex);
        }
    }
}
