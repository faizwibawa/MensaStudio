using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MensaStudio.Core;

/// <summary>Result of <see cref="SettingsStore.Load"/>.</summary>
/// <param name="Mapping">The mapping to use; the default one when the file is absent or invalid.</param>
/// <param name="ResetToDefaults">True when an existing file was rejected, so the user must be told (Req 19.8).</param>
/// <param name="Reason">Why the file was rejected; null unless <paramref name="ResetToDefaults"/> is true.</param>
public sealed record SettingsLoadResult(FolderMapping Mapping, bool ResetToDefaults, string? Reason);

/// <summary>Loads and saves the Folder_Mapping as <c>settings.json</c> (Req 19).</summary>
public sealed class SettingsStore
{
    private const int FormatVersion = 1;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        // Keeps names such as "Café" readable; the file is never embedded in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IFileSystem _fs;
    private readonly string _settingsPath;

    public SettingsStore(IFileSystem fs, string settingsPath)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentException.ThrowIfNullOrEmpty(settingsPath);
        _fs = fs;
        _settingsPath = settingsPath;
    }

    /// <summary><c>%AppData%\MensaStudio\settings.json</c>.</summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MensaStudio", "settings.json");

    /// <summary>
    /// Loads the mapping. Never throws and never writes: an absent file gives the defaults without a notice
    /// (Req 19.7); an unreadable or invalid file gives the defaults with a reason (Req 19.8).
    /// </summary>
    public SettingsLoadResult Load()
    {
        try
        {
            if (!_fs.FileExists(_settingsPath))
            {
                return new SettingsLoadResult(FolderMapping.Default, false, null);
            }

            string json = StrictUtf8.GetString(_fs.ReadAllBytes(_settingsPath));
            return TryDeserialize(json, out string? reason) is { } mapping
                ? new SettingsLoadResult(mapping, false, null)
                : new SettingsLoadResult(FolderMapping.Default, true, reason);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Deleted between the check and the read: same as absent.
            return new SettingsLoadResult(FolderMapping.Default, false, null);
        }
        catch (DecoderFallbackException)
        {
            return new SettingsLoadResult(FolderMapping.Default, true, "The file is not valid UTF-8 text.");
        }
        catch (Exception ex)
        {
            return new SettingsLoadResult(FolderMapping.Default, true, ex.Message);
        }
    }

    /// <summary>
    /// Writes the mapping through a temporary file, creating the directory if needed (Req 19.3).
    /// A mapping that <see cref="Load"/> would not give back is refused, leaving the existing file untouched.
    /// </summary>
    /// <exception cref="SettingsWriteException">The file could not be written (Req 19.11).</exception>
    public void Save(FolderMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);

        string json = Serialize(mapping);
        if (TryDeserialize(json, out string? reason) is not { } readBack)
        {
            throw new SettingsWriteException(_settingsPath, reason!);
        }

        if (!readBack.Slots.SequenceEqual(mapping.Slots.Select(EmptyToNull), StringComparer.Ordinal))
        {
            throw new SettingsWriteException(_settingsPath, "A folder name contains text that cannot be stored.");
        }

        try
        {
            string? directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                _fs.CreateDirectory(directory);
            }

            string temp = _settingsPath + ".tmp";
            _fs.WriteAllBytesDurable(temp, StrictUtf8.GetBytes(json));
            _fs.ReplaceFile(temp, _settingsPath);
        }
        catch (Exception ex)
        {
            throw new SettingsWriteException(_settingsPath, ex);
        }
    }

    /// <summary>Returns the JSON text for a mapping; unmapped slots become <c>""</c>.</summary>
    public static string Serialize(FolderMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var content = new { version = FormatVersion, folders = mapping.Slots.Select(slot => slot ?? "").ToArray() };
        return JsonSerializer.Serialize(content, SerializerOptions);
    }

    /// <summary>
    /// Parses settings JSON. Returns null with a <paramref name="reason"/> when it is malformed, does not have
    /// exactly nine string <c>folders</c>, or a name breaks a rule of <see cref="FolderNameValidator"/>.
    /// The <c>version</c> value is not checked.
    /// </summary>
    public static FolderMapping? TryDeserialize(string json, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(json);

        // Editors such as older Notepad versions add a byte order mark.
        if (json.StartsWith('\uFEFF'))
        {
            json = json[1..];
        }

        var slots = new string?[FolderMapping.SlotCount];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("folders", out var folders)
                || folders.ValueKind != JsonValueKind.Array)
            {
                reason = "The \"folders\" list is missing.";
                return null;
            }

            if (folders.GetArrayLength() != slots.Length
                || folders.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            {
                reason = $"The \"folders\" list must contain exactly {slots.Length} text values.";
                return null;
            }

            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = EmptyToNull(folders[i].GetString());
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // GetString throws InvalidOperationException for escapes that are not valid text, such as "\ud800".
            reason = $"The file is not valid JSON: {ex.Message}";
            return null;
        }

        var violations = FolderNameValidator.ValidateAll(slots);
        for (int i = 0; i < slots.Length; i++)
        {
            if (violations[i].Count > 0)
            {
                reason = $"The folder name for key {i + 1} is not valid ({string.Join(", ", violations[i])}).";
                return null;
            }
        }

        reason = null;
        return new FolderMapping(slots);
    }

    private static string? EmptyToNull(string? slot) => string.IsNullOrEmpty(slot) ? null : slot;
}
