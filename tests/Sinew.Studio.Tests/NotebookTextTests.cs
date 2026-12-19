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

    [Fact]
    public void Maps_file_lines_back_to_cell_lines()
    {
        NotebookCellText[] cells =
        [
            new(false, "# Sales"),
            new(true, "\nx = 1\ny = 2", "load"),
            new(false, "  "),
            new(true, ""),
            new(true, "x + y"),
        ];
        string text = NotebookText.Write("Sales", cells, out var lines);
        string[] fileLines = text.Split('\n');

        Assert.Equal(cells.Length, lines.Count);
        Assert.Equal("x = 1", fileLines[lines[1].First]);
        Assert.Equal(1, lines[1].CellLine(lines[1].First)); // the blank first line of the cell is not written
        Assert.Equal(2, lines[1].CellLine(lines[1].First + 1));
        Assert.Equal(-1, lines[1].CellLine(lines[1].First + 2));
        Assert.Equal(-1, lines[3].CellLine(lines[3].First));
        Assert.Equal("x + y", fileLines[lines[4].First]);
        Assert.Equal(0, lines[4].CellLine(lines[4].First));
    }
}
