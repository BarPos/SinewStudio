using System.Text;

namespace Sinew.Studio.Notebooks;

/// <summary>One cell as the notebook editor keeps it.</summary>
/// <param name="IsCode">True for a Sinew code cell, false for Markdown text.</param>
/// <param name="Source">The cell's text, without fences.</param>
/// <param name="Name">The name after <c>```sinew</c>, or null.</param>
internal sealed record NotebookCellText(bool IsCode, string Source, string? Name = null);

/// <summary>Where a cell's code sits in the written notebook.</summary>
/// <param name="First">The file line (from 0) of the cell's first written line.</param>
/// <param name="Count">How many lines of the cell were written.</param>
/// <param name="Skipped">Blank lines at the start of the cell that are not written.</param>
internal readonly record struct CellLines(int First, int Count, int Skipped)
{
    /// <summary>The cell's own line (from 0) for a file line, or -1 when the file line is not in this cell.</summary>
    public int CellLine(int fileLine) => Count > 0 && fileLine >= First && fileLine < First + Count ? fileLine - First + Skipped : -1;
}

/// <summary>
/// Reads and writes <c>.snwnb</c> notebooks: Markdown whose <c>```sinew</c> blocks are code cells. Reading uses the
/// engine's own parser, so Studio and <c>sinew run</c> always agree on where the cells are.
/// </summary>
internal static class NotebookText
{
    public const string Extension = ".snwnb";

    public static bool IsNotebook(string? path) => path is not null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public static (string? Title, List<NotebookCellText> Cells) Read(string text)
    {
        var notebook = global::Sinew.Syntax.Notebook.Parse(text);
        return (notebook.Title, notebook.Cells.Select(c => new NotebookCellText(c.IsCode, c.Source, c.Name)).ToList());
    }

    /// <summary>Writes the notebook back: front matter when there is a title, then the cells with a blank line between them.</summary>
    public static string Write(string? title, IEnumerable<NotebookCellText> cells) => Write(title, cells, out _);

    /// <summary>Writes the notebook and says where each cell's code went, so file lines can be mapped back to cells.</summary>
    public static string Write(string? title, IEnumerable<NotebookCellText> cells, out List<CellLines> lines)
    {
        var sb = new StringBuilder();
        lines = [];
        int line = 0;
        if (!string.IsNullOrWhiteSpace(title))
        {
            sb.Append("---\ntitle: ").Append(title.Trim()).Append("\n---\n");
            line = 3;
        }

        bool first = true;
        foreach (var cell in cells)
        {
            string normalized = cell.Source.ReplaceLineEndings("\n");
            string source = normalized.Trim('\n');
            int skipped = normalized.Length - normalized.TrimStart('\n').Length;
            int count = source.Length == 0 ? 0 : source.Count(c => c == '\n') + 1;
            if (!cell.IsCode && source.Trim().Length == 0)
            {
                lines.Add(new CellLines(line, 0, 0));
                continue; // an empty text cell would not survive reading the file again
            }

            if (!first)
            {
                sb.Append('\n');
                line++;
            }

            first = false;
            if (cell.IsCode)
            {
                sb.Append("```sinew");
                if (!string.IsNullOrWhiteSpace(cell.Name))
                {
                    sb.Append(' ').Append(cell.Name.Trim());
                }

                sb.Append('\n');
                lines.Add(new CellLines(line + 1, count, skipped));
                if (source.Length > 0)
                {
                    sb.Append(source).Append('\n');
                }

                sb.Append("```\n");
                line += count + 2;
            }
            else
            {
                lines.Add(new CellLines(line, count, skipped));
                sb.Append(source).Append('\n');
                line += count;
            }
        }

        return sb.ToString();
    }
}
