namespace PlxBookCompanion.Services;

/// <summary>
/// Service for reporting progress updates to UI components.
/// Uses events to decouple progress reporting from UI rendering.
///
/// Supports two units: plain step counts (Start) and BYTES (StartBytes). Byte mode exists
/// because file counts lie on audiobooks — a four-file book with gigabyte tracks would sit
/// frozen and then jump 25% per file, while bytes flow continuously through the whole move.
/// </summary>
public class ProgressService
{
    public event Action? OnProgressChanged;

    public long Current { get; private set; }
    public long Total { get; private set; }
    public string Status { get; private set; } = "";
    public bool IsActive { get; private set; }

    /// <summary>True when Current/Total are byte counts — the UI shows MB/GB instead of raw numbers.</summary>
    public bool ShowAsBytes { get; private set; }

    public double Percentage => Total > 0 ? (double)Current / Total * 100 : 0;

    /// <summary>
    /// Percentage formatted for CSS. Interpolating the raw double into style="width: ...%"
    /// renders with the CURRENT culture — on many European systems that is a decimal COMMA,
    /// which is invalid CSS, so the bar silently stayed at width 0 ("always white").
    /// </summary>
    public string PercentageCss => Percentage.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    public string CurrentDisplay => ShowAsBytes ? FormatBytes(Current) : Current.ToString();
    public string TotalDisplay => ShowAsBytes ? FormatBytes(Total) : Total.ToString();

    public void Start(long total, string status = "Starting...")
    {
        Total = total;
        Current = 0;
        Status = status;
        IsActive = true;
        ShowAsBytes = false;
        NotifyChanged();
    }

    /// <summary>Starts a byte-denominated progress run — Update() then takes bytes completed.</summary>
    public void StartBytes(long totalBytes, string status = "Starting...")
    {
        Total = totalBytes;
        Current = 0;
        Status = status;
        IsActive = true;
        ShowAsBytes = true;
        NotifyChanged();
    }

    public void Update(long current, string? status = null)
    {
        Current = current;
        if (status != null)
        {
            Status = status;
        }
        NotifyChanged();
    }

    public void Increment(string? status = null)
    {
        Current++;
        if (status != null)
        {
            Status = status;
        }
        NotifyChanged();
    }

    public void SetStatus(string status)
    {
        Status = status;
        NotifyChanged();
    }

    public void Complete(string status = "Done!")
    {
        Current = Total;
        Status = status;
        IsActive = false;
        NotifyChanged();
    }

    public void Reset()
    {
        Current = 0;
        Total = 0;
        Status = "";
        IsActive = false;
        ShowAsBytes = false;
        NotifyChanged();
    }

    private static string FormatBytes(long bytes)
    {
        const double GB = 1024.0 * 1024 * 1024;
        const double MB = 1024.0 * 1024;
        return bytes >= GB ? $"{bytes / GB:F2} GB" : $"{bytes / MB:F0} MB";
    }

    private void NotifyChanged()
    {
        OnProgressChanged?.Invoke();
    }
}
