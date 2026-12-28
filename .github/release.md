PlxBook Companion prepares audiobooks for your own Plex library and keeps their metadata tidy.

The app moves and changes files. Keep a backup of books you cannot replace.

## New in this version

- A new icon, the same as in the audiobook player [PLX Book](https://fabriken.se/plxbook)
- Mac: the user manual opens inside the app, and its text is up to date
- Mac: a Plex folder such as `/data/audio` is no longer mixed up with `/data/audiobooks`

## Install on a Mac

1. Download **PlxBook-Companion-Mac.zip** below and unpack it.
2. Move **PlxBook Companion** to Applications and start it.

It needs macOS 14 or later on a Mac with Apple silicon. The app is signed and notarized by Apple.
To split or convert books, also install ffmpeg: `brew install ffmpeg`.

## Install in Windows

1. Download **PlxBook-Companion-Windows.zip** below and unpack all of it.
2. Open the **PlxBook Companion** folder and start **PlxBookCompanion.exe**.
3. The app is not signed yet, so Windows may warn about it. Choose **More info**, then **Run anyway**.

It needs 64-bit Windows 10 or 11. To split or convert books, also install ffmpeg:
`winget install Gyan.FFmpeg`, then restart the app.

## Updating

Quit the app and replace the old one with the new one. Your settings are kept.

Something not working? Please open an [issue](https://github.com/SebulbaSe/Plx-Book-Companion/issues).
Log files are in `~/Library/Logs/PlxBook Companion` on a Mac and
`%LOCALAPPDATA%\PlxBook Companion\Logs` in Windows. They can hold folder names and book titles,
so look through them before you share them.
