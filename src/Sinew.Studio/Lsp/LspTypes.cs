namespace Sinew.Studio.Lsp;

/// <summary>A position as LSP counts it: 0-based line and UTF-16 column.</summary>
internal readonly record struct LspPosition(int Line, int Character);

internal readonly record struct LspRange(LspPosition Start, LspPosition End);

internal enum LspSeverity
{
    Error = 1,
    Warning = 2,
    Information = 3,
    Hint = 4,
}

internal sealed record LspDiagnostic(LspRange Range, LspSeverity Severity, string Message);

internal sealed record LspCompletion(string Label, int Kind, string? Detail, string SortText);

internal sealed record LspTextEdit(LspRange Range, string NewText);

/// <summary>Converts between text offsets and LSP positions.</summary>
internal static class TextPositions
{
    public static int OffsetOf(string text, LspPosition position)
    {
        int line = 0;
        int index = 0;
        while (line < position.Line)
        {
            int next = text.IndexOf('\n', index);
            if (next < 0)
            {
                return text.Length;
            }

            index = next + 1;
            line++;
        }

        int end = text.IndexOf('\n', index);
        if (end < 0)
        {
            end = text.Length;
        }
        else if (end > index && text[end - 1] == '\r')
        {
            end--;
        }

        return Math.Min(index + position.Character, end);
    }

    public static LspPosition PositionOf(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int line = 0;
        int lineStart = 0;
        for (int i = 0; i < offset; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new LspPosition(line, offset - lineStart);
    }
}
