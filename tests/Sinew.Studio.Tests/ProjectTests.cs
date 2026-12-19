using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class ProjectTests
{
    [Fact]
    public void Reads_the_name_entry_and_tasks_from_sinew_toml()
    {
        var project = SinewProject.Parse("/work/reports", """
            # a project
            [project]
            name    = "reports"   # its name
            version = "1.2.0"
            entry   = 'src/main.snw'

            [dependencies]
            common = { path = "../common" }

            [tasks]
            monthly = "run src/monthly.snw -- --out out/"
            ci      = "check && test"
            "say hi" = "run \"hi there.snw\""
            """);

        Assert.Equal("reports", project.Name);
        Assert.Equal("src/main.snw", project.Entry);
        Assert.False(project.IsSolution);
        Assert.Equal(
            [new ProjectTask("monthly", "run src/monthly.snw -- --out out/"), new ProjectTask("ci", "check && test"), new ProjectTask("say hi", "run \"hi there.snw\"")],
            project.Tasks);
    }

    [Fact]
    public void Reads_a_solution_and_its_members()
    {
        var solution = SinewProject.Parse("/work/sales", """
            [solution]
            name    = "sales-analytics"
            members = ["reports", "common"]

            [settings]
            locale = "pl-PL"
            """);

        Assert.True(solution.IsSolution);
        Assert.Equal("sales-analytics", solution.Name);
        Assert.Equal(["reports", "common"], solution.Members);
        Assert.Empty(solution.Tasks);
    }

    [Fact]
    public void A_folder_with_only_tests_is_a_project_and_an_empty_one_is_not()
    {
        string folder = Directory.CreateTempSubdirectory("studio-project-").FullName;
        try
        {
            Assert.Null(SinewProject.Load(folder));
            Directory.CreateDirectory(Path.Combine(folder, "tests"));
            File.WriteAllText(Path.Combine(folder, "tests", "a.snw"), "print 1\n");
            File.WriteAllText(Path.Combine(folder, "tests", "notes.txt"), "");
            var project = SinewProject.Load(folder);
            Assert.NotNull(project);
            Assert.Equal([Path.Combine(folder, "tests", "a.snw")], TestRun.Find(project.TestsFolder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Reads_what_sinew_test_prints()
    {
        string folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "proj"));
        var results = TestRun.Parse(
            [
                "ok    tests/adds.snw",
                "FAIL  tests/wrong.snw",
                "      expected:",
                "        5",
                "ok    tests/sub/nb.snwnb",
                "",
                "1 of 3 tests failed, 2 passed",
            ],
            folder);

        Assert.Equal(3, results.Count);
        Assert.Equal(new Projects.TestResult(Path.Combine(folder, "tests", "adds.snw"), TestOutcome.Passed, ""), results[0]);
        Assert.Equal(TestOutcome.Failed, results[1].Outcome);
        Assert.Equal(Path.Combine(folder, "tests", "wrong.snw"), results[1].File);
        Assert.Equal("expected:\n  5", results[1].Details);
        Assert.Equal(Path.Combine(folder, "tests", "sub", "nb.snwnb"), results[2].File);
    }
}
