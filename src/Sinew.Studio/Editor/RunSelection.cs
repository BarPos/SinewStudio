namespace Sinew.Studio.Editor;

/// <summary>Picks the code that Run line sends to the console.</summary>
internal static class RunSelection
{
    /// <summary>
    /// The selected text when there is a selection, otherwise the whole line the caret is on.
    /// Returns null when that is only whitespace.
    /// </summary>
    public static string? CodeToRun(string text, int selectionStart, int selectionLength, int caretOffset)
    {
        if (selectionLength > 0)
        {
            string selected = text.Substring(selectionStart, selectionLength);
            return string.IsNullOrWhiteSpace(selected) ? null : selected;
        }

        int offset = Math.Clamp(caretOffset, 0, text.Length);
        int start = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        int end = text.IndexOf('\n', offset);
        if (end < 0)
        {
            end = text.Length;
        }

        string line = text[start..end].TrimEnd('\r');
        return string.IsNullOrWhiteSpace(line) ? null : line;
    }
}
