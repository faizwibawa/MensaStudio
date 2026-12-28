using System.Text;
using FsCheck.Xunit;
using MensaStudio.Core;
using MensaStudio.Core.Tests.Fakes;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class SettingsStoreTests
{
    private const string Dir = "C:\\AppData\\MensaStudio";
    private const string SettingsFile = Dir + "\\settings.json";

    private static FolderMapping Mapping(params string?[] names) =>
        new(names.Concat(Enumerable.Repeat<string?>(null, FolderMapping.SlotCount - names.Length)).ToArray());

    private static string Json(params string[] names) =>
        "{\"version\":1,\"folders\":[" + string.Join(",", names.Select(n => $"\"{n}\"")) + "]}";

    [Fact]
    public void Default_path_is_under_app_data()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        Assert.Equal(Path.Combine(appData, "MensaStudio", "settings.json"), SettingsStore.DefaultPath);
    }

    [Fact]
    public void Absent_file_gives_defaults_without_a_notice()
    {
        var result = new SettingsStore(new InMemoryFileSystem(), SettingsFile).Load();

        Assert.Equal(new SettingsLoadResult(FolderMapping.Default, false, null), result);
    }

    [Fact]
    public void Save_creates_the_directory_and_load_returns_the_mapping()
    {
        var fs = new InMemoryFileSystem();
        var store = new SettingsStore(fs, SettingsFile);
        var mapping = Mapping("Keep", null, "Café & más");

        store.Save(mapping);

        Assert.True(fs.HasFile(SettingsFile));
        Assert.False(fs.HasFile(SettingsFile + ".tmp"));
        Assert.Equal(new SettingsLoadResult(mapping, false, null), store.Load());
        Assert.Contains("Café & más", Encoding.UTF8.GetString(fs.GetFileContent(SettingsFile)!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"folders\":\"Good\"}")]
    [InlineData("{\"folders\":[\"Good\"]}")]
    [InlineData("{\"folders\":[\"a\",\"b\",\"c\",\"d\",\"e\",\"f\",\"g\",\"h\",9]}")]
    [InlineData("{\"folders\":[\"a\",\"b\",\"c\",\"d\",\"e\",\"f\",\"g\",\"h\",null]}")]
    [InlineData("{\"folders\":[\"\\ud800\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\"]}")]
    [InlineData("{\"folders\":[\"nul\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\"]}")]
    [InlineData("{\"folders\":[\"Good\",\"good\",\"\",\"\",\"\",\"\",\"\",\"\",\"\"]}")]
    public void Invalid_file_gives_defaults_with_a_reason_and_is_left_untouched(string text)
    {
        var fs = new InMemoryFileSystem();
        fs.AddFile(SettingsFile, text);
        byte[] before = fs.GetFileContent(SettingsFile)!.ToArray();

        var result = new SettingsStore(fs, SettingsFile).Load();

        Assert.Equal(FolderMapping.Default, result.Mapping);
        Assert.True(result.ResetToDefaults);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Equal(before, fs.GetFileContent(SettingsFile));
    }

    [Fact]
    public void Invalid_utf8_and_unreadable_files_give_defaults_with_a_reason()
    {
        var fs = new InMemoryFileSystem();
        fs.AddFile(SettingsFile, new byte[] { 0x7B, 0xFF, 0x7D });
        var store = new SettingsStore(fs, SettingsFile);
        Assert.Equal("The file is not valid UTF-8 text.", store.Load().Reason);

        fs.FailReadWhen(_ => true);
        var result = store.Load();
        Assert.True(result.ResetToDefaults);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    [Fact]
    public void Reason_names_the_key_with_the_invalid_folder()
    {
        Assert.Null(SettingsStore.TryDeserialize(Json("Good", "a?", "", "", "", "", "", "", ""), out string? reason));
        Assert.Contains("key 2", reason);
        Assert.Contains(nameof(FolderNameRule.InvalidCharacter), reason);
    }

    [Fact]
    public void Byte_order_mark_is_accepted()
    {
        var fs = new InMemoryFileSystem();
        fs.AddFile(SettingsFile, Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(Json("Keep", "", "", "", "", "", "", "", ""))).ToArray());

        Assert.Equal(new SettingsLoadResult(Mapping("Keep"), false, null), new SettingsStore(fs, SettingsFile).Load());
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("write")]
    [InlineData("replace")]
    public void Failed_save_reports_the_path_and_keeps_the_old_file(string step)
    {
        var fs = new InMemoryFileSystem();
        var store = new SettingsStore(fs, SettingsFile);
        store.Save(Mapping("Old"));

        switch (step)
        {
            case "directory": fs.FailCreateDirectoryWhen(_ => true); break;
            case "write": fs.FailWriteWhen(_ => true); break;
            default: fs.FailReplaceWhen(_ => true); break;
        }

        var ex = Assert.Throws<SettingsWriteException>(() => store.Save(Mapping("New")));

        Assert.Equal(SettingsFile, ex.Path);
        Assert.False(string.IsNullOrWhiteSpace(ex.Reason));
        Assert.Equal(Mapping("Old"), store.Load().Mapping);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("a/b")]
    public void Save_refuses_a_mapping_that_would_not_load_back(string name)
    {
        var fs = new InMemoryFileSystem();

        Assert.Throws<SettingsWriteException>(() => new SettingsStore(fs, SettingsFile).Save(Mapping(name)));
        Assert.False(fs.HasFile(SettingsFile));
    }

    [Fact]
    public void Save_refuses_a_name_that_is_not_valid_unicode()
    {
        // Built at run time: attribute data cannot hold a lone surrogate.
        var fs = new InMemoryFileSystem();
        var mapping = Mapping("bad" + (char)0xD800);

        Assert.Throws<SettingsWriteException>(() => new SettingsStore(fs, SettingsFile).Save(mapping));
        Assert.False(fs.HasFile(SettingsFile));
    }

    // Property 38: Settings round trip (Req 19.9).
    [Property(MaxTest = 300)]
    public void Serialize_then_deserialize_returns_the_same_mapping(byte[] seeds)
    {
        const string allowed = "abcXYZ019 -_.()[]éÄ写+&'";
        seeds ??= Array.Empty<byte>();

        // The digit prefix keeps names unique and never reserved; the suffix avoids a trailing space or period.
        var slots = new string?[FolderMapping.SlotCount];
        for (int i = 0; i < slots.Length; i++)
        {
            var own = seeds.Where((_, index) => index % slots.Length == i).ToArray();
            slots[i] = own.Length == 0 || own[0] % 4 == 0
                ? null
                : $"{i}{new string(own.Take(60).Select(b => allowed[b % allowed.Length]).ToArray())}z";
        }

        var mapping = new FolderMapping(slots);

        Assert.Equal(mapping, SettingsStore.TryDeserialize(SettingsStore.Serialize(mapping), out string? reason));
        Assert.Null(reason);
    }
}

public sealed class SettingsStoreIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MensaStudio.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Saves_and_loads_on_disk_and_overwrites_the_previous_file()
    {
        string path = Path.Combine(_root, "MensaStudio", "settings.json");
        var store = new SettingsStore(new PhysicalFileSystem(), path);
        var renamed = new FolderMapping(new string?[] { "Keep", null, null, null, null, null, null, null, "Later" });

        store.Save(FolderMapping.Default);
        store.Save(renamed);

        Assert.Equal(new SettingsLoadResult(renamed, false, null), store.Load());
        Assert.Equal(new[] { path }, Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Locked_file_is_reported_and_keeps_its_content()
    {
        string path = Path.Combine(_root, "settings.json");
        var store = new SettingsStore(new PhysicalFileSystem(), path);
        store.Save(FolderMapping.Default);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var other = new FolderMapping(new string?[] { "Keep", null, null, null, null, null, null, null, null });
            Assert.Equal(path, Assert.Throws<SettingsWriteException>(() => store.Save(other)).Path);
        }

        Assert.Equal(FolderMapping.Default, store.Load().Mapping);
    }
}
