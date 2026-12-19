namespace Sinew.Studio.Editor;

/// <summary>Finds the name at a place in the code, for looking it up.</summary>
internal static class Words
{
    /// <summary>The name (letters, digits and _) at or just before <paramref name="offset"/>, or "" when there is none.</summary>
    public static string At(string text, int offset)
    {
        static bool IsName(char c) => char.IsLetterOrDigit(c) || c == '_';
        offset = Math.Clamp(offset, 0, text.Length);
        int start = offset, end = offset;
        if ((start == text.Length || !IsName(text[start])) && start > 0 && IsName(text[start - 1]))
        {
            start--;
            end = start;
        }

        while (start > 0 && IsName(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && IsName(text[end]))
        {
            end++;
        }

        string word = text[start..end];
        return word.Length > 0 && !char.IsDigit(word[0]) ? word : "";
    }
}
