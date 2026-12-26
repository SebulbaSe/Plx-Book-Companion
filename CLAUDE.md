# CLAUDE.md

PlxBook Companion is a .NET 11 MAUI Blazor Hybrid desktop app (macOS first, Windows later) that
prepares audiobooks and updates their metadata in the user's own Plex library.

## Rules
- This repo is meant to be public. No private addresses, keys, names, server paths or examples from
  someone's own library, in code, comments, tests or commit messages.
- Everything is in English: UI, comments, documentation, commit messages.
- Everything runs on the user's own computer against their folders and their Plex server. No
  companion server.
- Pages use the services (`AudiobookFileService`, `BookOperationsService`...), never the file system
  directly.

## Build (macOS)
Always `dotnet publish`; `dotnet build` leaves an incomplete wwwroot in the app bundle.

    rm -rf src/PlxBookCompanion/bin src/PlxBookCompanion/obj
    dotnet publish src/PlxBookCompanion/PlxBookCompanion.csproj -c Release \
      -f net11.0-maccatalyst -r maccatalyst-arm64 -p:ValidateXcodeVersion=false

## Do not build under a running app
The build deletes and rewrites the app bundle. A copy that is open then lacks files it has not loaded
yet and can stop with "An unhandled error has occurred". Quit the app first. Errors nobody caught are
in `~/Library/Logs/PlxBook Companion/` (`[Error]`, see Services/ErrorLog.cs).
