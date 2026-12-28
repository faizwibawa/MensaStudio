using MensaStudio.Core;
using MensaStudio.Core.Tests.Fakes;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class ApplySnapshotReaderTests
{
    private const string Source = "C:\\photos";

    private static SessionSnapshot Session(params string?[] folders) =>
        new(Source,
            folders.Select((folder, i) => new PhotoEntry($"IMG_{i}.jpg", Array.Empty<string>(), folder, null)).ToArray(),
            null);

    private static InMemoryFileSystem FileSystem(params string[] files)
    {
        var fs = new InMemoryFileSystem();
        fs.AddDirectory(Source);
        foreach (string file in files)
        {
            fs.AddFile(Path.Combine(Source, file));
        }

        return fs;
    }

    [Fact]
    public void Reads_all_source_files_and_only_assigned_subfolders()
    {
        var fs = FileSystem(
            "IMG_0.jpg", "IMG_0.CR2", "notes.txt", FileKinds.SessionFileName,
            "Good\\a.jpg", "Good\\b.txt", "Good\\deep\\c.jpg", "Other\\d.jpg");

        var snapshot = ApplySnapshotReader.Read(fs, Session("Good", null, "Good"));

        Assert.Equal(Source, snapshot.SourceFolder);
        Assert.Equal(
            new[] { "IMG_0.CR2", "IMG_0.jpg", FileKinds.SessionFileName, "notes.txt" }.Order(StringComparer.Ordinal),
            snapshot.SourceFileNames.Order(StringComparer.Ordinal));
        var folder = Assert.Single(snapshot.SubfolderFileNames);
        Assert.Equal("Good", folder.Key);
        Assert.Equal(new[] { "a.jpg", "b.txt" }, folder.Value.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Folder_names_match_ignoring_case_and_are_read_once()
    {
        var fs = FileSystem("GOOD\\a.jpg");

        var snapshot = ApplySnapshotReader.Read(fs, Session("good", "Good"));

        Assert.Single(snapshot.SubfolderFileNames);
        Assert.Equal(new[] { "a.jpg" }, snapshot.SubfolderFileNames["gOOd"]);
        Assert.Equal(2, fs.Operations.Count(o => o.Kind == FileSystemOperationKind.EnumerateFiles));
    }

    [Fact]
    public void Missing_subfolders_are_left_out_and_empty_ones_are_kept()
    {
        var fs = FileSystem();
        fs.AddDirectory(Path.Combine(Source, "Okay"));

        var snapshot = ApplySnapshotReader.Read(fs, Session("Good", "Okay"));

        Assert.Empty(Assert.Single(snapshot.SubfolderFileNames).Value);
        Assert.False(snapshot.SubfolderFileNames.ContainsKey("Good"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("C:\\other")]
    [InlineData("Good\\deep")]
    public void Assignments_that_are_not_direct_subfolders_are_never_read(string folder)
    {
        var fs = FileSystem("Good\\deep\\a.jpg");
        fs.AddFile("C:\\other\\b.jpg");

        Assert.Empty(ApplySnapshotReader.Read(fs, Session(folder)).SubfolderFileNames);
        Assert.All(fs.Operations, operation => Assert.Equal(Source, operation.Path));
    }

    [Theory]
    [InlineData(Source)]
    [InlineData(Source + "\\Good")]
    public void Unreadable_folder_is_reported_with_path_and_reason(string failing)
    {
        var fs = FileSystem("Good\\a.jpg");
        fs.FailEnumerate(failing);

        var ex = Assert.Throws<FolderReadException>(() => ApplySnapshotReader.Read(fs, Session("Good")));

        Assert.Equal(failing, ex.Path);
        Assert.False(string.IsNullOrWhiteSpace(ex.Reason));
    }

    [Fact]
    public void Reading_only_enumerates()
    {
        var fs = FileSystem("IMG_0.jpg", "Good\\a.jpg");

        ApplySnapshotReader.Read(fs, Session("Good", "Bad"));

        Assert.All(fs.Operations, operation => Assert.True(
            operation.Kind is FileSystemOperationKind.EnumerateFiles or FileSystemOperationKind.EnumerateDirectories));
    }

    [Fact]
    public void FoldersToEnsure_lists_distinct_move_destinations_in_plan_order()
    {
        static ApplyOperation Operation(int index, string? folder) => new(
            index, "a.jpg", folder is null ? ApplyKind.Rename : ApplyKind.Move, folder,
            new FileMove("s", "t"), Array.Empty<FileMove>(), false, null);

        var plan = new ApplyPlan(Source, new[]
        {
            Operation(0, "Okay"), Operation(1, null), Operation(2, "Good"), Operation(3, "okay"),
        });

        Assert.Equal(new[] { Source + "\\Okay", Source + "\\Good" }, plan.FoldersToEnsure);
        Assert.Empty(new ApplyPlan(Source, Array.Empty<ApplyOperation>()).FoldersToEnsure);
    }
}
