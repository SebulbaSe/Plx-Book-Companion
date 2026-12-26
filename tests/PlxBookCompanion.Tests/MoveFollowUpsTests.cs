using System.Text.Json;
using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

/// <summary>
/// Move Book's notes for books whose Plex metadata is not written yet (MoveFollowUps.cs):
/// which are finished now, which are given up, and how two notes are known to be one book.
/// </summary>
public class MoveFollowUpsTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 17, 0, 0);

    private static MoveFollowUp Note(string title, TimeSpan age) => new()
    {
        Title = title,
        Folder = $"/data/audiobooks/English/{title}",
        When = Now - age
    };

    [Fact]
    public void A_move_still_waiting_for_plex_is_left_to_itself()
    {
        var notes = new[] { Note("Just moved", TimeSpan.FromMinutes(2)), Note("App closed", TimeSpan.FromMinutes(5)) };

        Assert.Equal(new[] { "App closed" }, MoveFollowUps.Due(notes, Now).Select(n => n.Title));
    }

    [Fact]
    public void Due_notes_come_oldest_first_and_expired_ones_are_not_due()
    {
        var notes = new[]
        {
            Note("Yesterday", TimeSpan.FromDays(1)),
            Note("Last week", TimeSpan.FromDays(7)),
            Note("Two months ago", TimeSpan.FromDays(60)),
        };

        Assert.Equal(new[] { "Last week", "Yesterday" }, MoveFollowUps.Due(notes, Now).Select(n => n.Title));
        Assert.Equal(new[] { "Two months ago" }, MoveFollowUps.Expired(notes, Now).Select(n => n.Title));
    }

    [Theory]
    [InlineData("/data/audiobooks/English/Émile Zola/Book", "/data/audiobooks/English/Émile Zola/Book/")]
    [InlineData("/data/audiobooks/English/Émile Zola/Book", "\\data\\audiobooks\\English\\Émile Zola\\Book")]
    public void One_folder_written_two_ways_is_one_book(string a, string b)
    {
        Assert.True(MoveFollowUps.SameFolder(a, b));
    }

    [Fact]
    public void A_decomposed_name_from_the_mac_matches_the_composed_one_plex_reports()
    {
        var composed = "/data/audiobooks/English/Émile Zola";
        var decomposed = composed.Normalize(System.Text.NormalizationForm.FormD);

        Assert.NotEqual(composed, decomposed);
        Assert.True(MoveFollowUps.SameFolder(composed, decomposed));
        Assert.False(MoveFollowUps.SameFolder(composed, "/data/audiobooks/English/Émile Zola, Victor Hugo"));
    }

    [Fact]
    public void The_note_keeps_its_short_names_on_disk()
    {
        var json = JsonSerializer.Serialize(new MoveFollowUp
        {
            LibraryKey = "6",
            LibraryName = "Audiobooks - English",
            Folder = "/data/audiobooks/English/A/B",
            Author = "A",
            Title = "B",
            HasNfo = true,
            When = Now,
            Device = "Laptop"
        });

        foreach (var name in new[] { "libraryKey", "library", "folder", "author", "title", "nfo", "when", "device" })
            Assert.Contains($"\"{name}\":", json);
        Assert.True(JsonSerializer.Deserialize<MoveFollowUp>(json)!.HasNfo);
    }
}
