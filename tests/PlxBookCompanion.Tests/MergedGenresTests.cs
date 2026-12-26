using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

/// <summary>
/// The genres Move Book takes off a book in Plex (MergedGenres.cs): an ID3v2.3 tag's
/// merged genre goes once each part is a genre of the book's own, and nothing else goes.
/// </summary>
public class MergedGenresTests
{
    [Fact]
    public void A_merged_genre_whose_parts_are_all_genres_of_their_own_is_found()
    {
        var genres = new[]
        {
            "Suspense/Crime Thriller/Espionage/Inspired by True Crime/Conspiracy Thriller",
            "Suspense", "Crime Thriller", "Espionage", "Inspired by True Crime", "Conspiracy Thriller",
        };

        Assert.Equal(new[] { genres[0] }, MergedGenres.In(genres));
    }

    [Fact]
    public void A_merged_genre_stays_while_a_part_is_missing()
    {
        Assert.Empty(MergedGenres.In(new[] { "Crime/Thriller/Murder", "Crime", "Thriller" }));
    }

    [Fact]
    public void A_real_genre_with_a_slash_stays()
    {
        Assert.Empty(MergedGenres.In(new[] { "Pop/Rock", "Biographies" }));
    }

    [Fact]
    public void Parts_match_without_regard_to_case_or_spaces_around_the_slash()
    {
        Assert.Equal(new[] { "crime / THRILLER" }, MergedGenres.In(new[] { "crime / THRILLER", "Crime", "Thriller" }));
    }

    [Fact]
    public void Plain_genres_and_empty_values_are_never_merged()
    {
        Assert.Empty(MergedGenres.In(new[] { "Crime", "", "  ", null, "/", "Crime/" }));
    }

    [Fact]
    public void The_same_merged_genre_is_named_once()
    {
        Assert.Single(MergedGenres.In(new[] { "Crime/Thriller", "crime/thriller", "Crime", "Thriller" }));
    }
}
