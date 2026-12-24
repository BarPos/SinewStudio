using Sinew.Studio.Session;

namespace Sinew.Studio.Tests;

public sealed class SavedFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("sinew-studio-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Make(string name)
    {
        string path = Path.GetFullPath(Path.Combine(_folder, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void Finds_the_files_the_notes_name_once_each()
    {
        string pdf = Make("out/r.pdf");
        string chart = Make("out/dir a/x (1).png");
        const string output = "note: sales.csv: 5 rows\nnote: saved out/r.pdf\nnote: saved out/dir a/x (1).png (640 × 400)\nnote: saved out/gone.csv (5 rows)\nnote: saved out/r.pdf\n";

        Assert.Equal([chart, pdf], SavedFiles.In(output, _folder));
    }

    [Fact]
    public async Task A_run_reports_what_it_saved()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "t.csv"), "a,b\n1,2\n2,4\n", TestContext.Current.CancellationToken);
        using var session = new SessionHost(_folder);

        var outcome = await session.RunAsync("t = read csv \"t.csv\"\nchart(t, x: a, y: b) + line() | save \"out/c.svg\"", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal([Path.GetFullPath(Path.Combine(_folder, "out", "c.svg"))], outcome.Saved);
    }

    [Fact]
    public async Task A_report_with_a_chart_shows_no_picture_codes_as_text()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "t.csv"), "a,b\n1,2\n2,4\n", TestContext.Current.CancellationToken);
        using var session = new SessionHost(_folder);

        var outcome = await session.RunAsync("t = read csv \"t.csv\"\nreport \"R\" do\n  show chart(t, x: a, y: b) + line()\nend", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Contains(SessionHost.ChartLine, outcome.Display);
        Assert.DoesNotContain('\u001b', outcome.StyledDisplay!);
        Assert.False(outcome.IsPluginValue);
    }
}
