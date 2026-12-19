using System.Text;

namespace Sinew.Studio.Completion;

/// <summary>What the editor asks for: the text around the cursor and the names bound in the session.</summary>
internal sealed record CompletionRequest(string FileName, string Prefix, string Suffix, string Names);

/// <summary>The prompt every source gets, and the cleaning of what comes back.</summary>
internal static class CompletionPrompt
{
    public const int MaxPrefix = 6000;
    public const int MaxSuffix = 2000;

    public const string System = """
        You complete code in Sinew, a small language for data analysis: tables are read with `read csv "file"`, piped with |
        into verbs such as where, select, group by, summarize, sort, and charted with chart(table, x: col, y: col) + line(),
        bars() or points(); `show` prints a value. Reply with only the text to insert at <CURSOR>: no explanation, no code
        fences, nothing that is already before or after the cursor. Keep it short: finish the line, or a few lines at most.
        If nothing useful fits, reply with nothing.
        """;

    public static string User(CompletionRequest request)
    {
        var text = new StringBuilder();
        text.Append("File: ").Append(request.FileName).Append('\n');
        if (request.Names.Length > 0)
        {
            text.Append("Names bound in the session:\n").Append(request.Names).Append('\n');
        }

        text.Append("\n<CODE>\n").Append(Tail(request.Prefix, MaxPrefix)).Append("<CURSOR>").Append(Head(request.Suffix, MaxSuffix)).Append("\n</CODE>");
        return text.ToString();
    }

    /// <summary>The prompt as one text, for sources without a system prompt (the agent).</summary>
    public static string Single(CompletionRequest request) => System + "\nDo not use any tools.\n\n" + User(request);

    /// <summary>
    /// Takes what a model replied and keeps only what to insert: no code fences or tags, and no repeat of the text
    /// already after the cursor.
    /// </summary>
    public static string Clean(string reply, string prefix, string suffix)
    {
        string text = reply.Replace("\r\n", "\n", StringComparison.Ordinal);
        int fence = text.IndexOf("```", StringComparison.Ordinal);
        if (fence >= 0)
        {
            int lineEnd = text.IndexOf('\n', fence);
            int close = lineEnd < 0 ? -1 : text.IndexOf("```", lineEnd, StringComparison.Ordinal);
            text = lineEnd < 0 ? "" : close < 0 ? text[(lineEnd + 1)..] : text[(lineEnd + 1)..close];
        }

        text = text.Replace("<CURSOR>", "", StringComparison.Ordinal).Replace("</CODE>", "", StringComparison.Ordinal).Replace("<CODE>", "", StringComparison.Ordinal);
        text = text.TrimEnd();

        // A model that repeats the start of the current line: drop the repeated part.
        int lineStart = prefix.LastIndexOf('\n') + 1;
        string currentLine = prefix[lineStart..];
        if (currentLine.Trim().Length > 0 && text.StartsWith(currentLine, StringComparison.Ordinal))
        {
            text = text[currentLine.Length..];
        }

        // Nothing that the text after the cursor already says.
        string after = suffix.TrimStart();
        if (after.Length > 0)
        {
            int nextLineEnd = after.IndexOf('\n');
            string nextLine = (nextLineEnd < 0 ? after : after[..nextLineEnd]).TrimEnd();
            if (nextLine.Length > 0 && text.EndsWith(nextLine, StringComparison.Ordinal))
            {
                text = text[..^nextLine.Length].TrimEnd();
            }
        }

        return text.Trim().Length == 0 ? "" : text;
    }

    private static string Tail(string text, int max) => text.Length <= max ? text : text[^max..];

    private static string Head(string text, int max) => text.Length <= max ? text : text[..max];
}
