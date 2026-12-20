using Sinew.Studio.Session;

namespace Sinew.Studio.Tests;

public sealed class LiveHostTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("studio-live-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Describes_what_a_watch_line_watches()
    {
        const string program = """
            watch "logs/*.csv" as logs   # read again when they change
            watch sql clinic "select a as b from visits" as visits every 5 min
            watch read csv "x.txt" with { sep: ";" } as x
            print("watch nothing as this")
            """;
        Assert.Equal("\"logs/*.csv\"", LiveHost.DescribeSource(program, "logs"));
        Assert.Equal("sql clinic \"select a as b from visits\" every 5 min", LiveHost.DescribeSource(program, "visits"));
        Assert.Equal("read csv \"x.txt\" with { sep: \";\" }", LiveHost.DescribeSource(program, "x"));
        Assert.Equal("", LiveHost.DescribeSource(program, "this"));
    }

    [Fact]
    public async Task Redraws_when_a_watched_file_changes_and_waits_while_paused()
    {
        string data = Path.Combine(_dir, "sales.csv");
        File.WriteAllText(data, "region,amount\nnorth,10\nsouth,5\n");
        string script = Path.Combine(_dir, "dash.snw");
        File.WriteAllText(script, """
            watch "sales.csv" as sales
            started = len(sales)
            live rows = len(sales)
            print("rows now: {rows}")
            print("rows at the start: {started}")
            """);

        // A long tick, so only the test's own checks run.
        using var host = await LiveHost.StartAsync(script, tick: TimeSpan.FromHours(1));
        var state = host.State;
        Assert.Null(state.Error);
        Assert.True(host.HasSources);
        Assert.Equal("sales", Assert.Single(state.Sources).Name);
        Assert.Equal("\"sales.csv\"", state.Sources[0].What);
        Assert.Null(state.Sources[0].ChangedAt);
        Assert.Contains("rows now: 2", Text(state));

        File.WriteAllText(data, "region,amount\nnorth,10\nsouth,5\neast,7\n");
        File.SetLastWriteTimeUtc(data, DateTime.UtcNow.AddMinutes(1));
        var updated = await SettleAsync(host);
        Assert.NotNull(updated);
        Assert.Contains("rows now: 3", Text(updated));
        Assert.Contains("rows at the start: 2", Text(updated));
        Assert.Equal(["sales"], updated.LastChanged);
        Assert.NotNull(updated.Sources[0].ChangedAt);
        Assert.Equal(1, updated.Updates);

        // While paused the window's loop skips its checks; Refresh still reads everything.
        host.SetPaused(true);
        Assert.True(host.State.Paused);
        var refreshed = await host.RefreshAsync();
        Assert.Contains("rows now: 3", Text(refreshed));
        Assert.Equal(2, refreshed.Updates);
    }

    [Fact]
    public async Task Shows_errors_in_place_and_keeps_going()
    {
        string data = Path.Combine(_dir, "sales.csv");
        File.WriteAllText(data, "region,amount\nnorth,1\n");
        string script = Path.Combine(_dir, "check.snw");
        File.WriteAllText(script, """
            watch "sales.csv" as sales
            expect sales.amount < 6
            print("after the check")
            """);
        using var host = await LiveHost.StartAsync(script, tick: TimeSpan.FromHours(1));
        Assert.Equal(0, host.State.Errors);

        File.WriteAllText(data, "region,amount\nnorth,1\nsouth,50\n");
        File.SetLastWriteTimeUtc(data, DateTime.UtcNow.AddMinutes(1));
        var updated = await SettleAsync(host);
        Assert.NotNull(updated);
        Assert.Equal(1, updated.Errors);
        Assert.Contains(updated.Blocks, b => b.Error?.Contains("expect failed", StringComparison.Ordinal) == true);
        Assert.Contains("after the check", Text(updated));
    }

    [Fact]
    public async Task A_program_that_watches_nothing_runs_once()
    {
        string script = Path.Combine(_dir, "plain.snw");
        File.WriteAllText(script, "print(\"hello\")\n");
        using var host = await LiveHost.StartAsync(script);
        Assert.False(host.HasSources);
        Assert.Empty(host.State.Sources);
        Assert.Contains("hello", Text(host.State));
        Assert.Null(host.PollNow());
    }

    private static string Text(LiveState state) => string.Concat(state.Blocks.Select(b => b.Error ?? b.Text));

    // A file is read once it looked the same at two checks, and refreshes are at least a second apart.
    private static async Task<LiveState?> SettleAsync(LiveHost host)
    {
        for (int i = 0; i < 20; i++)
        {
            if (host.PollNow() is { } state)
            {
                return state;
            }

            await Task.Delay(250);
        }

        return null;
    }
}
