using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

/// <summary>The check made before a zip is deleted (ZipContents.cs, linked in).</summary>
public class ZipContentsTests
{
    private static ZipContent F(string path, long bytes = 10) => new(path, bytes);

    [Fact]
    public void Junk_and_a_single_wrapping_folder_are_left_out()
    {
        var expected = ZipContents.Expected(new[]
            { F("Dune/", 0), F("Dune/01.mp3"), F("Dune/CD 2/02.mp3"), F("__MACOSX/Dune/._01.mp3"), F("Dune/.DS_Store") });

        Assert.Equal(new[] { "01.mp3", "CD 2/02.mp3" }, expected.Select(e => e.Path));
    }

    [Fact]
    public void Several_folders_or_a_loose_file_keep_their_paths()
    {
        Assert.Equal(new[] { "A/1.mp3", "B/1.mp3" }, ZipContents.Expected(new[] { F("A/1.mp3"), F("B/1.mp3") }).Select(e => e.Path));
        Assert.Equal(new[] { "A/1.mp3", "2.mp3" }, ZipContents.Expected(new[] { F("A/1.mp3"), F("2.mp3") }).Select(e => e.Path));
    }

    [Fact]
    public void Nothing_is_missing_when_every_file_is_there_whatever_else_the_folder_holds()
        => Assert.Empty(ZipContents.Missing(new[] { F("H\u00f6st.mp3"), F("CD 2/02.mp3") },
            new[] { F("Ho\u0308st.mp3"), F("cd 2/02.mp3"), F("cover.jpg") }));

    [Fact]
    public void A_file_that_is_gone_or_cut_short_is_missing()
        => Assert.Equal(new[] { "1.mp3", "2.mp3" }, ZipContents.Missing(new[] { F("1.mp3"), F("2.mp3"), F("3.mp3") },
            new[] { F("2.mp3", 4), F("3.mp3") }));

    [Fact]
    public void An_entry_pointing_outside_the_folder_counts_as_missing()
        => Assert.Equal(new[] { "../evil.mp3" }, ZipContents.Missing(
            ZipContents.Expected(new[] { F("../evil.mp3"), F("1.mp3") }), new[] { F("1.mp3") }));
}
