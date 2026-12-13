using MensaStudio.Core;
using MensaStudio.Core.Tests.Fakes;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class FolderScannerTests
{
    private const string Root = @"C:\photos";

    private static InMemoryFileSystem FolderWith(params string[] fileNames)
    {
        var fs = new InMemoryFileSystem();
        fs.AddDirectory(Root);
        foreach (string name in fileNames)
        {
            fs.AddFile(Path.Combine(Root, name));
        }

        return fs;
    }

    [Fact]
    public void Lists_photos_in_natural_order_with_matched_sidecars()
    {
        var fs = FolderWith("IMG_10.jpg", "IMG_2.JPG", "IMG_2.cr2", "IMG_2.DNG", "orphan.nef", "notes.txt", "IMG_1.jpg.txt");

        var result = new FolderScanner(fs).Scan(Root);

        Assert.Equal(Root, result.SourceFolder);
        Assert.False(result.HasSessionFile);
        Assert.Equal(new[] { "IMG_2.JPG", "IMG_10.jpg" }, result.Photos.Select(p => p.FileName));
        Assert.Equal(new[] { "IMG_2.cr2", "IMG_2.DNG" }, result.Photos[0].RawSidecars);
        Assert.Empty(result.Photos[1].RawSidecars);
    }

    [Fact]
    public void Excludes_subfolders_and_their_contents()
    {
        var fs = FolderWith("a.jpg");
        fs.AddDirectory(Path.Combine(Root, "x.jpg"));
        fs.AddFile(Path.Combine(Root, "Good", "nested.jpg"));
        fs.AddFile(Path.Combine(Root, "Good", "deeper", "nested2.png"));

        var result = new FolderScanner(fs).Scan(Root);

        Assert.Equal(new[] { "a.jpg" }, result.Photos.Select(p => p.FileName));
    }

    [Fact]
    public void Excludes_app_files_and_reports_session_file_presence()
    {
        var fs = FolderWith("a.jpg", "mensastudio.SESSION.txt", FileKinds.SessionTempFileName, FileKinds.ApplyLogFileName);

        var result = new FolderScanner(fs).Scan(Root);

        Assert.True(result.HasSessionFile);
        Assert.Equal(new[] { "a.jpg" }, result.Photos.Select(p => p.FileName));
    }

    [Fact]
    public void Temp_file_alone_does_not_count_as_session_file()
    {
        var fs = FolderWith("a.jpg", FileKinds.SessionTempFileName);

        Assert.False(new FolderScanner(fs).Scan(Root).HasSessionFile);
    }

    [Fact]
    public void Empty_folder_yields_no_photos()
    {
        var fs = FolderWith("IMG_1.cr2", "readme.md");

        Assert.Empty(new FolderScanner(fs).Scan(Root).Photos);
    }

    [Fact]
    public void Unreadable_folder_throws_FolderReadException_with_path()
    {
        var fs = FolderWith("a.jpg");
        fs.FailEnumerate(Root);

        var ex = Assert.Throws<FolderReadException>(() => new FolderScanner(fs).Scan(Root));
        Assert.Equal(Root, ex.Path);
        Assert.False(string.IsNullOrEmpty(ex.Reason));
    }

    [Fact]
    public void Missing_folder_throws_FolderReadException()
    {
        var fs = new InMemoryFileSystem();

        var ex = Assert.Throws<FolderReadException>(() => new FolderScanner(fs).Scan(@"C:\gone"));
        Assert.Equal(@"C:\gone", ex.Path);
    }

    [Theory]
    [InlineData("Unsure")]
    [InlineData("unsure")]
    [InlineData("UNSURE")]
    public void Resolver_finds_unsure_folder_case_insensitively_with_disk_spelling(string folderName)
    {
        var fs = FolderWith("a.jpg");
        fs.AddDirectory(Path.Combine(Root, "Good"));
        fs.AddDirectory(Path.Combine(Root, folderName));

        Assert.Equal(Path.Combine(Root, folderName), UnsureFolderResolver.Resolve(fs, Root));
    }

    [Fact]
    public void Resolver_returns_null_when_unsure_folder_is_missing()
    {
        var fs = FolderWith("a.jpg", "Unsure");   // a file named Unsure is not a folder
        fs.AddDirectory(Path.Combine(Root, "Good", "Unsure"));   // nested, not direct

        Assert.Null(UnsureFolderResolver.Resolve(fs, Root));
    }

    [Fact]
    public void Resolver_returns_null_when_source_folder_cannot_be_read()
    {
        var fs = FolderWith("a.jpg");
        fs.AddDirectory(Path.Combine(Root, "Unsure"));
        fs.FailEnumerate(Root);

        Assert.Null(UnsureFolderResolver.Resolve(fs, Root));
        Assert.Null(UnsureFolderResolver.Resolve(fs, @"C:\gone"));
    }
}

/// <summary>Scanner and resolver against a real temp directory (Req 1.7, 2.2, 2.3, 16.7).</summary>
public sealed class FolderScannerIntegrationTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "MensaStudio.Tests", Guid.NewGuid().ToString("N"));

    public FolderScannerIntegrationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void Touch(params string[] relative)
    {
        string path = Path.Combine(_root, Path.Combine(relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Array.Empty<byte>());
    }

    [Fact]
    public void Scans_real_folder()
    {
        Touch("IMG_2.jpg");
        Touch("IMG_2.CR2");
        Touch("IMG_10.png");
        Touch(FileKinds.SessionFileName);
        Touch(FileKinds.SessionTempFileName);
        Touch(FileKinds.ApplyLogFileName);
        Touch("unsure", "IMG_3.jpg");
        Directory.CreateDirectory(Path.Combine(_root, "x.jpg"));

        var fs = new PhysicalFileSystem();
        var result = new FolderScanner(fs).Scan(_root);

        Assert.True(result.HasSessionFile);
        Assert.Equal(new[] { "IMG_2.jpg", "IMG_10.png" }, result.Photos.Select(p => p.FileName));
        Assert.Equal(new[] { "IMG_2.CR2" }, result.Photos[0].RawSidecars);
        Assert.Equal(Path.Combine(_root, "unsure"), UnsureFolderResolver.Resolve(fs, _root));
    }

    [Fact]
    public void Missing_real_folder_throws_FolderReadException()
    {
        string missing = Path.Combine(_root, "does-not-exist");

        var ex = Assert.Throws<FolderReadException>(() => new FolderScanner(new PhysicalFileSystem()).Scan(missing));
        Assert.Equal(missing, ex.Path);
        Assert.Null(UnsureFolderResolver.Resolve(new PhysicalFileSystem(), missing));
    }
}
