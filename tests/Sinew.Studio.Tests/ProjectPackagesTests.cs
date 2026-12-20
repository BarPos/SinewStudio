using Sinew.Studio.Projects;
using Sinew.Studio.Views;

namespace Sinew.Studio.Tests;

public sealed class ProjectPackagesTests
{
    [Fact]
    public void Reads_sinew_packages_json()
    {
        const string json = """
            {"packages":[
              {"name":"money-tools","module":"money_tools","source":"registry","range":"^1.0","path":null,"kind":"package","locked":"1.0.0","newest":"1.2.0","latest":"2.0.0","canUpgrade":true,"description":"Money helpers","approved":false,"problem":null},
              {"name":"duckdb","module":"duckdb","source":"registry","range":"^0.1","path":null,"kind":"plugin","locked":null,"newest":null,"latest":null,"canUpgrade":false,"description":"","approved":false,"problem":"offline"}
            ]}
            """;
        var packages = ProjectPackages.ParsePackages(json);
        Assert.NotNull(packages);
        Assert.Equal(2, packages.Count);
        var money = packages[0];
        Assert.Equal("money_tools", money.Module);
        Assert.Equal("1.0.0", money.Locked);
        Assert.True(money.CanUpgrade);
        Assert.Equal("1.0.0 → 1.2.0", PackagesView.Versions(money));
        var duckdb = packages[1];
        Assert.True(duckdb.IsPlugin);
        Assert.Equal("offline", duckdb.Problem);
        Assert.Equal("not installed", PackagesView.Versions(duckdb));
    }

    [Fact]
    public void Reads_sinew_search_json_and_rejects_other_output()
    {
        var found = ProjectPackages.ParseSearch("""{"registry":"https://example.invalid","packages":[{"name":"dates","module":"dates","kind":"package","description":"Calendar functions","licence":"MIT","latest":"0.3.0","versions":["0.3.0","0.2.0"]}]}""");
        var dates = Assert.Single(found!);
        Assert.Equal("0.3.0", dates.Latest);
        Assert.Equal(["0.3.0", "0.2.0"], dates.Versions);
        Assert.Null(ProjectPackages.ParseSearch("error: unknown command 'search'"));
    }

    [Fact]
    public void Reads_the_plugin_question_sinew_asks_without_a_terminal()
    {
        const string output = """
            duckdb 0.1.0 is a plugin: it runs its own program on this computer.
              from https://example.invalid/duckdb-0.1.0.zip
              Read DuckDB databases with read sql
              not allowed: there is no terminal to confirm; pass --yes to allow it (for example in CI)
            error: duckdb 0.1.0 is a plugin and runs native code; it was not installed
            """;
        var question = ProjectPackages.ParsePluginQuestion(output);
        Assert.NotNull(question);
        Assert.Equal("duckdb", question.Name);
        Assert.Equal("0.1.0", question.Version);
        Assert.Equal("https://example.invalid/duckdb-0.1.0.zip", question.From);
        Assert.Equal("Read DuckDB databases with read sql", question.Description);
        Assert.Null(ProjectPackages.ParsePluginQuestion("+ money-tools 1.0.0"));
    }

    [Theory]
    [InlineData("BarPos/SinewCustomPackage", true)]
    [InlineData("owner/repo@^1.2", true)]
    [InlineData("money-tools", false)]
    [InlineData("money-tools@^1.0", false)]
    [InlineData("a/b/c", false)]
    public void Tells_GitHub_repositories_from_registry_names(string text, bool github)
        => Assert.Equal(github, ProjectPackages.IsGitHub(text));
}
