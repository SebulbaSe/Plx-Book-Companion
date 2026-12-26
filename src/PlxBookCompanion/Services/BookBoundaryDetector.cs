using System.Text.RegularExpressions;

namespace PlxBookCompanion.Services;

/// <summary>One book inside a multi-book m4b: a run of consecutive chapters.</summary>
public class BookSegment
{
    public int Number { get; init; }
    /// <summary>First chapter index (0-based, inclusive).</summary>
    public int StartIndex { get; init; }
    /// <summary>Last chapter index (0-based, exclusive).</summary>
    public int EndIndex { get; init; }
    public int ChapterCount => EndIndex - StartIndex;
    public bool Contains(int chapterIndex) => chapterIndex >= StartIndex && chapterIndex < EndIndex;
    /// <summary>
    /// The book's real title ("Tech Mage"), looked up from the series catalogue after detection.
    /// Null when unknown - the split then falls back to "Book N" naming.
    /// </summary>
    public string? Title { get; set; }
}

/// <summary>
/// Finds the books inside a box-set m4b from its chapter titles, so a split can put each book in its own
/// folder. Two independent signals mark a new book: the chapter counter starting over ("... Chapter 1"
/// after "... Chapter 58"), and an explicit book number in front-matter titles ("Tech Mage 3 Opening
/// Title", "Book 2 Prologue"). Front matter without a chapter number (opening credits, "previously on",
/// dedication) is pulled into the book that follows it, up to the previous book's closing titles.
/// Verified on The Magitech Chronicles 01-07 (464 chapters → 7 books, 71/62/65/59/61/74/72 chapters).
/// </summary>
public static class BookBoundaryDetector
{
    private static readonly Regex ChapterNumber = new(@"\b(?:chapter|kapitel|ch\.?)\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StartsWithChapter = new(@"^\s*(?:chapter|kapitel|ch\.?)\s*\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ExplicitBook = new(@"^(?<series>.+?)\s+(?:book\s+|volume\s+|vol\.?\s*)?(?<book>\d{1,2})\s+(?<rest>[^\d].*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Closing = new(@"closing|end title|end credit|epilogue|afterword|about the author|acknowledg", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Minimum chapters a detected book must have; shorter runs are merged into the previous book.</summary>
    private const int MinChaptersPerBook = 3;

    public static List<BookSegment> Detect(IReadOnlyList<string?> chapterTitles)
    {
        var n = chapterTitles.Count;
        var titles = chapterTitles.Select(t => t ?? "").ToArray();
        var chapterNumbers = titles.Select(t => ChapterNumber.Match(t) is { Success: true } m ? int.Parse(m.Groups[1].Value) : (int?)null).ToArray();
        var bookNumbers = titles.Select(t =>
            !StartsWithChapter.IsMatch(t) && ExplicitBook.Match(t) is { Success: true } m ? int.Parse(m.Groups["book"].Value) : (int?)null).ToArray();

        var starts = new SortedSet<int>();

        // Signal 1: the chapter counter starts over
        int? last = null;
        for (var i = 0; i < n; i++)
        {
            var c = chapterNumbers[i];
            if (c == null) continue;
            if (last != null && c < last && c <= 3)
                starts.Add(PullInFrontMatter(i, titles, chapterNumbers, bookNumbers: null));
            last = c;
        }

        // Signal 2: an explicit, increasing book number in a front-matter title
        var seen = 0;
        for (var i = 0; i < n; i++)
        {
            var b = bookNumbers[i];
            if (b == null || b <= seen) continue;
            seen = b.Value;
            if (b > 1)
                starts.Add(PullInFrontMatter(i, titles, chapterNumbers, bookNumbers));
        }

        var bounds = new List<int> { 0 };
        bounds.AddRange(starts.Where(s => s > 0 && s < n));
        bounds.Add(n);

        var segments = new List<BookSegment>();
        for (var k = 0; k < bounds.Count - 1; k++)
        {
            var start = bounds[k];
            var end = bounds[k + 1];
            if (segments.Count > 0 && end - start < MinChaptersPerBook)
            {
                // Too short to be a book — extend the previous one over it
                var prev = segments[^1];
                segments[^1] = new BookSegment { Number = prev.Number, StartIndex = prev.StartIndex, EndIndex = end };
                continue;
            }
            segments.Add(new BookSegment { Number = segments.Count + 1, StartIndex = start, EndIndex = end });
        }

        // A first "book" shorter than the minimum is just front matter of the real first book
        if (segments.Count > 1 && segments[0].ChapterCount < MinChaptersPerBook)
        {
            segments[1] = new BookSegment { Number = 1, StartIndex = 0, EndIndex = segments[1].EndIndex };
            segments.RemoveAt(0);
            for (var i = 0; i < segments.Count; i++)
                segments[i] = new BookSegment { Number = i + 1, StartIndex = segments[i].StartIndex, EndIndex = segments[i].EndIndex };
        }

        return segments;
    }

    /// <summary>
    /// Walk back from a book's first numbered/marked chapter over the unnumbered front matter before
    /// it (opening credits, "previously on"...), stopping at the previous book's closing titles.
    /// </summary>
    private static int PullInFrontMatter(int index, string[] titles, int?[] chapterNumbers, int?[]? bookNumbers)
    {
        var j = index;
        while (j > 0
               && chapterNumbers[j - 1] == null
               && (bookNumbers == null || bookNumbers[j - 1] == null)
               && !Closing.IsMatch(titles[j - 1]))
        {
            j--;
        }
        return j;
    }
}
