using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using PlxBookCompanion.Services;

namespace PlxBookCompanion;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        // Enable legacy code pages (Windows-1252, etc.) needed for reading .nfo / .txt files
        // produced by tools like inAudible that don't write UTF-8.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        var builder = MauiApp.CreateBuilder();

        // TagLib writes several genres into an ID3v2.3 TCON frame joined with "/" ("Crime/Thriller"),
        // and Plex reads that as ONE genre. ID3v2.4 keeps them as separate values, so every tag
        // is written as 2.4 regardless of what the source file had.
        TagLib.Id3v2.Tag.DefaultVersion = 4;
        TagLib.Id3v2.Tag.ForceDefaultVersion = true;
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

        builder.Services.AddMauiBlazorWebView();

#if MACCATALYST
        // The first click in an inactive window acts, instead of only activating it (see FirstMouse).
        builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios
            .OnActivated(_ => AppDelegate.EnableFirstMouse())
            .SceneOnActivated(_ => AppDelegate.EnableFirstMouse())));
#endif

        // Register services as singletons
        builder.Services.AddSingleton<LogService>();
        builder.Services.AddSingleton<SettingsService>();
        builder.Services.AddSingleton<FolderPickerService>();
        builder.Services.AddSingleton<SettingsBackupService>();
        builder.Services.AddSingleton<PlexService>();
        builder.Services.AddSingleton<BookMarketService>();
        builder.Services.AddSingleton<IBookMarketSource>(sp => sp.GetRequiredService<BookMarketService>());
        builder.Services.AddSingleton<StorytelService>();
        builder.Services.AddSingleton<AudibleService>();
        builder.Services.AddSingleton<OpenLibraryService>();
        builder.Services.AddSingleton<OriginalYearService>();
        builder.Services.AddSingleton<CompletedBooksService>();
        builder.Services.AddSingleton<AudiobookImportService>();
        builder.Services.AddSingleton<GenreCatalogService>();
        builder.Services.AddSingleton<AppStateService>();
        builder.Services.AddSingleton<PrepareAudiobookStateService>();
        builder.Services.AddSingleton<LocalAudioServerService>();
        builder.Services.AddSingleton<ProgressService>();
        builder.Services.AddSingleton<M4bSplitterService>();
        builder.Services.AddSingleton<BookSplitService>();
        builder.Services.AddSingleton<AuthorImageSearchService>();
        // Pages inject the *Service classes; the Local* ones do the work.
        builder.Services.AddSingleton<LocalAudiobookFileSource>();
        builder.Services.AddSingleton<LocalArchiveSource>();
        builder.Services.AddSingleton<ArchiveService>();
        builder.Services.AddSingleton<AuthorPortraitSession>();
        builder.Services.AddSingleton<NarratorCatalogService>();
        builder.Services.AddSingleton<SeriesCatalogService>();
        builder.Services.AddSingleton<AudiobookFileService>();
        builder.Services.AddSingleton<MoveFollowUpStore>();
        // Reading inside the audio files.
        builder.Services.AddSingleton<LocalAudioAnalysisSource>();
        builder.Services.AddSingleton<AudioAnalysisService>();
        // Writing a book: tag, rename, move to Done, NFO.
        builder.Services.AddSingleton<ImageResizeService>();
        builder.Services.AddSingleton<HtmlNfoWriter>();
        builder.Services.AddSingleton<LocalBookOperations>();
        builder.Services.AddSingleton<BookOperationsService>();
        // Move Book: the Done folder and the NFO tree.
        builder.Services.AddSingleton<LocalPendingBookSource>();
        builder.Services.AddSingleton<PendingBookService>();
        // Book metadata sources. Pages inject BookMetadataService and never test which one is
        // selected; the dropdown does, through the facade.
        builder.Services.AddSingleton<AudibleMetadataSource>();
        builder.Services.AddSingleton<StorytelMetadataSource>();
        builder.Services.AddSingleton<BookMetadataService>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        var app = builder.Build();
        ErrorLog.Start(app.Services.GetRequiredService<LogService>());
        return app;
    }
}
