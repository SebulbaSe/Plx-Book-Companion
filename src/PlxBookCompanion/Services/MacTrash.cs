namespace PlxBookCompanion.Services;

/// <summary>Moves a file the user picked on this Mac to the Trash, where it can be taken back.</summary>
public static class MacTrash
{
    /// <summary>False on a phone, where the picker only hands over a copy of the file.</summary>
    public static bool IsAvailable => OperatingSystem.IsMacCatalyst();

    /// <summary>Null when the file is in the Trash, else why it is not. A network disk may have no Trash.</summary>
    public static string? Move(string path)
    {
#if MACCATALYST
        if (!System.IO.File.Exists(path)) return "the file is no longer there";
        using var url = Foundation.NSUrl.CreateFileUrl(path, null);
        return Foundation.NSFileManager.DefaultManager.TrashItem(url, out _, out var error)
            ? null
            : error?.LocalizedDescription ?? "unknown error";
#else
        return "this device has no Trash";
#endif
    }
}
