using System.Text;

namespace Sinew.Studio.Notebooks;

/// <summary>One cell as the notebook editor keeps it.</summary>
/// <param name="IsCode">True for a Sinew code cell, false for Markdown text.</param>
/// <param name="Source">The cell's text, without fences.</param>
/// <param name="Name">The name after <c>```sinew</c>, or null.</param>
internal sealed record NotebookCellText(bool IsCode, string Source, string? Name = null);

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
    public static string Write(string? title, IEnumerable<NotebookCellText> cells)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(title))
        {
            sb.Append("---\ntitle: ").Append(title.Trim()).Append("\n---\n");
        }

        bool first = true;
        foreach (var cell in cells)
        {
            string source = cell.Source.ReplaceLineEndings("\n").Trim('\n');
            if (!cell.IsCode && source.Trim().Length == 0)
            {
                continue; // an empty text cell would not survive reading the file again
            }

            if (!first)
            {
                sb.Append('\n');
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
                if (source.Length > 0)
                {
                    sb.Append(source).Append('\n');
                }

                sb.Append("```\n");
            }
            else
            {
                sb.Append(source).Append('\n');
            }
        }

        return sb.ToString();
    }
}
