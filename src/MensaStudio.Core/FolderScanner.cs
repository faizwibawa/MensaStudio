using System.Security;

namespace MensaStudio.Core;

/// <summary>
/// Enumerates the Photos and RAW files directly inside a Source_Folder and orders them (Req 2, 3).
/// </summary>
/// <remarks>
/// Only <see cref="IFileSystem.EnumerateFileNames"/> is used, so subfolders and everything inside them are
/// excluded by construction (Req 2.2). MensaStudio's own files (Session_File, its save temp file and the
/// Apply_Log) are dropped (Req 2.3). Remaining names are split into Photos and RAW files by their final
/// extension (Req 2.1) and paired by <see cref="SidecarMatcher.Match"/> (Req 3).
/// </remarks>
public sealed class FolderScanner
{
    private readonly IFileSystem _fs;

    public FolderScanner(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        _fs = fs;
    }

    /// <summary>Scans <paramref name="sourceFolder"/> (a full path).</summary>
    /// <exception cref="FolderReadException">The folder cannot be enumerated (Req 1.7).</exception>
    public ScanResult Scan(string sourceFolder)
    {
        ArgumentNullException.ThrowIfNull(sourceFolder);

        IReadOnlyList<string> fileNames;
        try
        {
            fileNames = _fs.EnumerateFileNames(sourceFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            throw new FolderReadException(sourceFolder, ex);
        }

        var photos = new List<string>();
        var raws = new List<string>();
        bool hasSessionFile = false;

        foreach (string name in fileNames)
        {
            if (FileKinds.IsAppFile(name))
            {
                if (string.Equals(name, FileKinds.SessionFileName, StringComparison.OrdinalIgnoreCase))
                {
                    hasSessionFile = true;
                }

                continue;
            }

            if (FileKinds.IsPhoto(name))
            {
                photos.Add(name);
            }
            else if (FileKinds.IsRaw(name))
            {
                raws.Add(name);
            }
        }

        return new ScanResult(sourceFolder, SidecarMatcher.Match(photos, raws), hasSessionFile);
    }
}

/// <summary>Locates the Unsure_Folder of a Source_Folder (Req 1.3, 1.4, 16.7).</summary>
public static class UnsureFolderResolver
{
    /// <summary>The Unsure_Folder name; matched case-insensitively (Req 16.7).</summary>
    public const string UnsureFolderName = "Unsure";

    /// <summary>
    /// Full path of the direct subfolder of <paramref name="sourceFolder"/> named <c>Unsure</c> (compared
    /// OrdinalIgnoreCase, using the folder's on-disk spelling), or <c>null</c> when there is none or the
    /// Source_Folder cannot be enumerated (Req 1.4).
    /// </summary>
    public static string? Resolve(IFileSystem fs, string sourceFolder)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(sourceFolder);

        IReadOnlyList<string> directoryNames;
        try
        {
            directoryNames = fs.EnumerateDirectoryNames(sourceFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }

        foreach (string name in directoryNames)
        {
            if (string.Equals(name, UnsureFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(sourceFolder, name);
            }
        }

        return null;
    }
}
