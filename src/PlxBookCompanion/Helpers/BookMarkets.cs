using System.Globalization;

namespace PlxBookCompanion.Helpers;

/// <summary>
/// One country's book sources. <paramref name="AudibleSite"/> is the store to search: a country
/// without a store of its own uses audible.com, which also holds books in other languages.
/// <paramref name="StorytelPath"/> is null where Storytel does not sell.
/// </summary>
/// <param name="Code">ISO country code, as saved in the settings.</param>
/// <param name="Language">Two-letter language of the country's books, also its Wikipedia.</param>
/// <param name="AudibleLanguage">That language as Audible writes it on a product.</param>
/// <param name="StorytelLocale">request_locale for Storytel's search, which decides the language of the hits.</param>
public sealed record BookMarket(
    string Code, string Name, string Language, string AudibleLanguage, string AudibleSite, string StorytelLocale, string? StorytelPath)
{
    public string AudibleApiHost => $"api.{AudibleSite}";
    public string AudibleWebHost => $"www.{AudibleSite}";
    public bool HasOwnAudible => AudibleSite != BookMarkets.InternationalAudible || Code == "US";
    public bool HasStorytel => StorytelPath != null;

    /// <summary>
    /// The source to start with, until the user picks one: Audible where it has a store of its own,
    /// else Storytel, since audible.com holds few books in those languages.
    /// </summary>
    public string DefaultSource => HasOwnAudible ? "audible" : "storytel";

    /// <summary>Country part of Storytel's page addresses. The Swedish site shows any book.</summary>
    public string StorytelSitePath => StorytelPath ?? "se";

    /// <summary>"Audible.de"</summary>
    public string AudibleLabel => "A" + AudibleSite[1..];

    /// <summary>"Storytel Germany", or "Storytel (English)" where Storytel does not sell.</summary>
    public string StorytelLabel => HasStorytel ? $"Storytel {Name}" : $"Storytel ({BookMarkets.LanguageName(Language)})";
}

/// <summary>Which country's stores to search, chosen in Settings or taken from the Plex library's language.</summary>
public static class BookMarkets
{
    internal const string InternationalAudible = "audible.com";

    public static IReadOnlyList<BookMarket> All { get; } =
    [
        new("AU", "Australia", "en", "english", "audible.com.au", "en", null),
        new("BR", "Brazil", "pt", "portuguese", "audible.com.br", "pt", "br"),
        new("CA", "Canada", "en", "english", "audible.ca", "en", null),
        new("DK", "Denmark", "da", "danish", InternationalAudible, "da", "dk"),
        new("FI", "Finland", "fi", "finnish", InternationalAudible, "fi", "fi"),
        new("FR", "France", "fr", "french", "audible.fr", "fr", "fr"),
        new("DE", "Germany", "de", "german", "audible.de", "de", "de"),
        new("IS", "Iceland", "is", "icelandic", InternationalAudible, "is", "is"),
        new("IN", "India", "en", "english", "audible.in", "en", "in"),
        new("IT", "Italy", "it", "italian", "audible.it", "it", "it"),
        new("NL", "Netherlands", "nl", "dutch", InternationalAudible, "nl", "nl"),
        new("NO", "Norway", "no", "norwegian", InternationalAudible, "no", "no"),
        new("PL", "Poland", "pl", "polish", InternationalAudible, "pl", "pl"),
        new("ES", "Spain", "es", "spanish", "audible.es", "es", "es"),
        new("SE", "Sweden", "sv", "swedish", InternationalAudible, "sv", "se"),
        new("TR", "Turkey", "tr", "turkish", InternationalAudible, "tr", "tr"),
        new("GB", "United Kingdom", "en", "english", "audible.co.uk", "en", null),
        new("US", "United States", "en", "english", InternationalAudible, "en", null),
    ];

    public static BookMarket Default { get; } = All.First(m => m.Code == "US");

    public static BookMarket? ByCode(string? code) =>
        All.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The country in force: the one chosen in Settings, else the library's. A library language without
    /// a country ("en") takes the computer's country when that country speaks it. A library without a
    /// language, or with one that has no country here, takes the computer's country, else the US.
    /// </summary>
    public static BookMarket Resolve(string? chosenCode, string? libraryLanguage, string? systemRegion)
    {
        if (ByCode(chosenCode) is { } chosen) return chosen;

        var system = ByCode(systemRegion);
        if (!HasLanguage(libraryLanguage)) return system ?? Default;

        var parts = libraryLanguage!.Split('-', '_');
        var language = parts[0].ToLowerInvariant() is "nb" or "nn" ? "no" : parts[0].ToLowerInvariant();

        if (parts.Length > 1 && ByCode(parts[^1]) is { } exact && exact.Language == language) return exact;
        if (system?.Language == language) return system;
        if (language == Default.Language) return Default;
        return All.FirstOrDefault(m => m.Language == language) ?? system ?? Default;
    }

    /// <summary>Plex reports "xn" for a library that was given no language.</summary>
    public static bool HasLanguage(string? plexLanguage) =>
        !string.IsNullOrWhiteSpace(plexLanguage) && !plexLanguage.StartsWith("xn", StringComparison.OrdinalIgnoreCase);

    /// <summary>"sv-SE" → "Swedish (Sweden)", "en" → "English", nothing or "xn" → "not set".</summary>
    public static string LanguageName(string? plexLanguage)
    {
        if (!HasLanguage(plexLanguage)) return "not set";
        try
        {
            return CultureInfo.GetCultureInfo(plexLanguage!.Replace('_', '-')).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return plexLanguage!;
        }
    }
}
