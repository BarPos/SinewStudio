using Sinew.Studio.Session;

namespace Sinew.Studio.Tests;

public sealed class StyledTextTests
{
    [Fact]
    public void Reads_bold_colours_and_backgrounds()
    {
        var pieces = StyledText.Parse("\u001b[1mPaid\u001b[0m a \u001b[1;38;2;255;0;16;48;2;1;2;3mx\u001b[0m");

        Assert.Equal(
            [
                new TextPiece("Paid", new TextLook(Bold: true)),
                new TextPiece(" a ", default),
                new TextPiece("x", new TextLook(Bold: true, Foreground: 0xFF0010, Background: 0x010203)),
            ],
            pieces);
    }

    [Theory]
    [InlineData("\u001b[38;5;196m", 0xFF0000u)]
    [InlineData("\u001b[38;5;232m", 0x080808u)]
    [InlineData("\u001b[38;5;16m", 0x000000u)]
    public void Reads_the_256_colours(string code, uint colour)
        => Assert.Equal(colour, Assert.Single(StyledText.Parse(code + "x")).Look.Foreground);

    [Fact]
    public void A_code_cut_in_two_and_a_look_go_on_in_the_next_piece()
    {
        var reader = new StyledText();

        Assert.Equal("a", Assert.Single(reader.Read("a\u001b[1")).Text);
        Assert.Equal(new TextPiece("b", new TextLook(Bold: true)), Assert.Single(reader.Read("mb")));
        Assert.Equal(new TextPiece("c", new TextLook(Bold: true)), Assert.Single(reader.Read("c")));
        Assert.Equal(new TextPiece("d", default), Assert.Single(reader.Read("\u001b[md")));
    }

    [Fact]
    public void Plain_leaves_out_every_code()
    {
        Assert.Equal("no codes", StyledText.Plain("no codes"));
        Assert.Equal("ab c", StyledText.Plain("\u001b[2ma\u001b[0mb\u001b[2K c"));
    }
}
