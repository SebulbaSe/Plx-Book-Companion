using System.Text.Json;
using PlxBookCompanion.Helpers;
using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Writes the HTML NFO that Prepare Book saves into the NFO tree. The
/// files are opened in a browser by the user and read back by the app, so the template must keep the
/// embedded data intact.
/// </summary>
public class HtmlNfoWriter(ImageResizeService resizer)
{
    /// <summary>
    /// The finished HTML, for whichever side will write it. The cover is embedded as a 256 px
    /// thumbnail: the full-resolution image would bloat each file to hundreds of KB, which is what
    /// made the Move Book page slow to read them all.
    ///
    /// This class only BUILDS. Writing goes through IAudioAnalysisSource, so the file lands wherever
    /// the current mode puts it - a WriteAllText here would quietly bypass that.
    /// </summary>
    public async Task<string> BuildAsync(PrepareRequest book, int fileCount, long totalBytes, string bookFolderName)
    {
        var coverImageBase64 = "";
        if (book.CoverImage.Length > 0)
        {
            var thumb = await resizer.ResizeAsync(book.CoverImage, 256);
            coverImageBase64 = $"data:image/jpeg;base64,{Convert.ToBase64String(thumb)}";
        }

        // Property order matches the server's writer, so a diff of two NFOs shows only the values.
        var jsonNfo = new
        {
            title = book.Title,
            author = book.Author,
            authors = book.Author.Split(";").Select(a => a.Trim()).ToArray(),
            narrator = book.Narrators,
            narrators = book.Narrators.Split(",").Select(n => n.Trim()).Where(n => !string.IsNullOrEmpty(n)).ToArray(),
            publisher = book.Publisher,
            year = book.Year,
            // A field of its own, never a date in "year": every reader parses "year" as a number.
            releaseDate = book.ReleaseDate,
            genres = book.Genres.ToArray(),
            collection = book.Collection,
            // The whole set, primary first. A crossover belongs to more than one series, and Move
            // Book files the book under every collection listed here.
            collections = new[] { book.Collection }.Concat(book.ExtraCollections)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray(),
            series = !string.IsNullOrEmpty(book.Collection) ? book.Collection.Split(" - ").LastOrDefault() : null,
            sequenceNo = book.SequenceNo,
            review = book.Description,
            targetLibrary = string.IsNullOrEmpty(book.TargetLibrary) ? "Unknown" : book.TargetLibrary,
            targetFolder = book.TargetFolderName,
            targetPath = string.IsNullOrEmpty(book.TargetPath) ? "Unknown" : book.TargetPath,
            fileCount,
            totalSizeBytes = totalBytes,
            totalSizeFormatted = FormatHelper.FileSize(totalBytes),
            folderName = bookFolderName,
            coverImagePath = "",
            coverImageBase64,
            createdAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            existsInPlex = book.ExistsInPlex,
            plexBookPath = book.PlexBookPath,
            plexRatingKey = book.PlexRatingKey
        };

        var jsonContent = JsonSerializer.Serialize(jsonNfo, new JsonSerializerOptions { WriteIndented = true });
        return GenerateHtmlNfo(jsonContent);
    }

    public static string GenerateHtmlNfo(string jsonData)
    {
        var html = $@"<!DOCTYPE html>
<html lang='sv'>
<head>
    <meta charset='UTF-8'>
    <meta name='viewport' content='width=device-width, initial-scale=1.0'>
    <title>Audiobook Info</title>
    <link rel='stylesheet' href='https://cdnjs.cloudflare.com/ajax/libs/font-awesome/6.4.0/css/all.min.css'>
    <style>
        * {{ margin: 0; padding: 0; box-sizing: border-box; }}
        body {{ font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif; background: linear-gradient(135deg, #667eea 0%, #764ba2 100%); padding: 20px; min-height: 100vh; }}
        .container {{ max-width: 900px; margin: 0 auto; background: white; border-radius: 20px; box-shadow: 0 20px 60px rgba(0,0,0,0.3); overflow: hidden; }}
        .header {{ background: linear-gradient(135deg, #667eea 0%, #764ba2 100%); color: white; padding: 25px; text-align: center; }}
        .header h1 {{ font-size: 1.8rem; text-shadow: 2px 2px 4px rgba(0,0,0,0.2); }}
        .cover-section {{ text-align: center; padding: 25px; background: #f8f9fa; }}
        .cover-section img {{ max-width: 220px; width: 100%%; border-radius: 12px; box-shadow: 0 8px 25px rgba(0,0,0,0.3); transition: transform 0.3s ease; }}
        .cover-section img:hover {{ transform: scale(1.05); }}
        .info-section {{ padding: 25px; }}
        .info-item {{ margin-bottom: 10px; }}
        .info-item.review {{ margin-top: 15px; padding-top: 15px; border-top: 2px solid #ddd; }}
        .info-row {{ display: flex; align-items: center; background: #d8d8d8; border-radius: 6px; padding: 8px 12px; position: relative; min-height: 40px; }}
        .info-label {{ font-weight: 600; color: #667eea; margin-right: 10px; white-space: nowrap; display: flex; align-items: center; gap: 6px; font-size: 0.95rem; }}
        .info-value {{ flex: 1; color: #333; word-break: break-word; padding-right: 38px; font-size: 0.95rem; }}
        .info-value.multiline {{ white-space: pre-wrap; line-height: 1.5; padding: 12px; padding-right: 45px; }}
        .copy-btn {{ position: absolute; right: 6px; top: 50%%; transform: translateY(-50%%); background: #667eea; color: white; border: none; width: 28px; height: 28px; border-radius: 50%%; cursor: pointer; transition: all 0.3s ease; display: flex; align-items: center; justify-content: center; flex-shrink: 0; font-size: 0.8rem; }}
        .copy-btn:hover {{ background: #764ba2; transform: translateY(-50%%) scale(1.15); box-shadow: 0 3px 10px rgba(102, 126, 234, 0.5); }}
        .copy-btn:active {{ transform: translateY(-50%%) scale(0.95); }}
        .review-container {{ position: relative; }}
        .review-container .copy-btn {{ top: 8px; right: 8px; transform: none; }}
        .review-container .copy-btn:hover {{ transform: scale(1.15); }}
        .review-container .copy-btn:active {{ transform: scale(0.95); }}
        .stats {{ display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-top: 20px; }}
        .stat-box {{ background: linear-gradient(135deg, #667eea 0%, #764ba2 100%); color: white; padding: 15px; border-radius: 10px; text-align: center; }}
        .stat-number {{ font-size: 1.5rem; font-weight: bold; margin-bottom: 4px; }}
        .stat-label {{ font-size: 0.8rem; opacity: 0.9; }}
        .toast {{ position: fixed; bottom: 30px; right: 30px; background: #28a745; color: white; padding: 12px 20px; border-radius: 8px; box-shadow: 0 4px 12px rgba(0,0,0,0.3); display: none; align-items: center; gap: 8px; animation: slideIn 0.3s ease; z-index: 1000; }}
        .toast.show {{ display: flex; }}
        @keyframes slideIn {{ from {{ transform: translateX(400px); opacity: 0; }} to {{ transform: translateX(0); opacity: 1; }} }}
        @media (max-width: 768px) {{ .header h1 {{ font-size: 1.4rem; }} .info-section {{ padding: 18px; }} .stats {{ grid-template-columns: 1fr; }} .info-row {{ flex-direction: column; align-items: flex-start; padding-right: 40px; }} .info-label {{ margin-bottom: 4px; }} }}
    </style>
</head>
<body>
    <div class='container'>
        <div class='header'>
            <h1><i class='fas fa-book-open'></i> Audiobook Information</h1>
        </div>
        <div class='cover-section'>
            <img id='cover-image' src='' alt='Book Cover'>
        </div>
        <div class='info-section' id='info-section'>
            <!-- Content will be rendered by JavaScript from JSON data -->
        </div>
    </div>
    <div class='toast' id='toast'>
        <i class='fas fa-check-circle'></i>
        <span>Copied!</span>
    </div>

    <script type='application/json' id='book-data'>
{jsonData}
    </script>

    <script>
        const bookData = JSON.parse(document.getElementById('book-data').textContent);
        const noImageSvg = 'data:image/svg+xml,%3Csvg xmlns=%22http://www.w3.org/2000/svg%22 width=%22220%22 height=%22310%22%3E%3Crect fill=%22%23ddd%22 width=%22220%22 height=%22310%22/%3E%3Ctext fill=%22%23999%22 font-family=%22Arial%22 font-size=%2218%22 x=%2250%25%22 y=%2250%25%22 text-anchor=%22middle%22%3ENo Image%3C/text%3E%3C/svg%3E';

        // Update page title
        document.title = `${{bookData.title}} - ${{bookData.author}}`;

        // Set cover image from JSON data
        const coverImg = document.getElementById('cover-image');
        coverImg.src = bookData.coverImageBase64 || noImageSvg;
        coverImg.onerror = function() {{ this.src = noImageSvg; }};

        // Render info section
        const infoSection = document.getElementById('info-section');
        infoSection.innerHTML = `
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-heading'></i> Title:</span>
                    <span class='info-value'>${{escapeHtml(bookData.title)}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{escapeJs(bookData.title)}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-user-pen'></i> Author:</span>
                    <span class='info-value'>${{escapeHtml(bookData.author)}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{escapeJs(bookData.author)}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-building'></i> Publisher:</span>
                    <span class='info-value'>${{escapeHtml(bookData.publisher || '')}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{escapeJs(bookData.publisher || '')}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-calendar'></i> Year:</span>
                    <span class='info-value'>${{bookData.year}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{bookData.year}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-microphone'></i> Narrator:</span>
                    <span class='info-value'>${{escapeHtml(bookData.narrator || '')}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{escapeJs(bookData.narrator || '')}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-tags'></i> Genres:</span>
                    <span class='info-value'>${{escapeHtml((bookData.genres || []).join('; '))}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{escapeJs((bookData.genres || []).join('; '))}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-layer-group'></i> Collection:</span>
                    <span class='info-value'>${{escapeHtml(bookData.collection || '')}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{escapeJs(bookData.collection || '')}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item'>
                <div class='info-row'>
                    <span class='info-label'><i class='fas fa-list-ol'></i> Sequence:</span>
                    <span class='info-value'>${{bookData.sequenceNo || 1}}</span>
                    <button class='copy-btn' onclick=""copyToClipboard('${{bookData.sequenceNo || 1}}')"" title=""Copy""><i class='fas fa-copy'></i></button>
                </div>
            </div>
            <div class='info-item review'>
                <div class='review-container'>
                    <div class='info-row'>
                        <span class='info-label'><i class='fas fa-comment-dots'></i> Review:</span>
                    </div>
                    <div class='info-row' style='margin-top: 6px;'>
                        <div class='info-value multiline'>${{escapeHtml(bookData.review || '')}}</div>
                        <button class='copy-btn' onclick=""copyToClipboard(bookData.review || '')"" title=""Copy""><i class='fas fa-copy'></i></button>
                    </div>
                </div>
            </div>
            <div class='stats'>
                <div class='stat-box'>
                    <div class='stat-number'>${{bookData.fileCount}}</div>
                    <div class='stat-label'>Number of Files</div>
                </div>
                <div class='stat-box'>
                    <div class='stat-number'>${{bookData.totalSizeFormatted}}</div>
                    <div class='stat-label'>Total Size</div>
                </div>
            </div>
        `;

        function escapeHtml(text) {{
            const div = document.createElement('div');
            div.textContent = text;
            return div.innerHTML;
        }}

        function escapeJs(text) {{
            return (text || '').replace(/\\/g, '\\\\').replace(/'/g, ""\\'"").replace(/\\n/g, '\\\\n');
        }}

        function copyToClipboard(text) {{
            if (navigator.clipboard && window.isSecureContext) {{
                navigator.clipboard.writeText(text).then(() => {{
                    showToast();
                }}).catch(err => {{
                    fallbackCopy(text);
                }});
            }} else {{
                fallbackCopy(text);
            }}
        }}

        function fallbackCopy(text) {{
            const textArea = document.createElement('textarea');
            textArea.value = text;
            textArea.style.position = 'fixed';
            textArea.style.left = '-999999px';
            textArea.style.top = '-999999px';
            document.body.appendChild(textArea);
            textArea.focus();
            textArea.select();

            try {{
                const successful = document.execCommand('copy');
                if (successful) {{
                    showToast();
                }} else {{
                    alert('Copy failed. Please copy manually: ' + text.substring(0, 100));
                }}
            }} catch (err) {{
                alert('Copy failed: ' + err);
            }}

            document.body.removeChild(textArea);
        }}

        function showToast() {{
            const toast = document.getElementById('toast');
            toast.classList.add('show');
            setTimeout(() => {{ toast.classList.remove('show'); }}, 2000);
        }}
    </script>
</body>
</html>";
        return html;
    }
}
