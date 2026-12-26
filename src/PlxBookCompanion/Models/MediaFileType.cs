namespace PlxBookCompanion.Models;

/// <summary>
/// Which kind of media an operation should act on.
///
/// The point is that "is there anything here" is almost never the question worth asking. A folder of
/// subfolders usually carries a Readme.txt or other notes, and treating those as content made the
/// page offer a metadata search for a folder holding no book at all. Callers say what they mean.
/// </summary>
public enum MediaFileType
{
    /// <summary>Every file. The original behaviour, kept as the default so nothing changes by accident.</summary>
    Any = 0,

    Audio,
    Video,
    Image,

    /// <summary>Audio and images together: what a finished book folder holds.</summary>
    AudioAndImage
}

public static class MediaFileTypes
{
    /// <summary>
    /// What the audiobook pages have always counted as audio. Note .wma is absent and .wav present -
    /// this is the browse page's list, and the import service uses a slightly different one. Both are
    /// long-standing and deliberately left alone.
    /// </summary>
    public static readonly string[] Audio =
        { ".mp3", ".m4a", ".m4b", ".flac", ".ogg", ".opus", ".wav", ".aac" };

    public static readonly string[] Video =
        { ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".mpg", ".mpeg", ".ts", ".m2ts", ".webm" };

    public static readonly string[] Image =
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };

    /// <summary>The extensions a type covers, or null for <see cref="MediaFileType.Any"/>, which matches everything.</summary>
    public static IReadOnlyCollection<string>? Extensions(MediaFileType type) => type switch
    {
        MediaFileType.Audio => Audio,
        MediaFileType.Video => Video,
        MediaFileType.Image => Image,
        MediaFileType.AudioAndImage => Audio.Concat(Image).ToArray(),
        _ => null
    };

    /// <summary>True when the file is of the given type. Any matches everything, including files with no extension.</summary>
    public static bool Matches(MediaFileType type, string fileName)
    {
        var extensions = Extensions(type);
        if (extensions == null) return true;

        var ext = Path.GetExtension(fileName);
        return extensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }
}
