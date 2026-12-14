using FsCheck.Xunit;
using MensaStudio.Core;
using MensaStudio.Core.Tests.Generators;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class SessionCommandsTests
{
    private static PhotoEntry Photo(string name, string? folder = null, int? rating = null) =>
        new(name, Array.Empty<string>(), folder, rating);

    private static Session ThreePhotos(int current = 0) =>
        new("C:\\photos", new[] { Photo("a.jpg"), Photo("b.jpg", "Good", 3), Photo("c.jpg", rating: 5) }, current);

    private static Session Empty() => new("C:\\photos", Array.Empty<PhotoEntry>(), 0);

    [Fact]
    public void AssignSlot_sets_the_folder_and_moves_forward()
    {
        var session = ThreePhotos();

        var outcome = SessionCommands.AssignSlot(session, FolderMapping.Default, 3);

        Assert.Equal(AssignSlotOutcome.Assigned, outcome);
        Assert.Equal("Bad", session[0].Folder);
        Assert.Equal(1, session.CurrentIndex);
    }

    [Fact]
    public void AssignSlot_replaces_an_existing_folder()
    {
        var session = ThreePhotos(current: 1);

        SessionCommands.AssignSlot(session, FolderMapping.Default, 9);

        Assert.Equal("Unsure", session[1].Folder);
        Assert.Equal(3, session[1].Rating);
        Assert.Equal(2, session.CurrentIndex);
    }

    [Fact]
    public void AssignSlot_on_the_last_photo_stays_there()
    {
        var session = ThreePhotos(current: 2);

        SessionCommands.AssignSlot(session, FolderMapping.Default, 1);

        Assert.Equal("Good", session[2].Folder);
        Assert.Equal(2, session.CurrentIndex);
    }

    [Fact]
    public void AssignSlot_with_an_unmapped_key_changes_nothing()
    {
        var session = ThreePhotos();
        var before = session.Snapshot();

        var outcome = SessionCommands.AssignSlot(session, FolderMapping.Default, 4);

        Assert.Equal(AssignSlotOutcome.UnmappedKey, outcome);
        Assert.Equal(before, session.Snapshot());
        Assert.Equal(0L, session.Version);
    }

    [Fact]
    public void AssignSlot_rejects_slots_outside_one_to_nine()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionCommands.AssignSlot(ThreePhotos(), FolderMapping.Default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionCommands.AssignSlot(ThreePhotos(), FolderMapping.Default, 10));
    }

    [Fact]
    public void ClearFolder_removes_the_assignment_without_moving()
    {
        var session = ThreePhotos(current: 1);

        Assert.True(SessionCommands.ClearFolder(session));
        Assert.Null(session[1].Folder);
        Assert.Equal(3, session[1].Rating);
        Assert.Equal(1, session.CurrentIndex);
        Assert.False(SessionCommands.ClearFolder(session));
    }

    [Fact]
    public void Rate_sets_and_clears_the_rating_without_moving()
    {
        var session = ThreePhotos();

        Assert.True(SessionCommands.Rate(session, 4));
        Assert.Equal(4, session[0].Rating);
        Assert.False(SessionCommands.Rate(session, 4));
        Assert.True(SessionCommands.Rate(session, null));
        Assert.Null(session[0].Rating);
        Assert.Equal(0, session.CurrentIndex);
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionCommands.Rate(session, 6));
    }

    [Fact]
    public void Commands_on_an_empty_session_change_nothing()
    {
        var session = Empty();

        Assert.Equal(AssignSlotOutcome.NoPhoto, SessionCommands.AssignSlot(session, FolderMapping.Default, 1));
        Assert.Equal(AssignSlotOutcome.NoPhoto, SessionCommands.AssignSlot(session, FolderMapping.Default, 4));
        Assert.False(SessionCommands.ClearFolder(session));
        Assert.False(SessionCommands.Rate(session, 3));
        Assert.Equal(0L, session.Version);
        Assert.Equal(-1, session.CurrentIndex);
    }

    [Fact]
    public void Replacing_the_mapping_keeps_existing_assignments()
    {
        var session = ThreePhotos();
        SessionCommands.AssignSlot(session, FolderMapping.Default, 2);

        var renamed = new FolderMapping(new string?[] { "Keep", "Maybe", "Drop", null, null, null, null, null, "Later" });
        SessionCommands.AssignSlot(session, renamed, 1);

        Assert.Equal("Okay", session[0].Folder);   // no longer mapped, still kept
        Assert.Equal("Keep", session[1].Folder);
        Assert.Equal(2, session.CurrentIndex);
    }

    // Property 11: Folder commands change only the current photo's assignment (Req 7.1–7.4, 7.7, 7.10).
    [Property(Arbitrary = new[] { typeof(PhotoArbitraries) }, MaxTest = 300)]
    public void Folder_commands_change_only_the_current_assignment(
        PhotoEntryList list, byte currentSeed, byte slotSeed, byte[] mappingSeeds, bool clear)
    {
        var photos = list.Entries;
        if (photos.Count == 0)
        {
            return;
        }

        int current = currentSeed % photos.Count;
        int slot = slotSeed % 9 + 1;
        var seeds = mappingSeeds ?? Array.Empty<byte>();
        var mapping = new FolderMapping(Enumerable.Range(0, 9)
            .Select(i => i < seeds.Length && seeds[i] % 3 != 0 ? $"Folder{seeds[i]}" : null)
            .ToArray());
        var session = new Session("C:\\photos", photos, current);
        var before = session.Snapshot().Photos;

        var expected = before.ToArray();
        int expectedIndex = current;
        if (clear)
        {
            SessionCommands.ClearFolder(session);
            expected[current] = expected[current] with { Folder = null };
        }
        else
        {
            var outcome = SessionCommands.AssignSlot(session, mapping, slot);
            if (mapping[slot] is { } folder)
            {
                Assert.Equal(AssignSlotOutcome.Assigned, outcome);
                expected[current] = expected[current] with { Folder = folder };
                expectedIndex = Math.Min(current + 1, photos.Count - 1);
            }
            else
            {
                Assert.Equal(AssignSlotOutcome.UnmappedKey, outcome);
            }
        }

        Assert.Equal(expected, session.Snapshot().Photos);
        Assert.Equal(expectedIndex, session.CurrentIndex);
    }

    // Property 12: Rating commands change only the current photo's rating (Req 8.1–8.4).
    [Property(Arbitrary = new[] { typeof(PhotoArbitraries) }, MaxTest = 300)]
    public void Rating_commands_change_only_the_current_rating(PhotoEntryList list, byte currentSeed, byte ratingSeed)
    {
        var photos = list.Entries;
        if (photos.Count == 0)
        {
            return;
        }

        int current = currentSeed % photos.Count;
        int? rating = ratingSeed % 6 == 0 ? null : ratingSeed % 6;
        var session = new Session("C:\\photos", photos, current);

        var expected = session.Snapshot().Photos.ToArray();
        expected[current] = expected[current] with { Rating = rating };

        SessionCommands.Rate(session, rating);
        var once = session.Snapshot();
        SessionCommands.Rate(session, rating);

        Assert.Equal(expected, once.Photos);
        Assert.Equal(current, session.CurrentIndex);
        Assert.Equal(once, session.Snapshot());
    }
}
