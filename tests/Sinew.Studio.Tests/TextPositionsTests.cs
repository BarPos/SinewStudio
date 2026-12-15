using Sinew.Studio.Lsp;

namespace Sinew.Studio.Tests;

public sealed class TextPositionsTests
{
    [Theory]
    [InlineData("ab\ncd", 0, 0, 0)]
    [InlineData("ab\ncd", 1, 1, 4)]
    [InlineData("ab\r\ncd", 1, 0, 4)]
    [InlineData("ab\r\ncd", 0, 9, 2)] // past the end of the line stops before \r\n
    [InlineData("ab", 5, 0, 2)] // past the last line is the end of the text
    public void Converts_positions_to_offsets(string text, int line, int character, int offset)
        => Assert.Equal(offset, TextPositions.OffsetOf(text, new LspPosition(line, character)));

    [Theory]
    [InlineData("ab\ncd", 4, 1, 1)]
    [InlineData("ab\ncd", 3, 1, 0)]
    [InlineData("ab", 99, 0, 2)]
    public void Converts_offsets_to_positions(string text, int offset, int line, int character)
        => Assert.Equal(new LspPosition(line, character), TextPositions.PositionOf(text, offset));
}
