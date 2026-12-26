using PlxBookCompanion.Services;
using Xunit;

namespace PlxBookCompanion.Tests;

/// <summary>
/// A book's description as plain text before the app writes it to the files, the NFO or Plex
/// (TextCleanupService.CleanDescription).
/// </summary>
public class DescriptionCleanupTests
{
    // The start of Exoplanet's description as Audible gives it.
    const string Exoplanet =
        "<p>One crew. One planet. Three timelines. A thriller by Andy Weir (author of <i>Project Hail Mary, The Martian</i>).</p> " +
        "<p>When the starship Wild Blue Yonder is torn apart&nbsp;by a quantum anomaly&#8212;hunted, alone.</p> " +
        "<p><i>Exoplanet </i> is a propulsive sci-fi thriller.</p>";

    [Fact]
    public void Audibles_paragraphs_become_lines_without_tags()
    {
        Assert.Equal(
            "One crew. One planet. Three timelines. A thriller by Andy Weir (author of Project Hail Mary, The Martian).\n" +
            "When the starship Wild Blue Yonder is torn apart by a quantum anomaly\u2014hunted, alone.\n" +
            "Exoplanet is a propulsive sci-fi thriller.",
            TextCleanupService.CleanDescription(Exoplanet));
    }

    [Fact]
    public void Line_breaks_and_encoded_tags_are_handled()
    {
        Assert.Equal("First line\nSecond line\nThird",
            TextCleanupService.CleanDescription("First line<br>Second line<br />&lt;b&gt;Third&lt;/b&gt;"));
    }

    [Fact]
    public void Text_that_only_looks_like_a_tag_stays()
    {
        Assert.Equal("Love <3 and a < b > c",
            TextCleanupService.CleanDescription("Love &lt;3 and a < b > c"));
    }

    [Fact]
    public void Plain_text_is_left_as_it_is_and_cleaning_twice_changes_nothing()
    {
        const string plain = "A plain description.\nWith two paragraphs & an ampersand.";
        Assert.Equal(plain, TextCleanupService.CleanDescription(plain));

        var once = TextCleanupService.CleanDescription(Exoplanet);
        Assert.Equal(once, TextCleanupService.CleanDescription(once));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Nothing_gives_an_empty_string(string? description)
        => Assert.Equal("", TextCleanupService.CleanDescription(description));
}
