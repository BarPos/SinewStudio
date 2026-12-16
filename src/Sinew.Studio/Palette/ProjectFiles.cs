namespace Sinew.Studio.Palette;

/// <summary>The files of a project folder, for Go to file: build output, version control and Sinew's own folders left out.</summary>
internal static class ProjectFiles
{
    public static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { ".git", ".sinew", "bin", "obj", "node_modules", ".vs", ".idea", ".vscode" };

    public const int Limit = 5000;

    /// <summary>Paths relative to <paramref name="root"/>, with forward slashes, Sinew files first, then by path.</summary>
    public static IReadOnlyList<string> List(string root)
    {
        var found = new List<string>();
        var folders = new Stack<string>();
        folders.Push(root);
        while (folders.Count > 0 && found.Count < Limit)
        {
            string folder = folders.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder))
                {
                    found.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
                    if (found.Count >= Limit)
                    {
                        break;
                    }
                }

                foreach (string child in Directory.EnumerateDirectories(folder))
                {
                    if (!Skipped.Contains(Path.GetFileName(child)))
                    {
                        folders.Push(child);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read is left out.
            }
        }

        return found
            .OrderBy(path => IsSinew(path) ? 0 : 1)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsSinew(string path)
        => path.EndsWith(".snw", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".snwnb", StringComparison.OrdinalIgnoreCase);
}
