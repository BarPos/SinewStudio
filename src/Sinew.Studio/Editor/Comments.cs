namespace Sinew.Studio.Editor;

/// <summary>Comments lines out with Sinew's <c>#</c>, or back in.</summary>
internal static class Comments
{
    /// <summary>
    /// When every line with text already starts with #, takes it (and one space after it) away; otherwise puts "# "
    /// before each line with text, at the smallest indent, so the code keeps its shape. Empty lines stay empty.
    /// </summary>
    public static IEnumerable<string> Toggle(IReadOnlyList<string> lines)
    {
        var withText = lines.Where(l => l.Trim().Length > 0).ToList();
        if (withText.Count == 0)
        {
            return lines;
        }

        if (withText.All(l => l.TrimStart().StartsWith('#')))
        {
            return lines.Select(l =>
            {
                int hash = l.IndexOf('#', StringComparison.Ordinal);
                if (hash < 0 || l[..hash].Trim().Length > 0)
                {
                    return l;
                }

                int after = hash + 1 < l.Length && l[hash + 1] == ' ' ? hash + 2 : hash + 1;
                return l[..hash] + l[after..];
            });
        }

        int indent = withText.Min(l => l.Length - l.TrimStart().Length);
        return lines.Select(l => l.Trim().Length == 0 ? l : l[..indent] + "# " + l[indent..]);
    }
}
