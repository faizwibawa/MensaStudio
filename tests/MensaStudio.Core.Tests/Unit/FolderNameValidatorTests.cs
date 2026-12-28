using FsCheck.Xunit;
using MensaStudio.Core;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class FolderNameValidatorTests
{
    private const string Allowed = "abcXYZ019 -_.()[]éÄ+&'";

    private static readonly string[] Reserved =
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM9", "LPT1", "LPT9", "COM¹", "COM²", "LPT³",
    };

    [Theory]
    [InlineData("Good")]
    [InlineData("Very good photos")]
    [InlineData("2024-06 Trip (best)")]
    [InlineData(".hidden")]
    [InlineData("CONSOLE")]
    [InlineData("COM10")]
    [InlineData("LPT0")]
    [InlineData("Café")]
    public void Valid_names_have_no_violations(string name)
    {
        Assert.Empty(FolderNameValidator.Validate(name));
    }

    [Fact]
    public void Empty_name_has_no_violations()
    {
        Assert.Empty(FolderNameValidator.Validate(""));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("what?")]
    [InlineData("star*")]
    [InlineData("<x>")]
    [InlineData("pipe|")]
    [InlineData("quote\"")]
    [InlineData("tab\there")]
    public void Invalid_characters_are_reported(string name)
    {
        Assert.Contains(FolderNameRule.InvalidCharacter, FolderNameValidator.Validate(name));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    public void Dot_and_dot_dot_are_reported_only_as_such(string name)
    {
        Assert.Equal(new[] { FolderNameRule.DotOrDotDot }, FolderNameValidator.Validate(name));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("Nul")]
    [InlineData("nul.txt")]
    [InlineData("aux.tar.gz")]
    [InlineData("COM1")]
    [InlineData("lpt9")]
    [InlineData("com¹")]
    [InlineData("LPT³.log")]
    [InlineData("PRN  .txt")]
    public void Reserved_device_names_are_reported(string name)
    {
        Assert.Equal(new[] { FolderNameRule.ReservedDeviceName }, FolderNameValidator.Validate(name));
    }

    [Theory]
    [InlineData("Good ")]
    [InlineData("Good.")]
    [InlineData(" ")]
    public void Trailing_space_or_period_is_reported(string name)
    {
        Assert.Equal(new[] { FolderNameRule.TrailingSpaceOrPeriod }, FolderNameValidator.Validate(name));
    }

    [Fact]
    public void Length_limit_is_sixty_four_characters()
    {
        Assert.Empty(FolderNameValidator.Validate(new string('a', 64)));
        Assert.Equal(new[] { FolderNameRule.TooLong }, FolderNameValidator.Validate(new string('a', 65)));
    }

    [Fact]
    public void Several_rules_are_reported_in_enum_order()
    {
        var rules = FolderNameValidator.Validate("CON?" + new string('a', 70) + ".");

        Assert.Equal(
            new[] { FolderNameRule.InvalidCharacter, FolderNameRule.TrailingSpaceOrPeriod, FolderNameRule.TooLong },
            rules);
        Assert.Equal(
            new[] { FolderNameRule.ReservedDeviceName, FolderNameRule.TrailingSpaceOrPeriod },
            FolderNameValidator.Validate("CON."));
    }

    [Fact]
    public void ValidateAll_flags_case_insensitive_duplicates_on_every_slot()
    {
        var result = FolderNameValidator.ValidateAll(
            new string?[] { "Good", "Okay", "good", null, "", null, "", "GOOD", "Bad?" });

        Assert.Equal(9, result.Count);
        Assert.Equal(new[] { FolderNameRule.Duplicate }, result[0]);
        Assert.Empty(result[1]);
        Assert.Equal(new[] { FolderNameRule.Duplicate }, result[2]);
        Assert.Empty(result[3]);
        Assert.Empty(result[4]);
        Assert.Equal(new[] { FolderNameRule.Duplicate }, result[7]);
        Assert.Equal(new[] { FolderNameRule.InvalidCharacter }, result[8]);
    }

    [Fact]
    public void ValidateAll_puts_duplicate_after_the_name_rules()
    {
        var result = FolderNameValidator.ValidateAll(new string?[] { "nul", "NUL" });

        Assert.Equal(new[] { FolderNameRule.ReservedDeviceName, FolderNameRule.Duplicate }, result[0]);
        Assert.Equal(new[] { FolderNameRule.ReservedDeviceName, FolderNameRule.Duplicate }, result[1]);
    }

    [Fact]
    public void Default_mapping_is_valid()
    {
        Assert.All(FolderNameValidator.ValidateAll(FolderMapping.Default.Slots), Assert.Empty);
    }

    // Property 37: Folder name validation detects each rule (Req 19.4).
    [Property(MaxTest = 300)]
    public void Validation_detects_each_rule(
        byte[] nameSeeds, byte variant, byte position, byte reservedSeed, bool upper, bool withExtension)
    {
        string valid = ValidName(nameSeeds);
        Assert.Empty(FolderNameValidator.Validate(valid));

        switch (variant % 5)
        {
            case 0:
            {
                char[] invalid = { '/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0', '\u001F' };
                string name = valid.Insert(position % (valid.Length + 1), invalid[position % invalid.Length].ToString());
                Assert.Contains(FolderNameRule.InvalidCharacter, FolderNameValidator.Validate(name));
                break;
            }

            case 1:
                Assert.Contains(FolderNameRule.TrailingSpaceOrPeriod, FolderNameValidator.Validate(valid + (upper ? " " : ".")));
                break;

            case 2:
                Assert.Contains(
                    FolderNameRule.TooLong,
                    FolderNameValidator.Validate(valid + new string('x', FolderNameValidator.MaxLength + 1 - valid.Length)));
                break;

            case 3:
            {
                string reserved = Reserved[reservedSeed % Reserved.Length];
                reserved = upper ? reserved.ToUpperInvariant() : reserved.ToLowerInvariant();
                string name = withExtension ? reserved + ".txt" : reserved;
                Assert.Contains(FolderNameRule.ReservedDeviceName, FolderNameValidator.Validate(name));
                break;
            }

            default:
            {
                string other = upper ? valid.ToUpperInvariant() : valid.ToLowerInvariant();
                var slots = new string?[9];
                slots[position % 9] = valid;
                slots[(position % 9 + 1 + reservedSeed % 8) % 9] = other;
                var result = FolderNameValidator.ValidateAll(slots);
                for (int i = 0; i < 9; i++)
                {
                    Assert.Equal(slots[i] is not null, result[i].Contains(FolderNameRule.Duplicate));
                }

                break;
            }
        }
    }

    /// <summary>Builds a valid 1–64 character name from allowed characters.</summary>
    private static string ValidName(byte[]? seeds)
    {
        seeds = seeds is { Length: > 0 } ? seeds : new byte[] { 0 };
        var chars = seeds.Take(FolderNameValidator.MaxLength).Select(b => Allowed[b % Allowed.Length]).ToArray();

        if (chars[^1] is ' ' or '.')
        {
            chars[^1] = 'a';
        }

        string name = new(chars);
        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        if (Reserved.Contains(stem, StringComparer.OrdinalIgnoreCase) || stem.Equals("LPT¹", StringComparison.OrdinalIgnoreCase))
        {
            name = "x" + name[1..];
        }

        return name;
    }
}
