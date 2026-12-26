using System.Globalization;
using System.Text;

namespace PlxBookCompanion.Helpers;

/// <summary>
/// Every Nobel laureate in literature, so a book by one of them is filed under the library's Nobel
/// collection when it is prepared. Add each new laureate here when the prize is announced in October.
/// Names match without regard to accents, case or punctuation; Aliases hold the other spellings books
/// are tagged with (Swedish transliterations, initials written out).
/// </summary>
public static class NobelLaureates
{
    public const string SwedishCollection = "Nobelprisvinnare";
    public const string EnglishCollection = "Nobel Prize Winners";

    public sealed record Laureate(int Year, string Name, params string[] Aliases);

    public static readonly IReadOnlyList<Laureate> All = new Laureate[]
    {
        new(1901, "Sully Prudhomme"),
        new(1902, "Theodor Mommsen"),
        new(1903, "Bjørnstjerne Bjørnson", "Björnstjerne Björnson"),
        new(1904, "Frédéric Mistral"),
        new(1904, "José Echegaray"),
        new(1905, "Henryk Sienkiewicz"),
        new(1906, "Giosuè Carducci"),
        new(1907, "Rudyard Kipling"),
        new(1908, "Rudolf Eucken"),
        new(1909, "Selma Lagerlöf"),
        new(1910, "Paul Heyse"),
        new(1911, "Maurice Maeterlinck"),
        new(1912, "Gerhart Hauptmann"),
        new(1913, "Rabindranath Tagore"),
        new(1915, "Romain Rolland"),
        new(1916, "Verner von Heidenstam"),
        new(1917, "Karl Gjellerup"),
        new(1917, "Henrik Pontoppidan"),
        new(1919, "Carl Spitteler"),
        new(1920, "Knut Hamsun"),
        new(1921, "Anatole France"),
        new(1922, "Jacinto Benavente"),
        new(1923, "William Butler Yeats", "W. B. Yeats"),
        new(1924, "Władysław Reymont", "Władysław Stanisław Reymont"),
        new(1925, "George Bernard Shaw", "Bernard Shaw"),
        new(1926, "Grazia Deledda"),
        new(1927, "Henri Bergson"),
        new(1928, "Sigrid Undset"),
        new(1929, "Thomas Mann"),
        new(1930, "Sinclair Lewis"),
        new(1931, "Erik Axel Karlfeldt", "Erik Karlfeldt"),
        new(1932, "John Galsworthy"),
        new(1933, "Ivan Bunin", "Iwan Bunin"),
        new(1934, "Luigi Pirandello"),
        new(1936, "Eugene O'Neill"),
        new(1937, "Roger Martin du Gard"),
        new(1938, "Pearl S. Buck", "Pearl Buck"),
        new(1939, "Frans Eemil Sillanpää", "F. E. Sillanpää"),
        new(1944, "Johannes V. Jensen", "Johannes Vilhelm Jensen"),
        new(1945, "Gabriela Mistral"),
        new(1946, "Hermann Hesse"),
        new(1947, "André Gide"),
        new(1948, "T. S. Eliot", "Thomas Stearns Eliot"),
        new(1949, "William Faulkner"),
        new(1950, "Bertrand Russell"),
        new(1951, "Pär Lagerkvist"),
        new(1952, "François Mauriac"),
        new(1953, "Winston Churchill", "Winston S. Churchill"),
        new(1954, "Ernest Hemingway"),
        new(1955, "Halldór Laxness"),
        new(1956, "Juan Ramón Jiménez"),
        new(1957, "Albert Camus"),
        new(1958, "Boris Pasternak"),
        new(1959, "Salvatore Quasimodo"),
        new(1960, "Saint-John Perse"),
        new(1961, "Ivo Andrić"),
        new(1962, "John Steinbeck"),
        new(1963, "Giorgos Seferis", "George Seferis"),
        new(1964, "Jean-Paul Sartre"),
        new(1965, "Michail Sjolochov", "Mikhail Sholokhov", "Michail Sjolochow"),
        new(1966, "Shmuel Yosef Agnon", "S. Y. Agnon"),
        new(1966, "Nelly Sachs"),
        new(1967, "Miguel Ángel Asturias"),
        new(1968, "Yasunari Kawabata"),
        new(1969, "Samuel Beckett"),
        new(1970, "Aleksandr Solzjenitsyn", "Alexander Solzhenitsyn", "Aleksandr Solzhenitsyn", "Alexandr Solsjenitsyn"),
        new(1971, "Pablo Neruda"),
        new(1972, "Heinrich Böll"),
        new(1973, "Patrick White"),
        new(1974, "Eyvind Johnson"),
        new(1974, "Harry Martinson"),
        new(1975, "Eugenio Montale"),
        new(1976, "Saul Bellow"),
        new(1977, "Vicente Aleixandre"),
        new(1978, "Isaac Bashevis Singer"),
        new(1979, "Odysseas Elytis"),
        new(1980, "Czesław Miłosz"),
        new(1981, "Elias Canetti"),
        new(1982, "Gabriel García Márquez"),
        new(1983, "William Golding"),
        new(1984, "Jaroslav Seifert"),
        new(1985, "Claude Simon"),
        new(1986, "Wole Soyinka"),
        new(1987, "Joseph Brodsky", "Josif Brodskij"),
        new(1988, "Naguib Mahfouz", "Nagib Mahfuz"),
        new(1989, "Camilo José Cela"),
        new(1990, "Octavio Paz"),
        new(1991, "Nadine Gordimer"),
        new(1992, "Derek Walcott"),
        new(1993, "Toni Morrison"),
        new(1994, "Kenzaburō Ōe", "Kenzaburo Oe"),
        new(1995, "Seamus Heaney"),
        new(1996, "Wisława Szymborska"),
        new(1997, "Dario Fo"),
        new(1998, "José Saramago"),
        new(1999, "Günter Grass"),
        new(2000, "Gao Xingjian"),
        new(2001, "V. S. Naipaul", "Vidiadhar Surajprasad Naipaul"),
        new(2002, "Imre Kertész"),
        new(2003, "J. M. Coetzee", "John Maxwell Coetzee"),
        new(2004, "Elfriede Jelinek"),
        new(2005, "Harold Pinter"),
        new(2006, "Orhan Pamuk"),
        new(2007, "Doris Lessing"),
        new(2008, "J. M. G. Le Clézio", "Jean-Marie Gustave Le Clézio"),
        new(2009, "Herta Müller"),
        new(2010, "Mario Vargas Llosa"),
        new(2011, "Tomas Tranströmer"),
        new(2012, "Mo Yan"),
        new(2013, "Alice Munro"),
        new(2014, "Patrick Modiano"),
        new(2015, "Svetlana Alexievich", "Svetlana Aleksijevitj"),
        new(2016, "Bob Dylan"),
        new(2017, "Kazuo Ishiguro"),
        new(2018, "Olga Tokarczuk"),
        new(2019, "Peter Handke"),
        new(2020, "Louise Glück"),
        new(2021, "Abdulrazak Gurnah"),
        new(2022, "Annie Ernaux"),
        new(2023, "Jon Fosse"),
        new(2024, "Han Kang"),
        new(2025, "László Krasznahorkai"),
        new(2026, "Anne Carson"),
    };

    private static readonly Dictionary<string, Laureate> ByKey = All
        .SelectMany(l => l.Aliases.Prepend(l.Name).Select(n => (Key: Key(n), Laureate: l)))
        .GroupBy(x => x.Key)
        .ToDictionary(g => g.Key, g => g.First().Laureate);

    /// <summary>
    /// The laureate among a book's authors ("A; B" or "A, B"), or null. The whole string is tried
    /// first, so a name written surname first - "Coetzee J M" or "Coetzee, J. M." -
    /// is found before the comma is taken for a second author.
    /// </summary>
    public static Laureate? Find(string? authors)
    {
        if (string.IsNullOrWhiteSpace(authors)) return null;
        if (ByKey.TryGetValue(Key(authors), out var whole)) return whole;
        foreach (var author in authors.Split(new[] { ';', ',', '&' }, StringSplitOptions.RemoveEmptyEntries))
            if (ByKey.TryGetValue(Key(author), out var laureate)) return laureate;
        return null;
    }

    /// <summary>
    /// The Nobel collection for a book by these authors in a library of this Plex language ("sv-SE",
    /// "en-US"): Swedish libraries take the Swedish name, every other the English one. Null when no
    /// author is a laureate or the library's language is unknown.
    /// </summary>
    public static string? CollectionFor(string? authors, string? libraryLanguage)
    {
        if (Find(authors) is null || string.IsNullOrWhiteSpace(libraryLanguage)) return null;
        return libraryLanguage.StartsWith("sv", StringComparison.OrdinalIgnoreCase) ? SwedishCollection : EnglishCollection;
    }

    /// <summary>
    /// "J.M.G. Le Clézio", "j m g le clezio" and "Le Clézio, J. M. G." alike: no accents, no
    /// punctuation, and the words in alphabetical order so surname-first spellings match too.
    /// </summary>
    internal static string Key(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c switch
            {
                'ø' => "o", 'æ' => "ae", 'œ' => "oe", 'ł' => "l", 'đ' => "d", 'ß' => "ss",
                _ when char.IsLetterOrDigit(c) => c.ToString(),
                _ => " "
            });
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderBy(w => w, StringComparer.Ordinal));
    }
}
