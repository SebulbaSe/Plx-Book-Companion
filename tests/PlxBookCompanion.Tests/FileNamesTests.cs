using PlxBookCompanion.Helpers;
using Xunit;

namespace PlxBookCompanion.Tests;

public class FileNamesTests
{
    [Theory]
    [InlineData("Dune: Part 1", "Dune - Part 1", "Dune - Part 1")]
    [InlineData("Fact/Fiction", "Fact_Fiction", "Fact_Fiction")]
    [InlineData(@"A\B", "A-B", "A-B")]
    [InlineData("Who? \"Me\"", "Who? \"Me\"", "Who_ _Me_")]
    [InlineData("J.R.", "J.R.", "J.R")]
    [InlineData("Con", "Con", "_Con")]
    [InlineData("Nul.txt", "Nul.txt", "_Nul.txt")]
    [InlineData("Näcken", "Näcken", "Näcken")]
    public void Sanitize_gives_a_name_the_system_can_store(string name, string mac, string windows)
    {
        Assert.Equal(mac, FileNames.Sanitize(name, forWindows: false));
        Assert.Equal(windows, FileNames.Sanitize(name, forWindows: true));
    }

    [Theory]
    [InlineData("A: B?", "A: B?", "A B")]
    [InlineData("A/B", "AB", "AB")]
    public void Strip_takes_the_characters_away(string name, string mac, string windows)
    {
        Assert.Equal(mac, FileNames.Strip(name, forWindows: false));
        Assert.Equal(windows, FileNames.Strip(name, forWindows: true));
    }

    [Theory]
    [InlineData("A: B/01 Who?.mp3", "A_ B/01 Who_.mp3")]
    [InlineData("Folder./a.mp3", "Folder/a.mp3")]
    [InlineData("../a.mp3", "../a.mp3")]
    [InlineData("C:/a.mp3", "C_/a.mp3")]
    public void Stored_is_a_zip_path_Windows_can_store(string path, string windows)
    {
        Assert.Equal(windows, FileNames.Stored(path, forWindows: true));
        Assert.Equal(path, FileNames.Stored(path, forWindows: false));
    }

    [Fact]
    public void A_renamed_file_is_not_missing_but_one_written_over_is()
    {
        ZipContent[] zip = [new("a?.mp3", 1), new("a*.mp3", 2), new("b?.mp3", 3)];
        ZipContent[] folder = [new("a_.mp3", 2), new("b_.mp3", 3)];
        Assert.Equal(["a?.mp3"], ZipContents.Missing(zip, folder, forWindows: true));
    }
}
