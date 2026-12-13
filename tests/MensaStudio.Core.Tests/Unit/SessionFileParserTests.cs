using System.Text;
using FsCheck.Xunit;
using MensaStudio.Core;
using MensaStudio.Core.Tests.Generators;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class SessionFileParserTests
{
    private const string Header = "# MensaStudio session v1";

    private static SessionParseResult Parse(params string[] lines) =>
        SessionFileParser.Parse(string.Join("\r\n", lines) + "\r\n");

    [Fact]
    public void Parses_entries_and_current_line()
    {
        var result = Parse(
            Header,
            "#current=IMG_0103.jpg",
            "IMG_0101.jpg\tGood\t5",
            "IMG_0102.jpg\tUnsure\t",
            "IMG_0103.jpg\t\t3",
            "IMG_0104.jpg\t\t");

        Assert.Empty(result.Skipped);
        Assert.Equal("IMG_0103.jpg", result.Records.CurrentFileName);
        Assert.Equal(
            new[]
            {
                new SessionRecord("IMG_0101.jpg", "Good", 5),
                new SessionRecord("IMG_0102.jpg", "Unsure", null),
                new SessionRecord("IMG_0103.jpg", null, 3),
                new SessionRecord("IMG_0104.jpg", null, null),
            },
            result.Records.Entries);
    }

    [Fact]
    public void Header_only_file_has_no_entries_and_no_current()
    {
        var result = Parse(Header);

        Assert.Empty(result.Records.Entries);
        Assert.Null(result.Records.CurrentFileName);
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public void Empty_text_parses_to_empty_set()
    {
        var result = SessionFileParser.Parse(string.Empty);

        Assert.Equal(SessionRecordSet.Empty, result.Records);
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public void Missing_current_line_leaves_current_null()
    {
        var result = Parse(Header, "a.jpg\t\t");

        Assert.Null(result.Records.CurrentFileName);
        Assert.Single(result.Records.Entries);
    }

    [Fact]
    public void Accepts_bom_and_lf_line_endings_in_bytes()
    {
        byte[] body = Encoding.UTF8.GetBytes(Header + "\n#current=b.jpg\na.jpg\tGood\t\nb.jpg\t\t2");
        byte[] content = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray();

        var result = SessionFileParser.Parse(content);

        Assert.Empty(result.Skipped);
        Assert.Equal("b.jpg", result.Records.CurrentFileName);
        Assert.Equal(new[] { "a.jpg", "b.jpg" }, result.Records.Entries.Select(e => e.FileName));
    }

    [Fact]
    public void Accepts_bom_in_string()
    {
        var result = SessionFileParser.Parse("\uFEFF" + Header + "\r\na.jpg\t\t\r\n");

        Assert.Empty(result.Skipped);
        Assert.Single(result.Records.Entries);
    }

    [Fact]
    public void Ignores_empty_lines_and_comment_lines()
    {
        var result = Parse(Header, "", "# a comment", "a.jpg\t\t1", "", "#another");

        Assert.Empty(result.Skipped);
        Assert.Single(result.Records.Entries);
    }

    [Fact]
    public void Photo_named_with_hash_is_an_entry()
    {
        var result = Parse(Header, "#1.jpg\tGood\t");

        Assert.Equal(new SessionRecord("#1.jpg", "Good", null), Assert.Single(result.Records.Entries));
    }

    [Fact]
    public void Entry_named_current_before_and_after_real_current_line_stays_an_entry()
    {
        var result = Parse(
            Header,
            "#current=x.jpg\tGood\t5",
            "#current=#current=x.jpg",
            "#current=y.jpg\t\t");

        Assert.Empty(result.Skipped);
        Assert.Equal("#current=x.jpg", result.Records.CurrentFileName);
        Assert.Equal(new[] { "#current=x.jpg", "#current=y.jpg" }, result.Records.Entries.Select(e => e.FileName));
    }

    [Fact]
    public void First_tab_free_current_line_wins()
    {
        var result = Parse(Header, "#current=a.jpg", "#current=b.jpg", "a.jpg\t\t", "b.jpg\t\t");

        Assert.Equal("a.jpg", result.Records.CurrentFileName);
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public void Skips_malformed_lines_with_line_numbers_and_reasons()
    {
        var result = Parse(
            Header,                    // 1
            "#current=a.jpg",          // 2
            "a.jpg\tGood\t3",          // 3 kept
            "no-tabs-here.jpg",        // 4 wrong field count
            "b.jpg\tGood",             // 5 wrong field count
            "c.jpg\tGood\t3\textra",   // 6 wrong field count
            "\tGood\t3",               // 7 empty name
            "d.jpg\tGood\t6",          // 8 invalid rating
            "e.jpg\t\t0",              // 9 invalid rating
            "f.jpg\t\t12",             // 10 invalid rating
            "A.JPG\tBad\t1",           // 11 duplicate
            "g.jpg\t\t ");             // 12 invalid rating (space)

        Assert.Equal(
            new[]
            {
                new SkippedLine(4, SkipReason.WrongFieldCount),
                new SkippedLine(5, SkipReason.WrongFieldCount),
                new SkippedLine(6, SkipReason.WrongFieldCount),
                new SkippedLine(7, SkipReason.EmptyFileName),
                new SkippedLine(8, SkipReason.InvalidRating),
                new SkippedLine(9, SkipReason.InvalidRating),
                new SkippedLine(10, SkipReason.InvalidRating),
                new SkippedLine(11, SkipReason.DuplicateFileName),
                new SkippedLine(12, SkipReason.InvalidRating),
            },
            result.Skipped);
        Assert.Equal(new SessionRecord("a.jpg", "Good", 3), Assert.Single(result.Records.Entries));
    }

    [Fact]
    public void Invalid_utf8_throws_SessionFileReadException()
    {
        byte[] content = Encoding.UTF8.GetBytes(Header + "\r\na").Concat(new byte[] { 0xC3, 0x28 }).ToArray();

        var ex = Assert.Throws<SessionFileReadException>(() => SessionFileParser.Parse(content, @"C:\p\MensaStudio.session.txt"));
        Assert.Equal(@"C:\p\MensaStudio.session.txt", ex.Path);
    }

    [Property(Arbitrary = new[] { typeof(PhotoArbitraries) }, MaxTest = 300)]
    public void Print_parse_round_trip(SessionRecordSet set)
    {
        string printed = SessionFilePrinter.Print(set);

        var parsed = SessionFileParser.Parse(printed);
        var parsedFromBytes = SessionFileParser.Parse(SessionFilePrinter.PrintBytes(set));

        Assert.Empty(parsed.Skipped);
        Assert.Equal(set, parsed.Records);
        Assert.Equal(set, parsedFromBytes.Records);
        Assert.Equal(printed, SessionFilePrinter.Print(parsed.Records));
    }

    [Property(Arbitrary = new[] { typeof(PhotoArbitraries) }, MaxTest = 300)]
    public void Lf_endings_bom_blank_and_comment_lines_are_tolerated(SessionRecordSet set)
    {
        string printed = SessionFilePrinter.Print(set);
        string variant = "\uFEFF" + printed.Replace("\r\n", "\n\n# note\n");

        var parsed = SessionFileParser.Parse(variant);

        Assert.Empty(parsed.Skipped);
        Assert.Equal(set, parsed.Records);
    }
}
