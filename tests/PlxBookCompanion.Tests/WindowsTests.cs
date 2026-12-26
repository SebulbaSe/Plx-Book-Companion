using System.Diagnostics;
using PlxBookCompanion.Helpers;
using PlxBookCompanion.Services;
using Xunit;

namespace PlxBookCompanion.Tests;

/// <summary>What only Windows itself can answer. These pass without doing anything on other systems.</summary>
public class WindowsTests
{
    [Fact]
    public void A_file_goes_to_the_recycle_bin()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.Combine(Path.GetTempPath(), $"plxbook å {Guid.NewGuid()}.zip");
        File.WriteAllText(file, "x");
        Assert.Null(Trash.Move(file));
        Assert.False(File.Exists(file));
        Assert.NotNull(Trash.Move(file));
    }

    [Fact]
    public async Task The_program_holding_a_file_is_named()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("plxbook");
        var file = Path.Combine(folder.FullName, "held å.txt");
        File.WriteAllText(file, "x");
        using var holder = Process.Start(new ProcessStartInfo("powershell",
            $"-NoProfile -Command \"$f=[IO.File]::Open('{file}','Open','Read','None'); Write-Output ready; Start-Sleep 60\"")
            { RedirectStandardOutput = true, UseShellExecute = false })!;
        try
        {
            Assert.Equal("ready", await holder.StandardOutput.ReadLineAsync());
            var holders = await FileLockInspector.WhoHoldsAsync(folder.FullName);
            Assert.Contains(holders, h => h.Pid == holder.Id && h.File == file && h.Process.Length > 0);
        }
        finally
        {
            holder.Kill();
            holder.WaitForExit();
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_tool_in_the_path_is_found() =>
        Assert.True(File.Exists(MediaTools.Find(OperatingSystem.IsWindows() ? "where" : "env")));
}
