using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

/// <summary>
/// The Nobel laureate list in the app (NobelLaureates.cs): which authors it knows,
/// however their names are spelled on a book, and which collection a library of each language gets.
/// </summary>
public class NobelLaureatesTests
{
    [Theory]
    [InlineData("Kazuo Ishiguro", 2017)]
    [InlineData("kazuo ishiguro", 2017)]
    [InlineData("Selma Lagerlof", 1909)]               // without the umlaut
    [InlineData("J.M. Coetzee", 2003)]                 // initials without spaces
    [InlineData("J M G Le Clezio", 2008)]
    [InlineData("Svetlana Aleksijevitj", 2015)]        // the Swedish transliteration
    [InlineData("Bjørnstjerne Bjørnson", 1903)]
    [InlineData("Czeslaw Milosz", 1980)]               // ł written as l
    [InlineData("Eugene O’Neill", 1936)]               // a curly apostrophe
    [InlineData("Anne Carson", 2026)]
    [InlineData("Coetzee J M", 2003)]                  // surname first
    [InlineData("Coetzee, J. M.", 2003)]               // surname first with a comma
    [InlineData("Lagerlöf, Selma", 1909)]
    public void A_laureate_is_found_however_the_name_is_written(string author, int year)
    {
        Assert.Equal(year, NobelLaureates.Find(author)?.Year);
    }

    [Fact]
    public void A_laureate_among_several_authors_is_found()
    {
        Assert.Equal(1974, NobelLaureates.Find("Unknown Translator; Harry Martinson")?.Year);
    }

    [Theory]
    [InlineData("John Smith")]
    [InlineData("Thomas")]                             // part of a name is not the name
    [InlineData("")]
    [InlineData(null)]
    public void Other_authors_are_not_laureates(string? author)
    {
        Assert.Null(NobelLaureates.Find(author));
    }

    [Theory]
    [InlineData("sv-SE", NobelLaureates.SwedishCollection)]
    [InlineData("en-US", NobelLaureates.EnglishCollection)]
    [InlineData("en-GB", NobelLaureates.EnglishCollection)]
    public void The_collection_follows_the_library_language(string language, string expected)
    {
        Assert.Equal(expected, NobelLaureates.CollectionFor("Ernest Hemingway", language));
    }

    [Fact]
    public void No_collection_without_a_laureate_or_a_known_language()
    {
        Assert.Null(NobelLaureates.CollectionFor("John Smith", "sv-SE"));
        Assert.Null(NobelLaureates.CollectionFor("Ernest Hemingway", null));
    }

    [Fact]
    public void Every_prize_year_from_1901_has_a_laureate()
    {
        // The prize was not awarded in these years.
        var none = new[] { 1914, 1918, 1935, 1940, 1941, 1942, 1943 };
        var years = NobelLaureates.All.Select(l => l.Year).ToHashSet();
        var missing = Enumerable.Range(1901, 2026 - 1901 + 1).Where(y => !none.Contains(y) && !years.Contains(y)).ToList();
        Assert.Empty(missing);
        Assert.DoesNotContain(none, years.Contains);
    }

    [Fact]
    public void No_two_laureates_share_a_spelling()
    {
        var keys = NobelLaureates.All.SelectMany(l => l.Aliases.Prepend(l.Name).Select(NobelLaureates.Key).Distinct()
            .Select(k => (Key: k, l.Name)));
        Assert.DoesNotContain(keys.GroupBy(k => k.Key), g => g.Select(x => x.Name).Distinct().Count() > 1);
    }
}
