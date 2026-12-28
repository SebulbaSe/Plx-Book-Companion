# Plx Book Companion

A desktop app that prepares audiobooks for your own Plex library and keeps their metadata tidy.
It works with any Plex server and goes well with [PLX Book](https://fabriken.se/plxbook), an
audiobook player for Plex.

It runs on macOS (Apple silicon) and Windows.

## Download

The links give the newest version. [All versions and what is new in them](https://github.com/SebulbaSe/Plx-Book-Companion/releases)

**macOS:** get [PlxBook-Companion-Mac.zip](https://github.com/SebulbaSe/Plx-Book-Companion/releases/latest/download/PlxBook-Companion-Mac.zip).
Unpack the zip file and move **PlxBook Companion** to Applications. It needs macOS 14 or later on a Mac
with Apple silicon. The app is signed and notarized by Apple.

**Windows:** get [PlxBook-Companion-Windows.zip](https://github.com/SebulbaSe/Plx-Book-Companion/releases/latest/download/PlxBook-Companion-Windows.zip).
Unpack the whole zip file and start
**PlxBookCompanion.exe** in the **PlxBook Companion** folder. It needs 64-bit Windows 10 or 11. The app is
not signed yet, so Windows may warn about it: choose **More info**, then **Run anyway**.

## What it does

| Page | What it is for |
| --- | --- |
| Prepare Book | Search for metadata, tag and rename the files, choose a cover, split or convert audio |
| Move Book | Move prepared books into a Plex library, scan it and fill in the metadata |
| Update Metadata | Update books that are already in Plex |
| Authors | Find portraits and biographies for authors |
| Single Track | Find books that are one long file and split them |
| Prepare Zip | Unpack a zip file into `_zips` in the download folder |

## Before you start

- A Plex server with a music library for your audiobooks, and the library's folders reachable from
  this computer (a local disk or a mounted network share).
- [ffmpeg](https://ffmpeg.org), if you want to split or convert books: `brew install ffmpeg` on macOS,
  `winget install Gyan.FFmpeg` in Windows.

Sign in to Plex, choose your library, then open **Settings** and choose your folders. Point each Plex
library at its folder on this computer.

The app changes files and Plex metadata. Keep a backup of books you cannot replace.

## Build it yourself

You need the .NET 11 SDK with the MAUI workload (`dotnet workload install maui`) and Xcode.

    dotnet publish src/PlxBookCompanion/PlxBookCompanion.csproj -c Release \
      -f net11.0-maccatalyst -r maccatalyst-arm64

The app is then in `src/PlxBookCompanion/bin/Release/net11.0-maccatalyst/maccatalyst-arm64/`.

Run the tests with `dotnet test tests/PlxBookCompanion.Tests`.

## License

[MIT](LICENSE). Not affiliated with Plex, Audible or Storytel.
