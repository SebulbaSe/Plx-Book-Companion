using Xunit;
using FluentAssertions;
using PlxBookCompanion.Helpers;

namespace PlxBookCompanion.Tests;

/// <summary>
/// Tests for the app's ReleaseDates: the date Plex sorts an author's books by.
/// Year-only, Plex was sent yyyy-01-01 and the books of one year came out in title order.
/// </summary>
public class ReleaseDatesTests
{
    [Theory]
    [InlineData("20180928", "2018-09-28")]                // Storytel latestReleaseDate
    [InlineData("2017-02-27", "2017-02-27")]              // Audible release_date
    [InlineData(" 2017-02-27T00:00:00Z ", "2017-02-27")]
    [InlineData("2017", null)]
    [InlineData("2017-02-30", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalize_ReadsTheSourcesFormats(string? input, string? expected)
    {
        ReleaseDates.Normalize(input).Should().Be(expected);
    }

    [Fact]
    public void For_SeriesPart_IsTheYearsNthDay()
    {
        // Three parts of a series came out in 2020: in part order, not title order.
        ReleaseDates.For(2020, seriesPart: 1).Should().Be("2020-01-01");
        ReleaseDates.For(2020, seriesPart: 2).Should().Be("2020-01-02");
        ReleaseDates.For(2020, seriesPart: 8).Should().Be("2020-01-08");
        ReleaseDates.For(2020, seriesPart: 40).Should().Be("2020-02-09");
    }

    [Fact]
    public void For_SeriesPart_WinsOverTheEditionDate()
    {
        // The edition date is the audiobook's: part 1 on 30 Dec would sort after parts 2 and 3.
        ReleaseDates.For(2020, seriesPart: 1, editionDate: "2020-12-30").Should().Be("2020-01-01");
    }

    [Fact]
    public void For_SeriesPartBeyondTheYear_IsTheLastDay()
    {
        ReleaseDates.For(2021, seriesPart: 400).Should().Be("2021-12-31");
        ReleaseDates.For(2020, seriesPart: 366).Should().Be("2020-12-31"); // leap year
    }

    [Fact]
    public void For_OutsideASeries_UsesTheEditionDateInTheYear()
    {
        ReleaseDates.For(2021, editionDate: "20210226").Should().Be("2021-02-26");
    }

    [Fact]
    public void For_EditionDateOfAnotherYear_IsJanuaryFirst()
    {
        // The year is the original publication year; a later audiobook edition says nothing about it.
        ReleaseDates.For(2020, editionDate: "2021-03-18").Should().Be("2020-01-01");
    }

    [Fact]
    public void For_NothingKnown_IsJanuaryFirst()
    {
        ReleaseDates.For(1999).Should().Be("1999-01-01");
        ReleaseDates.For(2020, seriesPart: 0).Should().Be("2020-01-01");
    }

    [Fact]
    public void Keep_ADateSetInTheYear_Stays()
    {
        // A date set by hand is kept.
        ReleaseDates.Keep("2021-02-26", 2021, seriesPart: 4).Should().Be("2021-02-26");
    }

    [Fact]
    public void Keep_JanuaryFirst_IsWorkedOutAgain()
    {
        ReleaseDates.Keep("2021-01-01", 2021, seriesPart: 4).Should().Be("2021-01-04");
    }

    [Fact]
    public void Keep_ADateOfAnotherYear_IsWorkedOutForTheNewYear()
    {
        ReleaseDates.Keep("2020-07-08", 2021, seriesPart: 4).Should().Be("2021-01-04");
        ReleaseDates.Keep(null, 2021).Should().Be("2021-01-01");
    }
}
