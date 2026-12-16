namespace Sinew.Studio.Palette;

/// <summary>
/// VS Code style fuzzy matching: every character of the query appears in the text in order, case ignored.
/// Matches at the start of words and runs of consecutive characters score higher; shorter texts win ties.
/// </summary>
internal static class Fuzzy
{
    /// <summary>The score of <paramref name="text"/> for <paramref name="query"/>, or null when it does not match.</summary>
    public static int? Score(string query, string text)
    {
        query = query.Trim();
        if (query.Length == 0)
        {
            return 0;
        }

        int score = 0;
        int at = 0;
        int previous = -2;
        foreach (char wanted in query)
        {
            if (wanted == ' ')
            {
                continue;
            }

            int found = -1;
            for (int i = at; i < text.Length; i++)
            {
                if (char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(wanted))
                {
                    found = i;
                    break;
                }
            }

            if (found < 0)
            {
                return null;
            }

            score += 1;
            if (found == previous + 1)
            {
                score += 5;
            }

            if (found == 0 || !char.IsLetterOrDigit(text[found - 1]) || (char.IsUpper(text[found]) && char.IsLower(text[found - 1])))
            {
                score += 8;
            }

            previous = found;
            at = found + 1;
        }

        return score * 100 - text.Length;
    }

    /// <summary>The items that match <paramref name="query"/>, best first; all of them, in order, for an empty query.</summary>
    public static IReadOnlyList<T> Filter<T>(IEnumerable<T> items, string query, Func<T, string> text)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return items.ToList();
        }

        return items
            .Select((item, index) => (item, index, score: Score(query, text(item))))
            .Where(x => x.score is not null)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToList();
    }
}
