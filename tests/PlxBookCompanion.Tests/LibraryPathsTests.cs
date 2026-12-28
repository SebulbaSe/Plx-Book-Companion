using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

public class LibraryPathsTests
{
    [Theory]
    // Plex on a NAS, the app on a Mac, in Windows with a drive letter, and in Windows with a network path
    [InlineData("/data/books/A/B 1", "/data/books", "/Volumes/books", "/Volumes/books/A/B 1")]
    [InlineData("/data/books/A/B 1", "/data/books/", @"D:\Books", @"D:\Books\A\B 1")]
    [InlineData("/data/books/A/B 1", "/data/books", @"\\nas\books\", @"\\nas\books\A\B 1")]
    // and back again for the scan
    [InlineData(@"D:\Books\A\B 1", @"D:\Books", "/data/books", "/data/books/A/B 1")]
    [InlineData(@"d:/books/A", @"D:\Books\", "/data/books", "/data/books/A")]
    // Plex itself in Windows
    [InlineData(@"E:\Audio\A\B", @"E:\Audio", "/Volumes/audio", "/Volumes/audio/A/B")]
    [InlineData(@"E:\Audio\A\B", @"E:\Audio", @"E:\Audio", @"E:\Audio\A\B")]
    // a whole disk as the library
    [InlineData("/data/A", "/data", @"D:\", @"D:\A")]
    [InlineData(@"D:\A\B", @"D:\", "/data", "/data/A/B")]
    [InlineData("/data/books", "/data/books", @"D:\Books", @"D:\Books")]
    public void A_path_moves_to_the_other_root(string path, string from, string to, string expected) =>
        Assert.Equal(expected, LibraryPaths.Rebase(path, from, to));

    [Theory]
    [InlineData("/data/audiobooks/A", "/data/audio")]
    [InlineData(@"D:\Books2\A", @"D:\Books")]
    [InlineData("/other/A", "/data")]
    [InlineData(@"D:\Books", "/data")]
    [InlineData(null, "/data")]
    [InlineData("/data/A", "")]
    public void A_path_outside_the_root_does_not_move(string? path, string from) =>
        Assert.Null(LibraryPaths.Rebase(path, from, "/x"));

    [Fact]
    public void A_backslash_in_a_mac_name_is_a_letter() =>
        Assert.Equal(@"A\B/C", LibraryPaths.Relative(@"/data/A\B/C", "/data"));

    [Theory]
    [InlineData("/data/books/English/", "English")]
    [InlineData(@"D:\Books\English\", "English")]
    [InlineData(@"\\nas\books", "books")]
    [InlineData("", "")]
    public void The_last_folder(string path, string name) => Assert.Equal(name, LibraryPaths.LastFolder(path));

    [Theory]
    [InlineData("/data", "A/B")]
    [InlineData(@"D:\Books", "A/B")]
    [InlineData(@"D:\", "A")]
    public void Below_and_Relative_are_each_others_opposites(string root, string relative) =>
        Assert.Equal(relative, LibraryPaths.Relative(LibraryPaths.Below(root, relative), root));
}
