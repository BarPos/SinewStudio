using Sinew.Studio.Help;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class PackagePagesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("sinew-studio-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static PackageEntry Package(string name, string? locked, string? path = null)
        => new(name, name, path is null ? "registry" : "path", null, path, "plugin", locked, null, null, false, "", true, null);

    private void Write(string file, string text)
    {
        string path = Path.Combine(_folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Reads_the_readme_of_the_installed_version_also_from_the_solution()
    {
        Write(".sinew/packages/tables/0.1.0/README.md", "# tables\n\nOld.\n");
        Write(".sinew/packages/tables/0.2.0/README.md", "# tables\n\nNew.\n");
        Write("shared/README.md", "# shared\n\nOurs.\n");
        string project = Path.Combine(_folder, "sales");
        Directory.CreateDirectory(project);

        var pages = PackagePages.Read(project, [Package("tables", "0.2.0"), Package("charts", "0.1.0"), Package("new", null), Package("shared", null, "../shared")]);

        Assert.Equal(["package:tables", "package:shared"], pages.Select(p => p.Name));
        Assert.Contains(pages[0].Blocks, b => b is DocParagraph { Text: "New." });
    }
}
