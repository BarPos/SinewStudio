using System.Text;
using Sinew.Studio.Previews;

namespace Sinew.Studio.Tests;

public sealed class PreviewFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("sinew-studio-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Make(string name, byte[] bytes)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Theory]
    [InlineData("a.pdf", true, false)]
    [InlineData("a.PNG", true, false)]
    [InlineData("a.svg", true, false)]
    [InlineData("a.docx", false, true)]
    [InlineData("a.snw", false, false)]
    [InlineData("pdf", false, false)]
    public void Knows_what_to_show_by_the_extension(string name, bool preview, bool elsewhere)
    {
        Assert.Equal(preview, PreviewFile.CanPreview(name));
        Assert.Equal(elsewhere, PreviewFile.OpensElsewhere(name));
    }

    [Fact]
    public void Reads_the_pages_of_a_pdf()
    {
        using var file = PreviewFile.Open(Make("a.pdf", SamplePdf.Make("One", "Two", "Three")));

        Assert.Equal(3, file.PageCount);
        Assert.Equal("3 pages", file.Description);
        Assert.Equal(480, file.PageSize(2).Width, 0.01); // 360 points
        Assert.Equal(576, file.PageSize(2).Height, 0.01);
    }

    [Fact]
    public void Reads_the_size_of_an_svg_and_draws_it_as_a_png()
    {
        byte[] svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"20\"><rect width=\"40\" height=\"20\" fill=\"#0000ff\"/></svg>");
        using var file = PreviewFile.Open(Make("a.svg", svg));
        byte[] png = SvgFile.ToPng(svg)!;
        using var picture = new PictureFile(png);

        Assert.Equal("40 × 20", file.Description);
        Assert.Equal("80 × 40", picture.Description);
        Assert.Equal(1, picture.FrameCount);
    }

    [Fact]
    public void Reads_the_frames_of_a_gif()
    {
        // Two frames of one pixel, 50 hundredths of a second each.
        byte[] frame = [0x21, 0xF9, 4, 0, 50, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0];
        byte[] gif = [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 255, 0, 0, 0, 0, 255, .. frame, .. frame, 0x3B];
        using var picture = new PictureFile(gif);

        Assert.Equal(2, picture.FrameCount);
        Assert.Equal(TimeSpan.FromMilliseconds(500), picture.FrameTime(1));
    }

    [Theory]
    [InlineData("a.pdf")]
    [InlineData("a.png")]
    [InlineData("a.svg")]
    public void Says_when_a_file_is_not_what_its_name_says(string name)
        => Assert.Throws<InvalidDataException>(() => PreviewFile.Open(Make(name, "nonsense"u8.ToArray())));
}
