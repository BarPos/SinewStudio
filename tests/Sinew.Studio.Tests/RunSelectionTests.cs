using Sinew.Studio.Editor;

namespace Sinew.Studio.Tests;

public sealed class RunSelectionTests
{
    private const string Text = "a = 1\n\nb = a + 1\r\nb";

    [Fact]
    public void The_selection_wins()
        => Assert.Equal("1\n\nb", RunSelection.CodeToRun(Text, 4, 4, 0));

    [Theory]
    [InlineData(0, "a = 1")]
    [InlineData(5, "a = 1")]
    [InlineData(7, "b = a + 1")]
    [InlineData(16, "b = a + 1")]
    [InlineData(18, "b")]
    public void Without_a_selection_the_caret_line_runs(int caret, string expected)
        => Assert.Equal(expected, RunSelection.CodeToRun(Text, 0, 0, caret));

    [Fact]
    public void Blank_lines_run_nothing()
        => Assert.Null(RunSelection.CodeToRun(Text, 0, 0, 6));
}
