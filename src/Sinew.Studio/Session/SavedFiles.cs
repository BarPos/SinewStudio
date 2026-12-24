namespace Sinew.Studio.Session;

/// <summary>Finds the files a run saved, from the notes Sinew prints: <c>note: saved out/report.pdf (report "Q1")</c>.</summary>
internal static class SavedFiles
{
    private const string Note = "note: saved ";

    /// <summary>The full paths of the files saved, in order, each once; only those that are there.</summary>
    /// <param name="output">What the run printed.</param>
    /// <param name="folder">The folder relative paths start from.</param>
    public static IReadOnlyList<string> In(string output, string folder)
    {
        var found = new List<string>();
        foreach (string line in output.Split('\n'))
        {
            if (!line.StartsWith(Note, StringComparison.Ordinal))
            {
                continue;
            }

            // The path may be followed by what was saved, in brackets; a path can hold brackets too.
            string path = line[Note.Length..].TrimEnd();
            while (true)
            {
                if (Existing(path, folder) is { } full)
                {
                    found.Remove(full);
                    found.Add(full);
                    break;
                }

                int bracket = path.LastIndexOf(" (", StringComparison.Ordinal);
                if (bracket <= 0)
                {
                    break;
                }

                path = path[..bracket];
            }
        }

        return found;
    }

    private static string? Existing(string path, string folder)
    {
        try
        {
            string full = Path.GetFullPath(path, folder);
            return File.Exists(full) ? full : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
