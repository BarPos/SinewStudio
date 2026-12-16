using Sinew.Studio.Notebooks;

namespace Sinew.Studio.Tests;

public sealed class NotebookTextTests
{
    [Fact]
    public void Reads_title_text_and_code_cells()
    {
        var (title, cells) = NotebookText.Read("---\ntitle: Sales\n---\n# Sales\n\n```sinew load\nx = 1\n```\n\nAfter.\n");

        Assert.Equal("Sales", title);
        Assert.Equal(
            [new NotebookCellText(false, "# Sales"), new NotebookCellText(true, "x = 1", "load"), new NotebookCellText(false, "After.")],
            cells);
    }

    [Fact]
    public void Writes_what_it_reads()
    {
        const string text = "---\ntitle: Sales\n---\n# Sales\n\n```sinew load\nx = 1\ny = 2\n```\n\nSome text\nover two lines.\n\n```sinew\nx + y\n```\n";
        var (title, cells) = NotebookText.Read(text);

        Assert.Equal(text, NotebookText.Write(title, cells));
    }

    [Fact]
    public void Skips_empty_text_cells_and_keeps_empty_code_cells()
    {
        string text = NotebookText.Write(null, [new NotebookCellText(false, "  "), new NotebookCellText(true, "")]);

        Assert.Equal("```sinew\n```\n", text);
        Assert.Equal([new NotebookCellText(true, "")], NotebookText.Read(text).Cells);
    }
}
