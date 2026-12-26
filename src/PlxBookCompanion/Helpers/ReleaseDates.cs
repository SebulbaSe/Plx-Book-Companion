using System.Globalization;

namespace PlxBookCompanion.Helpers;

/// <summary>
/// The date Plex keeps as a book's "originally available" - what Plex and PlexBook sort an author's
/// books by. Given only the year, Plex was sent yyyy-01-01, so the books of one year came out in
/// title order: DCI Harry Grimm 1-3, all 2020, as 2, 3, 1.
///
/// Part N of a series gets the year's Nth day, so a series sorts in order whatever the sources
/// know. A real date cannot promise that: the year is the ORIGINAL publication year, while
/// Storytel's and Audible's dates are their own edition's. A book outside a series gets the
/// edition date when it lies in the year.
/// </summary>
public static class ReleaseDates
{
    private static readonly string[] Formats = { "yyyyMMdd", "yyyy-MM-dd" };

    /// <summary>"20180928" (Storytel), "2018-09-28" or "2018-09-28T00:00:00Z" as "2018-09-28"; anything else null.</summary>
    public static string? Normalize(string? value)
    {
        var s = value?.Trim() ?? "";
        if (s.Length > 10 && s[10] == 'T') s = s[..10];
        return DateTime.TryParseExact(s, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary><paramref name="date"/> when it lies in <paramref name="year"/>, otherwise null.</summary>
    public static string? InYear(string? date, int year) =>
        Normalize(date) is { } d && d.StartsWith($"{year:D4}-", StringComparison.Ordinal) ? d : null;

    /// <summary>
    /// The date for a book from <paramref name="year"/>: the year's Nth day for part N of a series
    /// (the last day for parts beyond it), otherwise <paramref name="editionDate"/> when it lies in
    /// the year, otherwise 1 January.
    /// </summary>
    public static string For(int year, int? seriesPart = null, string? editionDate = null)
    {
        if (seriesPart is > 0 && year is >= 1 and <= 9999)
        {
            var days = DateTime.IsLeapYear(year) ? 366 : 365;
            return new DateTime(year, 1, 1).AddDays(Math.Min(seriesPart.Value, days) - 1)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return InYear(editionDate, year) ?? $"{year:D4}-01-01";
    }

    /// <summary>
    /// What a book keeps when its metadata is written again (a split): its own date when that lies
    /// in <paramref name="year"/> and says more than the year - set by hand or by an earlier
    /// import - otherwise <see cref="For"/>.
    /// </summary>
    public static string Keep(string? current, int year, int? seriesPart = null, string? editionDate = null) =>
        InYear(current, year) is { } d && d != $"{year:D4}-01-01" ? d : For(year, seriesPart, editionDate);
}
