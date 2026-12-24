using Sinew.Studio.Projects;

namespace Sinew.Studio.Help;

/// <summary>The pages packages bring with them: the README of each installed package, for the Help pane.</summary>
internal static class PackagePages
{
    /// <summary>What a page's name starts with, so that a package never hides a page of the reference.</summary>
    public const string Prefix = "package:";

    /// <summary>Reads the README of every package that is installed; packages without one are left out.</summary>
    public static IReadOnlyList<DocPage> Read(string project, IEnumerable<PackageEntry> packages)
    {
        var pages = new List<DocPage>();
        foreach (var package in packages)
        {
            if (Find(project, package) is not { } file)
            {
                continue;
            }

            try
            {
                var (_, blocks) = MarkdownDoc.Parse(File.ReadAllText(file));
                pages.Add(new DocPage(Prefix + package.Name, $"{package.Name} (package)", blocks));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A package being installed or removed right now: its page comes with the next change.
            }
        }

        return pages;
    }

    private static string? Find(string project, PackageEntry package)
    {
        if (package.Path is { } path)
        {
            string own = Path.Combine(Path.GetFullPath(path, project), "README.md");
            return File.Exists(own) ? own : null;
        }

        if (package.Locked is not { } version)
        {
            return null;
        }

        // A project in a solution may keep its packages in the solution's folder.
        for (string? folder = project; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            string installed = Path.Combine(folder, ".sinew", "packages", package.Name, version, "README.md");
            if (File.Exists(installed))
            {
                return installed;
            }
        }

        return null;
    }
}
