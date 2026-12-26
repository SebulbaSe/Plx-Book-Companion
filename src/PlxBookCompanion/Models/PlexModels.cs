namespace PlxBookCompanion.Models;

#region Authentication Models

/// <summary>
/// Response from Plex PIN creation
/// </summary>
public class PlexPinResponse
{
    public int id { get; set; }
    public string? code { get; set; }
    public string? product { get; set; }
    public bool trusted { get; set; }
    public string? qr { get; set; }
    public string? clientIdentifier { get; set; }
    public int expiresIn { get; set; }
    public DateTime createdAt { get; set; }
    public DateTime expiresAt { get; set; }
    public string? authToken { get; set; }
    public bool? newRegistration { get; set; }
}

/// <summary>
/// Result of PIN authentication check
/// </summary>
public class PlexPinAuthResult
{
    public bool IsSuccess { get; set; }
    public string? AuthToken { get; set; }
    public string? ErrorMessage { get; set; }
    public PlexUser? User { get; set; }
}

/// <summary>
/// Plex user information
/// </summary>
public class PlexUser
{
    public int id { get; set; }
    public string? uuid { get; set; }
    public string? email { get; set; }
    public string? username { get; set; }
    public string? title { get; set; }
    public string? thumb { get; set; }
    public string? authToken { get; set; }
}

/// <summary>
/// Response from Plex servers endpoint
/// </summary>
public class PlexServersResponse
{
    public PlexServer[]? servers { get; set; }
}

/// <summary>
/// Plex server information
/// </summary>
public class PlexServer
{
    public string? name { get; set; }
    public string? address { get; set; }
    public int port { get; set; }
    public string? scheme { get; set; }
    public string? host { get; set; }
    public string? localAddresses { get; set; }
    public string? machineIdentifier { get; set; }
    public bool owned { get; set; }
    public string? accessToken { get; set; }

    public string GetUrl()
    {
        if (!string.IsNullOrEmpty(scheme) && !string.IsNullOrEmpty(address))
            return $"{scheme}://{address}:{port}";
        return $"http://{address}:{port}";
    }
}

#endregion

/// <summary>
/// Plex API response container
/// </summary>
public class PlexContainer
{
    public MediaContainer? MediaContainer { get; set; }
}

public class MediaContainer
{
    public int Size { get; set; }
    /// <summary>All matches, also when the page asked for none of them (X-Plex-Container-Size=0).</summary>
    public int? TotalSize { get; set; }
    public string? Title1 { get; set; }
    public string? Title2 { get; set; }
    public Directory[]? Directory { get; set; }
    public Metadata[]? Metadata { get; set; }
}

public class Directory
{
    public string? Key { get; set; }
    public string? Title { get; set; }
    public string? Type { get; set; }
    public string? Agent { get; set; }
    public string? Scanner { get; set; }
    public string? Language { get; set; }
    public string? Uuid { get; set; }
    public Location[]? Location { get; set; }
}

public class Location
{
    public int Id { get; set; }
    public string? Path { get; set; }
}

/// <summary>
/// Book metadata from Plex
/// </summary>
public class Metadata
{
    public string? RatingKey { get; set; }
    public string? Key { get; set; }
    public string? ParentRatingKey { get; set; }
    public string? GrandparentRatingKey { get; set; }
    public string? Guid { get; set; }
    public string? Type { get; set; }
    public string? Title { get; set; }
    public string? ParentTitle { get; set; }
    public string? GrandparentTitle { get; set; }
    public string? Summary { get; set; }
    public string? Thumb { get; set; }
    public string? ParentThumb { get; set; }
    public string? GrandparentThumb { get; set; }
    public int? Duration { get; set; }
    public int? AddedAt { get; set; }
    public int? UpdatedAt { get; set; }
    public string? Studio { get; set; }
    public int? Index { get; set; }
    public int? ParentIndex { get; set; }
    public int? ViewCount { get; set; }
    public long? ViewOffset { get; set; }
    public string? OriginalTitle { get; set; }
    public int? AudienceRating { get; set; }
    public string? AudienceRatingImage { get; set; }
    public string? OriginallyAvailableAt { get; set; }  // Release date (YYYY-MM-DD)
    public int? LeafCount { get; set; }  // Number of tracks/chapters (nested)
    public int? ChildCount { get; set; }  // Number of direct children (tracks)
    public int? Year { get; set; }

    // Collections (genres, authors, narrators)
    public Tag[]? Genre { get; set; }
    public Tag[]? Style { get; set; }  // Narrators
    public Writer[]? Writer { get; set; }  // Authors
    public Tag[]? Collection { get; set; }
    public MediaInfo[]? Media { get; set; }
}

public class Tag
{
    public int id { get; set; }
    public string? filter { get; set; }
    public string? tag { get; set; }
}

public class Writer
{
    public string? Tag { get; set; }
    public string? Id { get; set; }
    public string? Filter { get; set; }
}

public class MediaInfo
{
    public int? Id { get; set; }
    public int? Duration { get; set; }
    public int? Bitrate { get; set; }
    public string? AudioCodec { get; set; }
    public string? Container { get; set; }
    public Part[]? Part { get; set; }
}

public class Part
{
    public int? Id { get; set; }
    public string? Key { get; set; }
    public int? Duration { get; set; }
    public string? File { get; set; }
    public long? Size { get; set; }
    public string? Container { get; set; }
}
