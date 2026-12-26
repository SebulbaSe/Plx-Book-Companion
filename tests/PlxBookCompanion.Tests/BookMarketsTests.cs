using FluentAssertions;
using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

public class BookMarketsTests
{
    [Theory]
    [InlineData("DE", "sv-SE", "SE", "DE")]   // the choice in Settings wins
    [InlineData("", "sv-SE", "US", "SE")]     // else the library's language
    [InlineData("", "en-GB", "SE", "GB")]
    [InlineData("", "en-US", "GB", "US")]
    [InlineData("", "en", "GB", "GB")]        // no country in the language: the computer's, if it speaks it
    [InlineData("", "en", "SE", "US")]
    [InlineData("", "de-AT", "AT", "DE")]     // country without an entry: same language
    [InlineData("", "pt-PT", "PT", "BR")]
    [InlineData("", "nb-NO", "US", "NO")]
    [InlineData("", "xn", "FR", "FR")]        // no language in Plex: the computer's country
    [InlineData("", null, "JP", "US")]
    [InlineData("", "ja-JP", "JP", "US")]
    [InlineData("ZZ", "it", null, "IT")]      // unknown saved code counts as automatic
    public void Country_in_force(string? chosen, string? library, string? system, string expected) =>
        BookMarkets.Resolve(chosen, library, system).Code.Should().Be(expected);

    [Theory]
    [InlineData("sv-SE", "Swedish (Sweden)")]
    [InlineData("en", "English")]
    [InlineData("xn", "not set")]
    [InlineData(null, "not set")]
    public void Language_as_shown(string? plex, string expected) =>
        BookMarkets.LanguageName(plex).Should().Be(expected);

    [Fact]
    public void Labels_name_the_store()
    {
        BookMarkets.ByCode("DE")!.AudibleLabel.Should().Be("Audible.de");
        BookMarkets.ByCode("DE")!.StorytelLabel.Should().Be("Storytel Germany");
        BookMarkets.ByCode("GB")!.StorytelLabel.Should().Be("Storytel (English)");
        BookMarkets.ByCode("SE")!.HasOwnAudible.Should().BeFalse();
        BookMarkets.ByCode("US")!.HasOwnAudible.Should().BeTrue();
    }

    [Theory]
    [InlineData("SE", "storytel")]
    [InlineData("NL", "storytel")]
    [InlineData("DE", "audible")]
    [InlineData("US", "audible")]
    public void Source_to_start_with(string code, string expected) =>
        BookMarkets.ByCode(code)!.DefaultSource.Should().Be(expected);

    [Fact]
    public void Storytel_is_only_the_default_where_it_is_sold() =>
        BookMarkets.All.Where(m => m.DefaultSource == "storytel").Should().OnlyContain(m => m.HasStorytel);

    [Fact]
    public void Codes_are_unique() => BookMarkets.All.Select(m => m.Code).Should().OnlyHaveUniqueItems();
}
