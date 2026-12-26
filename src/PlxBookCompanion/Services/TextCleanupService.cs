using System.Text.RegularExpressions;
using System.Web;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for cleaning and normalizing text content
/// </summary>
public static class TextCleanupService
{
    /// <summary>
    /// A book's description as plain text: HTML tags out, entities decoded, one line per paragraph.
    /// Audible's publisher_summary is HTML (&lt;p&gt;, &lt;i&gt;, &lt;b&gt;), and so is the description
    /// tag of a book downloaded from Audible; Storytel's sometimes carries &lt;br&gt;. Run on every
    /// description before it is written to the files, the NFO or Plex, wherever it came from. Running it twice changes nothing.
    /// </summary>
    public static string CleanDescription(string? description)
    {
        if (string.IsNullOrEmpty(description)) return "";

        var cleaned = description;

        // First decode HTML entities (in case tags are encoded as &lt;p&gt;)
        cleaned = HttpUtility.HtmlDecode(cleaned);

        // &nbsp; decodes to a no-break space, which the space rules below would not see.
        cleaned = cleaned.Replace('\u00A0', ' ');

        // Replace HTML line break tags with newlines
        cleaned = Regex.Replace(cleaned, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);

        // Replace </p>, </div>, </li> tags with newline (block elements)
        cleaned = Regex.Replace(cleaned, @"</(p|div|li)\s*>", "\n", RegexOptions.IgnoreCase);

        // Remove all HTML tags (including <i>, <b>, <em>, <strong>, <span>, <a>, <p>, etc.). Only
        // what starts like a tag (a letter after < or </), so "a < b > c" and "<3" stay text.
        cleaned = Regex.Replace(cleaned, @"</?[A-Za-z][^>]*>", "", RegexOptions.Singleline);

        // No spaces at a line's ends: "</p> <p>" leaves one at the start of the next paragraph.
        cleaned = Regex.Replace(cleaned, @"[ \t]*\r?\n[ \t]*", "\n");

        // Replace multiple consecutive newlines (2 or more) with single newline
        cleaned = Regex.Replace(cleaned, @"\n{2,}", "\n");

        // Also clean up multiple spaces
        cleaned = Regex.Replace(cleaned, @"[ \t]{2,}", " ");

        return cleaned.Trim();
    }
}
