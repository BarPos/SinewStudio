using System.Text;
using System.Text.RegularExpressions;

namespace Sinew.Studio.Help;

/// <summary>A block of a reference page.</summary>
internal abstract record DocBlock;

/// <summary>A heading, with the anchor other pages link to (#where).</summary>
internal sealed record DocHeading(int Level, string Text, string Anchor) : DocBlock;

/// <summary>A paragraph of inline text.</summary>
internal sealed record DocParagraph(string Text) : DocBlock;

/// <summary>A fenced code block; <paramref name="Language"/> is sinew for code that runs.</summary>
internal sealed record DocCode(string Language, string Code) : DocBlock;

/// <summary>A bulleted or numbered list; each item is inline text.</summary>
internal sealed record DocList(bool Numbered, IReadOnlyList<string> Items) : DocBlock;

/// <summary>A table: a header row and the rows under it, each cell inline text.</summary>
internal sealed record DocTable(IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows) : DocBlock;

/// <summary>A quoted note.</summary>
internal sealed record DocQuote(string Text) : DocBlock;

/// <summary>A piece of inline text: plain, code, bold, italic or a link.</summary>
internal sealed record DocInline(string Text, DocInlineKind Kind, string? Target = null);

internal enum DocInlineKind
{
    Plain,
    Code,
    Bold,
    Italic,
    Link,
}

/// <summary>
/// Reads the Markdown of Sinew's reference pages (the subset they use: headings, paragraphs, fenced code, lists,
/// tables and quotes), leaving out the site's own markup such as front matter and the table of contents.
/// </summary>
internal static partial class MarkdownDoc
{
    /// <summary>The page's title (its first heading) and blocks.</summary>
    public static (string Title, List<DocBlock> Blocks) Parse(string markdown)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var blocks = new List<DocBlock>();
        int i = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            i = 1;
            while (i < lines.Length && lines[i].Trim() != "---")
            {
                i++;
            }

            i++;
        }

        var paragraph = new List<string>();
        void EndParagraph()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new DocParagraph(string.Join(" ", paragraph.Select(p => p.Trim()))));
                paragraph.Clear();
            }
        }

        while (i < lines.Length)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                EndParagraph();
                string language = trimmed[3..].Trim();
                var code = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                {
                    code.Append(lines[i]).Append('\n');
                    i++;
                }

                i++;
                blocks.Add(new DocCode(language, code.ToString().TrimEnd('\n')));
                continue;
            }

            if (trimmed.Length == 0 || IsSiteMarkup(trimmed))
            {
                EndParagraph();
                i++;
                continue;
            }

            if (HeadingLine().Match(trimmed) is { Success: true } heading)
            {
                EndParagraph();
                string text = heading.Groups[2].Value.Trim();
                blocks.Add(new DocHeading(heading.Groups[1].Value.Length, Plain(text), Anchor(text)));
                i++;
                continue;
            }

            if (trimmed.StartsWith('|'))
            {
                EndParagraph();
                var rows = new List<IReadOnlyList<string>>();
                while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                {
                    var cells = Cells(lines[i].Trim());
                    if (!cells.All(c => SeparatorCell().IsMatch(c)))
                    {
                        rows.Add(cells);
                    }

                    i++;
                }

                if (rows.Count > 0)
                {
                    blocks.Add(new DocTable(rows[0], rows.Skip(1).ToList()));
                }

                continue;
            }

            if (ListItem().Match(line) is { Success: true } first)
            {
                EndParagraph();
                bool numbered = char.IsDigit(first.Groups[2].Value[0]);
                var items = new List<string>();
                while (i < lines.Length)
                {
                    if (ListItem().Match(lines[i]) is { Success: true } item && item.Groups[1].Value.Length <= first.Groups[1].Value.Length)
                    {
                        items.Add(item.Groups[3].Value.Trim());
                    }
                    else if (lines[i].Trim().Length > 0 && items.Count > 0 && (lines[i].StartsWith("  ", StringComparison.Ordinal) || ListItem().IsMatch(lines[i])))
                    {
                        // A wrapped or nested line belongs to the item above it.
                        string nested = ListItem().Match(lines[i]) is { Success: true } inner ? "· " + inner.Groups[3].Value.Trim() : lines[i].Trim();
                        items[^1] += (ListItem().IsMatch(lines[i]) ? "\n" : " ") + nested;
                    }
                    else
                    {
                        break;
                    }

                    i++;
                }

                blocks.Add(new DocList(numbered, items));
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                EndParagraph();
                var quote = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith('>'))
                {
                    quote.Add(lines[i].Trim()[1..].Trim());
                    i++;
                }

                blocks.Add(new DocQuote(string.Join(" ", quote)));
                continue;
            }

            paragraph.Add(line);
            i++;
        }

        EndParagraph();
        string title = blocks.OfType<DocHeading>().FirstOrDefault()?.Text ?? "";
        return (title, blocks);
    }

    /// <summary>The anchor a heading gets on the docs site: lower case, words joined by -, punctuation left out.</summary>
    public static string Anchor(string heading)
    {
        var text = new StringBuilder();
        foreach (char c in Plain(heading).ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '_' or '-')
            {
                text.Append(c);
            }
            else if (c == ' ')
            {
                text.Append('-');
            }
        }

        return text.ToString();
    }

    /// <summary>Splits inline Markdown into plain text, `code`, **bold**, *italic* and [links](target).</summary>
    public static List<DocInline> Inlines(string text)
    {
        var result = new List<DocInline>();
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length > 0)
            {
                result.Add(new DocInline(plain.ToString(), DocInlineKind.Plain));
                plain.Clear();
            }
        }

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && "\\`*_[]()#|<>".Contains(text[i + 1], StringComparison.Ordinal))
            {
                plain.Append(text[i + 1]);
                i += 2;
            }
            else if (c == '`' && text.IndexOf('`', i + 1) is int end and > 0)
            {
                Flush();
                result.Add(new DocInline(text[(i + 1)..end], DocInlineKind.Code));
                i = end + 1;
            }
            else if (c == '*' && i + 1 < text.Length && text[i + 1] == '*' && text.IndexOf("**", i + 2, StringComparison.Ordinal) is int boldEnd and > 0)
            {
                Flush();
                result.Add(new DocInline(Plain(text[(i + 2)..boldEnd]), DocInlineKind.Bold));
                i = boldEnd + 2;
            }
            else if (c is '*' or '_' && i + 1 < text.Length && text[i + 1] != ' ' && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                && text.IndexOf(c, i + 1) is int italicEnd and > 0 && (italicEnd + 1 >= text.Length || !char.IsLetterOrDigit(text[italicEnd + 1])))
            {
                Flush();
                result.Add(new DocInline(text[(i + 1)..italicEnd], DocInlineKind.Italic));
                i = italicEnd + 1;
            }
            else if (c == '[' && LinkAt().Match(text, i) is { Success: true, Index: var at } link && at == i)
            {
                Flush();
                result.Add(new DocInline(Plain(link.Groups[1].Value), DocInlineKind.Link, link.Groups[2].Value));
                i += link.Length;
            }
            else
            {
                plain.Append(c);
                i++;
            }
        }

        Flush();
        return result;
    }

    /// <summary>Inline Markdown as plain text, for titles, search and anchors.</summary>
    public static string Plain(string text) => string.Concat(Inlines(text).Select(i => i.Text));

    private static bool IsSiteMarkup(string line)
        => line.StartsWith("{:", StringComparison.Ordinal) || line == "1. TOC" || (line.StartsWith("<!--", StringComparison.Ordinal) && line.EndsWith("-->", StringComparison.Ordinal));

    private static List<string> Cells(string row)
    {
        string inner = row.Trim().Trim('|');
        var cells = new List<string>();
        var cell = new StringBuilder();
        bool code = false;
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (c == '\\' && i + 1 < inner.Length && inner[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (c == '`')
            {
                code = !code;
                cell.Append(c);
            }
            else if (c == '|' && !code)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString().Trim());
        return cells;
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^:?-{3,}:?$")]
    private static partial Regex SeparatorCell();

    [GeneratedRegex(@"^(\s*)([-*+]|\d+\.)\s+(.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex LinkAt();
}
