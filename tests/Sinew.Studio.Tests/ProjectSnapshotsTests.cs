using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class ProjectSnapshotsTests
{
    [Fact]
    public void Reads_the_json_of_sinew_snapshots()
    {
        const string json = """
            {
              "folder": "/work/reports/.sinew/snapshots",
              "snapshots": [
                { "directory": "/work/reports/.sinew/snapshots/20261220-090000-report", "name": "20261220-090000-report", "script": "src/report.snw",
                  "takenAt": "2026-12-20T09:00:00.0000000+00:00", "arguments": [ "--month", "12" ], "files": [ "data.csv", "rates.csv" ],
                  "queries": 1, "pipedInputs": 0, "bytes": 12800 },
                { "directory": "/work/reports/.sinew/snapshots/20261219-090000-report", "name": "20261219-090000-report", "script": "src/report.snw",
                  "takenAt": "2026-12-19T09:00:00.0000000+00:00", "arguments": [], "files": [ "data.csv" ], "queries": 0, "pipedInputs": 1, "bytes": 900 }
              ]
            }
            """;
        var list = ProjectSnapshots.Parse(json);

        Assert.NotNull(list);
        Assert.Equal(2, list.Count);
        Assert.Equal("src/report.snw", list[0].Script);
        Assert.Equal(["--month", "12"], list[0].Arguments);
        Assert.Equal(new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc), list[0].TakenAt.ToUniversalTime());
        Assert.Equal("2 files, 1 query, 12.5 KB", list[0].Inputs);
        Assert.Equal("1 file, piped input, 900 B", list[1].Inputs);
    }

    [Fact]
    public void Text_that_is_not_the_list_gives_null()
    {
        Assert.Null(ProjectSnapshots.Parse("sinew: unknown command 'snapshots'"));
        Assert.Null(ProjectSnapshots.Parse("{ \"folder\": \"x\" }"));
        Assert.Empty(ProjectSnapshots.Parse("{ \"snapshots\": [] }")!);
    }

    [Fact]
    public void Compares_lines_removed_first_then_added()
    {
        var lines = LineDiff.Compare(["total", "30", "2 rows", "end"], ["total", "40", "3 rows", "end"]);
        Assert.Equal(
            "  total\n- 30\n- 2 rows\n+ 40\n+ 3 rows\n  end\n",
            LineDiff.Format(lines).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Same_output_has_no_changes_and_inserts_keep_their_place()
    {
        Assert.All(LineDiff.Compare(["a", "b"], ["a", "b"]), l => Assert.Equal(' ', l.Kind));
        var lines = LineDiff.Compare(["a", "c"], ["a", "b", "c"]);
        Assert.Equal([' ', '+', ' '], lines.Select(l => l.Kind));
        Assert.Equal(['-', '-'], LineDiff.Compare(["x", "y"], []).Select(l => l.Kind));
    }
}
