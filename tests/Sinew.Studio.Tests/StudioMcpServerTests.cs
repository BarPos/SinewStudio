using System.Net.Sockets;
using System.Text.Json.Nodes;
using Sinew.Studio.Agents;
using Sinew.Studio.Session;

namespace Sinew.Studio.Tests;

public sealed class StudioMcpServerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"sinew-studio-mcp-{Guid.NewGuid():N}");
    private readonly SessionHost _session;

    public StudioMcpServerTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "sales.csv"), "region,amount\nNorth,10\nSouth,20\n");
        _session = new SessionHost(_folder);
    }

    public void Dispose()
    {
        _session.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class Tools(SessionHost session) : IStudioTools
    {
        public List<string> Ran { get; } = [];

        public SessionHost Session => session;

        public Task<RunOutcome> RunInConsoleAsync(string code)
        {
            Ran.Add(code);
            return session.RunAsync(code);
        }

        public string EditorText { get; set; } = "x = 1\ny = x + 1\n";

        public Task<StudioEditorState> GetEditorAsync() => Task.FromResult(new StudioEditorState(null, "untitled.snw", EditorText, false, true, 2, 1, ""));

        public Task<string?> SetEditorTextAsync(string text)
        {
            EditorText = text;
            return Task.FromResult<string?>(null);
        }

        public async Task<StudioWindowState> GetWindowStateAsync()
            => new(await GetEditorAsync(), null, "> a = 2\n2\n", [new StudioProblem(2, 5, true, "unknown name 'x'")], [1, 2, 3], 1, "Ready");
    }

    private static async Task<JsonNode?> CallAsync(StudioMcpServer server, string tool, JsonObject arguments)
    {
        var answer = await server.AnswerAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        });
        return answer!["result"];
    }

    [Fact]
    public async Task Tools_work_on_the_console_session()
    {
        var tools = new Tools(_session);
        await using var server = new StudioMcpServer(tools);

        var ran = await CallAsync(server, "studio_run", new JsonObject { ["code"] = "sales = read csv \"sales.csv\"\nsales | count" });
        Assert.False(ran!["isError"]!.GetValue<bool>());
        Assert.EndsWith("2", ran["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(["sales = read csv \"sales.csv\"\nsales | count"], tools.Ran);

        string names = (await CallAsync(server, "studio_names", []))!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("sales: table, columns region text, amount number", names, StringComparison.Ordinal);

        string rows = (await CallAsync(server, "studio_table", new JsonObject { ["name"] = "sales", ["rows"] = 1 }))!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Equal("region | amount\nNorth | 10\n(1 of 2 rows)", rows);

        var check = await CallAsync(server, "studio_check", new JsonObject { ["code"] = "sum(sales.amount) + nope" });
        Assert.True(check!["isError"]!.GetValue<bool>());
        Assert.Contains("nope", check["content"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_socket_needs_the_token()
    {
        await using var server = new StudioMcpServer(new Tools(_session));
        string ping = "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}\n";

        using (var wrong = new TcpClient())
        {
            await wrong.ConnectAsync(System.Net.IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
            using var stream = wrong.GetStream();
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("not-the-token\n" + ping), TestContext.Current.CancellationToken);
            using var reader = new StreamReader(stream);
            Assert.Null(await reader.ReadLineAsync(TestContext.Current.CancellationToken));
        }

        using var right = new TcpClient();
        await right.ConnectAsync(System.Net.IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        using var good = right.GetStream();
        await good.WriteAsync(System.Text.Encoding.ASCII.GetBytes(server.Token + "\n" + ping), TestContext.Current.CancellationToken);
        using var answers = new StreamReader(good);
        Assert.Equal("""{"jsonrpc":"2.0","id":7,"result":{}}""", await answers.ReadLineAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_agent_reads_and_edits_the_open_file_in_the_editor()
    {
        var tools = new Tools(_session);
        await using var server = new StudioMcpServer(tools);

        var read = await CallAsync(server, "studio_read_file", new JsonObject());
        string text = read!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("never saved", text, StringComparison.Ordinal);
        Assert.Contains("   2\ty = x + 1", text, StringComparison.Ordinal);

        var edited = await CallAsync(server, "studio_edit_file", new JsonObject { ["old_text"] = "x + 1", ["new_text"] = "x + 2" });
        Assert.False(edited!["isError"]!.GetValue<bool>());
        Assert.Equal("x = 1\ny = x + 2\n", tools.EditorText);

        var missing = await CallAsync(server, "studio_edit_file", new JsonObject { ["old_text"] = "nope", ["new_text"] = "" });
        Assert.True(missing!["isError"]!.GetValue<bool>());

        await CallAsync(server, "studio_write_file", new JsonObject { ["text"] = "z = 3\n" });
        Assert.Equal("z = 3\n", tools.EditorText);
    }

    [Fact]
    public async Task The_agent_sees_the_console_problems_and_chart()
    {
        await using var server = new StudioMcpServer(new Tools(_session));

        var state = await CallAsync(server, "studio_state", new JsonObject());
        string text = state!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("line 2, column 5: error: unknown name 'x'", text, StringComparison.Ordinal);
        Assert.Contains("> a = 2", text, StringComparison.Ordinal);
        Assert.Equal("image", state["content"]![1]!["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("a b a", "a", "c", false, null)]
    [InlineData("a b a", "a", "c", true, "c b c")]
    [InlineData("a b", "b", "c", false, "a c")]
    public void Text_edits_replace_exact_text(string text, string old, string replacement, bool all, string? expected)
    {
        string? problem = TextEdits.Replace(text, old, replacement, all, out string result);
        if (expected is null)
        {
            Assert.NotNull(problem);
            Assert.Equal(text, result);
        }
        else
        {
            Assert.Null(problem);
            Assert.Equal(expected, result);
        }
    }
}
