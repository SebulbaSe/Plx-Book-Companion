The first Windows version, for those who want to try it early.

**This is a beta.** The app starts in Windows and its automatic tests pass there, but signing in, choosing
folders, Prepare Book, Move Book and splitting have not been tried on a real Windows computer yet.
The app moves and changes files, so try it on a copy of a book first.

## Install

1. Download the zip file below and unpack all of it.
2. Open the **PlxBook Companion** folder and start **PlxBookCompanion.exe**.
3. The app is not signed yet, so Windows may warn about it. Choose **More info**, then **Run anyway**.

It needs 64-bit Windows 10 or 11. To split or convert books, also install ffmpeg:
`winget install Gyan.FFmpeg`, then restart the app.

Something not working? Please open an [issue](https://github.com/SebulbaSe/Plx-Book-Companion/issues).
Log files are in `%LOCALAPPDATA%\PlxBook Companion\Logs`. They can hold folder names and book titles,
so look through them before you share them.
