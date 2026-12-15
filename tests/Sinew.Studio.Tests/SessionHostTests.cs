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
}
