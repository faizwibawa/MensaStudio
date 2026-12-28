namespace MensaStudio.Core;

/// <summary>A reason a folder name in the Folder_Mapping is rejected (Req 19.4).</summary>
public enum FolderNameRule
{
    /// <summary>Contains a character Windows does not allow in a file name.</summary>
    InvalidCharacter,

    /// <summary>Is exactly <c>.</c> or <c>..</c>.</summary>
    DotOrDotDot,

    /// <summary>Is a reserved device name such as <c>CON</c> or <c>nul.txt</c>.</summary>
    ReservedDeviceName,

    /// <summary>Ends with a space or a period.</summary>
    TrailingSpaceOrPeriod,

    /// <summary>Is longer than <see cref="FolderNameValidator.MaxLength"/> characters.</summary>
    TooLong,

    /// <summary>Equals another slot's name, ignoring case.</summary>
    Duplicate,
}

/// <summary>
/// Validates destination folder names for the Folder_Mapping (Req 19.4).
/// The rules are the Windows ones, independent of the platform the code runs on.
/// </summary>
public static class FolderNameValidator
{
    /// <summary>Longest allowed folder name, in UTF-16 characters.</summary>
    public const int MaxLength = 64;

    // Same set as Path.GetInvalidFileNameChars() on Windows: control characters 0–31 and " < > | : * ? \ /
    private static readonly HashSet<char> InvalidCharacters = BuildInvalidCharacters();

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³",
        "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>
    /// Returns the rules a single name breaks, in <see cref="FolderNameRule"/> order, each at most once.
    /// An empty name (an Unmapped_Key) has no violations. Never reports <see cref="FolderNameRule.Duplicate"/>.
    /// </summary>
    public static IReadOnlyList<FolderNameRule> Validate(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
        {
            return Array.Empty<FolderNameRule>();
        }

        var rules = new List<FolderNameRule>();

        if (name.Any(InvalidCharacters.Contains))
        {
            rules.Add(FolderNameRule.InvalidCharacter);
        }

        bool isDotOrDotDot = name is "." or "..";
        if (isDotOrDotDot)
        {
            rules.Add(FolderNameRule.DotOrDotDot);
        }

        if (IsReservedDeviceName(name))
        {
            rules.Add(FolderNameRule.ReservedDeviceName);
        }

        // "." and ".." already have their own rule.
        if (!isDotOrDotDot && name[^1] is ' ' or '.')
        {
            rules.Add(FolderNameRule.TrailingSpaceOrPeriod);
        }

        if (name.Length > MaxLength)
        {
            rules.Add(FolderNameRule.TooLong);
        }

        return rules;
    }

    /// <summary>
    /// Validates every slot. Null or empty slots are unmapped and have no violations.
    /// Non-empty names equal ignoring case all get <see cref="FolderNameRule.Duplicate"/>, after their own rules.
    /// </summary>
    /// <returns>One list per slot, in slot order.</returns>
    public static IReadOnlyList<IReadOnlyList<FolderNameRule>> ValidateAll(IReadOnlyList<string?> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in slots)
        {
            if (!string.IsNullOrEmpty(slot))
            {
                counts[slot] = counts.GetValueOrDefault(slot) + 1;
            }
        }

        var result = new IReadOnlyList<FolderNameRule>[slots.Count];
        for (int i = 0; i < slots.Count; i++)
        {
            string? slot = slots[i];
            if (string.IsNullOrEmpty(slot))
            {
                result[i] = Array.Empty<FolderNameRule>();
                continue;
            }

            var rules = Validate(slot);
            if (counts[slot] > 1)
            {
                rules = rules.Append(FolderNameRule.Duplicate).ToArray();
            }

            result[i] = rules;
        }

        return result;
    }

    /// <summary>Checks the part before the first period, with trailing spaces trimmed, so <c>nul.txt</c> counts.</summary>
    private static bool IsReservedDeviceName(string name)
    {
        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        return ReservedNames.Contains(stem);
    }

    private static HashSet<char> BuildInvalidCharacters()
    {
        var set = new HashSet<char> { '"', '<', '>', '|', ':', '*', '?', '\\', '/' };
        for (char c = '\0'; c < ' '; c++)
        {
            set.Add(c);
        }

        return set;
    }
}
