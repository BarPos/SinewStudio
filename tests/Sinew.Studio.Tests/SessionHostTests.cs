using Sinew.Studio.Session;

namespace Sinew.Studio.Tests;

public sealed class SessionHostTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"sinew-studio-tests-{Guid.NewGuid():N}");

    public SessionHostTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Runs_code_and_returns_its_value()
    {
        using var session = new SessionHost(_folder);

        RunOutcome outcome = await session.RunAsync("0.1 + 0.2 == 0.3", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success);
        Assert.Equal("true", outcome.Display?.Trim());
        Assert.Null(outcome.Png);
    }

    [Fact]
    public async Task Keeps_bindings_between_runs_and_allows_rebinding()
    {
        using var session = new SessionHost(_folder);
        var token = TestContext.Current.CancellationToken;

        await session.RunAsync("price = 12.50", cancellationToken: token);
        await session.RunAsync("price = 10", cancellationToken: token);
        RunOutcome outcome = await session.RunAsync("price * 3", cancellationToken: token);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal("30", outcome.Display?.Trim());
    }

    [Fact]
    public async Task Reports_errors_with_their_message()
    {
        using var session = new SessionHost(_folder);

        RunOutcome outcome = await session.RunAsync("\"a\" + 1", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(outcome.Success);
        Assert.False(string.IsNullOrWhiteSpace(outcome.Error));
    }

    [Fact]
    public async Task Draws_charts_as_png_and_html()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "points.csv"), "a,b\n1,2\n2,4\n3,3\n", TestContext.Current.CancellationToken);
        using var session = new SessionHost(_folder);

        RunOutcome outcome = await session.RunAsync("chart(read csv \"points.csv\", x: a, y: b) + line()", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.Error);
        Assert.NotNull(outcome.Png);
        Assert.Equal("PNG", System.Text.Encoding.ASCII.GetString(outcome.Png, 1, 3));
        Assert.Contains("<svg", outcome.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Charts_that_show_draws_come_out_as_pictures()
    {
        File.WriteAllText(Path.Combine(_folder, "sales.csv"), "month,total\n1,10\n2,20\n3,15\n");
        using var session = new SessionHost(_folder);
        var shown = new List<byte[]>();
        var streamed = new System.Text.StringBuilder();
        session.PictureShown += shown.Add;
        session.OutputWritten += text => streamed.Append(text);

        RunOutcome outcome = await session.RunAsync(
            "sales = read csv \"sales.csv\"\nshow chart(sales, x: month, y: total) + line()\nshow \"between\"\nshow chart(sales, x: month, y: total) + points()\n1 + 1",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal(2, outcome.Pictures.Count);
        Assert.Equal(2, shown.Count);
        Assert.All(outcome.Pictures, png => Assert.Equal(0x89, png[0]));
        Assert.DoesNotContain('\u001b', outcome.Output);
        Assert.Equal(2, outcome.Output.Split(SessionHost.ChartLine).Length - 1);
        Assert.Contains("between", outcome.Output);
        Assert.Equal(outcome.Output, streamed.ToString());
        Assert.Equal("2", outcome.Display?.Trim());
    }

    [Fact]
    public void Pictures_split_across_writes_are_held_until_they_end()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        string data = Convert.ToBase64String(png);
        string picture = $"\u001b_Ga=T,f=100,m=1;{data[..4]}\u001b\\\u001b_Gm=0;{data[4..]}\u001b\\";
        var found = new List<byte[]>();

        string first = KittyPictures.Extract("before " + picture[..10], found, out int held);
        Assert.Equal("before ", first);
        Assert.Equal(10, held);
        Assert.Empty(found);

        string whole = KittyPictures.Extract(picture[..10] + picture[10..] + "\nafter\u001b", found, out held);
        Assert.Equal(SessionHost.ChartLine + "\nafter", whole);
        Assert.Equal(1, held);
        Assert.Equal(png, Assert.Single(found));
    }

    [Fact]
    public async Task Tables_report_their_size()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "points.csv"), "a,b\n1,2\n2,4\n3,3\n", TestContext.Current.CancellationToken);
        using var session = new SessionHost(_folder);

        RunOutcome outcome = await session.RunAsync("read csv \"points.csv\"", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal(3, outcome.Rows);
        Assert.Equal(2, outcome.Columns);
        Assert.Null(outcome.Png);
    }

    [Fact]
    public async Task Passes_printed_text_on_while_the_run_goes()
    {
        using var session = new SessionHost(_folder);
        var streamed = new System.Text.StringBuilder();
        session.OutputWritten += text => { lock (streamed) { streamed.Append(text); } };

        RunOutcome outcome = await session.RunAsync("print(\"one\")\nprint(\"two\")\n3", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success);
        Assert.Equal("one\ntwo", streamed.ToString().Trim().Replace("\r\n", "\n"));
        Assert.Equal(streamed.ToString(), outcome.Output);
        Assert.Equal("3", outcome.Display?.Trim());
    }

    [Fact]
    public async Task Cancelling_stops_the_run_and_keeps_earlier_bindings()
    {
        using var session = new SessionHost(_folder);
        using var cancel = new CancellationTokenSource();
        session.OutputWritten += _ => cancel.Cancel();

        RunOutcome outcome = await session.RunAsync("kept = 1\nprint(\"stop here\")\nskipped = 2", cancellationToken: cancel.Token);

        Assert.True(outcome.Cancelled);
        Assert.Equal(SessionHost.CancelledMessage, outcome.Error);
        RunOutcome after = await session.RunAsync("kept", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("1", after.Display?.Trim());
        Assert.False((await session.RunAsync("skipped", cancellationToken: TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public async Task Lists_bindings_and_reads_tables()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "sales.csv"), "region,amount\nNorth,10.5\nSouth,\n", TestContext.Current.CancellationToken);
        using var session = new SessionHost(_folder);
        await session.RunAsync("sales = read csv \"sales.csv\"\nlabel = \"Q1\"", cancellationToken: TestContext.Current.CancellationToken);

        var bindings = await session.GetBindingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["label", "sales"], bindings.Select(b => b.Name));
        Assert.Equal("table", bindings[1].Type);

        var batch = await session.GetTableAsync("sales", TestContext.Current.CancellationToken);
        Assert.NotNull(batch);
        string[][] rows = Sinew.Studio.Data.ArrowText.Rows(batch, 10);
        Assert.Equal(["North", "10.5"], rows[0]);
        Assert.Equal(["South", ""], rows[1]);
        Assert.Single(Sinew.Studio.Data.ArrowText.Rows(batch, 1));
        Assert.Null(await session.GetTableAsync("label", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reports_come_back_as_html_without_a_picture()
    {
        using var session = new SessionHost(_folder);

        RunOutcome outcome = await session.RunAsync("report \"Q1\" do\n  text \"All paid.\"\nend", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Null(outcome.Png);
        Assert.Contains("All paid.", outcome.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removes_values_clears_them_and_shows_them_whole()
    {
        using var session = new SessionHost(_folder);
        var token = TestContext.Current.CancellationToken;
        await session.RunAsync("a = 1\nb = [1, 2, 3]\nc = \"x\"", cancellationToken: token);

        Assert.Equal("[1, 2, 3]", await session.GetTextAsync("b", token));
        Assert.Equal(["a"], await session.RemoveAsync(["a", "missing"], token));
        Assert.Equal(["b", "c"], (await session.GetBindingsAsync(token)).Select(b => b.Name));
        Assert.False((await session.RunAsync("a", cancellationToken: token)).Success);

        await session.ClearAsync(token);

        Assert.Empty(await session.GetBindingsAsync(token));
        Assert.Null(await session.GetTextAsync("b", token));
    }

    [Fact]
    public async Task Reads_relative_files_from_the_folder_it_is_given_per_run()
    {
        var token = TestContext.Current.CancellationToken;
        string other = Path.Combine(_folder, "other");
        Directory.CreateDirectory(other);
        await File.WriteAllTextAsync(Path.Combine(other, "near.csv"), "a\n1\n2\n", token);
        using var session = new SessionHost(_folder);

        RunOutcome missing = await session.RunAsync("read csv \"near.csv\" | count", cancellationToken: token);
        RunOutcome found = await session.RunAsync("read csv \"near.csv\" | count", cancellationToken: token, baseDirectory: other);

        Assert.False(missing.Success);
        Assert.True(found.Success, found.Error);
        Assert.Equal("2", found.Display?.Trim());
        Assert.Equal(other, session.BaseDirectory);
    }

    [Fact]
    public async Task Moves_to_another_project_with_a_fresh_session()
    {
        var token = TestContext.Current.CancellationToken;
        string project = Path.Combine(_folder, "proj");
        Directory.CreateDirectory(Path.Combine(project, "inner"));
        await File.WriteAllTextAsync(Path.Combine(project, "sinew.toml"), "[project]\nname = \"proj\"\n", token);
        using var session = new SessionHost(_folder);
        await session.RunAsync("kept = 1", cancellationToken: token);

        bool moved = await session.UseProjectAsync(project, token);
        await session.RunAsync("still = 2", cancellationToken: token);
        bool movedAgain = await session.UseProjectAsync(Path.Combine(project, "inner"), token);
        RunOutcome place = await session.RunAsync("project_dir()", cancellationToken: token);
        var names = (await session.GetBindingsAsync(token)).Select(b => b.Name).ToList();

        Assert.True(moved);
        Assert.False(movedAgain);
        Assert.Equal(project, session.ProjectDirectory);
        Assert.True(place.Success, place.Error);
        Assert.Contains("proj", place.Display, StringComparison.Ordinal);
        Assert.DoesNotContain("kept", names);
        Assert.Contains("still", names);
    }

    [Fact]
    public async Task A_report_shown_on_the_way_is_the_runs_page()
    {
        using var session = new SessionHost();
        const string report = "r = report \"Weekly\" do\n  text \"All good\"\nend\n";

        var shown = await session.RunAsync(report + "show r\nx = 1", cancellationToken: TestContext.Current.CancellationToken);
        var own = await session.RunAsync(report + "r", cancellationToken: TestContext.Current.CancellationToken);
        var none = await session.RunAsync("show 1", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(shown.Success, shown.Error);
        Assert.Contains("All good", shown.ShownPage);
        Assert.Null(shown.Html);
        // The value itself is not counted as shown.
        Assert.Contains("All good", own.Html);
        Assert.Null(own.ShownPage);
        Assert.Null(none.ShownPage);
    }
}
