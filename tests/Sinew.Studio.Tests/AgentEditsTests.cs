using Sinew.Studio.Editor;

namespace Sinew.Studio.Tests;

public sealed class AgentEditsTests
{
    [Theory]
    [InlineData("a = 1\nb = 2\n", "a = 1\nb = 3\n", 10, 1, "3")]
    [InlineData("x = 1\n", "# note\nx = 1\n", 0, 0, "# note\n")]
    [InlineData("x = 1\ny = 2\n", "x = 1\n", 6, 6, "")]
    [InlineData("same", "same", 4, 0, "")]
    [InlineData("", "new text", 0, 0, "new text")]
    public void Finds_the_one_change_between_two_texts(string old, string text, int start, int removed, string inserted)
    {
        var diff = AgentEdits.Diff(old, text);

        Assert.Equal((start, removed, inserted), diff);
        Assert.Equal(text, old[..diff.Start] + diff.Inserted + old[(diff.Start + diff.Removed)..]);
    }

    [Fact]
    public void Repeated_letters_are_not_counted_twice()
    {
        var diff = AgentEdits.Diff("aaa", "aaaa");

        Assert.Equal(1, diff.Inserted.Length);
        Assert.Equal(0, diff.Removed);
    }
}
