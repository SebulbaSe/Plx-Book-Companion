using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

/// <summary>How the series is put into a book's title and taken out again (SeriesTitles.cs, linked in).</summary>
public class SeriesTitlesTests
{
    [Theory]
    [InlineData("Frank Herbert - Dune Sequence", "Dune Sequence")]
    [InlineData("Dune Sequence", "Dune Sequence")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_series_is_the_last_part_of_the_collection(string? collection, string? expected) =>
        Assert.Equal(expected, SeriesTitles.NameOf(collection));

    [Theory]
    [InlineData("Dune", "Dune Sequence", 12, "Dune - Dune Sequence 12")]
    [InlineData("Dune - Dune Sequence 12", "Dune Sequence", 12, "Dune - Dune Sequence 12")]
    [InlineData("Dune - Dune Sequence", "Dune Sequence", 12, "Dune - Dune Sequence 12")]
    [InlineData("Dune", "Dune Sequence", null, "Dune - Dune Sequence")]
    [InlineData("Dune", null, 12, "Dune")]
    [InlineData("Catch-22 - A Novel", null, null, "Catch-22 - A Novel")]
    public void The_full_title_carries_the_series_once(string title, string? series, int? part, string expected) =>
        Assert.Equal(expected, SeriesTitles.Full(title, series, part));

    [Theory]
    [InlineData("Dune - Dune Sequence 12", "Dune Sequence", 12, "Dune")]
    [InlineData("Catch-22 - A Novel", "War Books", 1, "Catch-22 - A Novel")]
    public void The_bare_title_loses_only_its_own_series(string title, string? series, int? part, string expected) =>
        Assert.Equal(expected, SeriesTitles.Bare(title, series, part));
}
