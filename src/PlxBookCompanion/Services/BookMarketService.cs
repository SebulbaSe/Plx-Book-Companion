using System.Globalization;
using PlxBookCompanion.Helpers;

namespace PlxBookCompanion.Services;

/// <summary>Says which country's stores the searches use right now.</summary>
public interface IBookMarketSource
{
    BookMarket Current { get; }
}

/// <summary>
/// The country chosen in Settings, or with "Automatic" the one that fits the selected Plex library.
/// Asked at every search, so a change of library or setting applies at once.
/// </summary>
public class BookMarketService(SettingsService settings, AppStateService appState) : IBookMarketSource
{
    public BookMarket Current => BookMarkets.Resolve(settings.Settings.BookCountry, appState.SelectedLibrary?.Language, SystemRegion);

    public bool IsAutomatic => BookMarkets.ByCode(settings.Settings.BookCountry) == null;

    /// <summary>What "Automatic" gives for the selected library, whatever is saved.</summary>
    public BookMarket Automatic => BookMarkets.Resolve(null, appState.SelectedLibrary?.Language, SystemRegion);

    /// <summary>
    /// The search source to show for the country in force. A choice is remembered per country, so that
    /// Storytel for a Swedish library does not follow along to an English one.
    /// </summary>
    public string GetSource(string preferenceKey) =>
        Preferences.Default.Get($"{preferenceKey}_{Current.Code}", Current.DefaultSource);

    public void SaveSource(string preferenceKey, string source) =>
        Preferences.Default.Set($"{preferenceKey}_{Current.Code}", source);

    private static string? SystemRegion
    {
        get
        {
            try { return RegionInfo.CurrentRegion.TwoLetterISORegionName; }
            catch (ArgumentException) { return null; }
        }
    }
}
