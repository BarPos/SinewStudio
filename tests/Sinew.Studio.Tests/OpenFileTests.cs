using Sinew.Studio.Editor;

namespace Sinew.Studio.Tests;

public sealed class OpenFileTests
{
    [Theory]
    [InlineData("sales.snw", "Sinew")]
    [InlineData("SALES.SNW", "Sinew")]
    [InlineData("analysis.snwnb", "Notebook")]
    [InlineData("README.md", "Markdown")]
    [InlineData("notes.markdown", "Markdown")]
    [InlineData("data.csv", "Text")]
    [InlineData("sinew.toml", "Text")]
    [InlineData("Makefile", "Text")]
    [InlineData(null, "Sinew")]
    public void Picks_how_to_show_a_file_from_its_extension(string? path, string expected)
        => Assert.Equal(expected, OpenFile.KindOf(path).ToString());

    [Fact]
    public void Text_files_open_and_binary_files_do_not()
    {
        string folder = Directory.CreateTempSubdirectory("sinew-open").FullName;
        try
        {
            string csv = Path.Combine(folder, "data.csv");
            File.WriteAllText(csv, "region,amount\nnorth,12\n");
            string picture = Path.Combine(folder, "chart.png");
            File.WriteAllBytes(picture, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D]);
            string empty = Path.Combine(folder, "empty.txt");
            File.WriteAllText(empty, "");

            Assert.True(OpenFile.LooksLikeText(csv));
            Assert.True(OpenFile.LooksLikeText(empty));
            Assert.False(OpenFile.LooksLikeText(picture));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
