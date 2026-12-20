using Sinew.Studio.Agents;

namespace Sinew.Studio.Tests;

public sealed class AgentSessionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"sinew-studio-agent-{Guid.NewGuid():N}");

    public AgentSessionTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Runs the scripted agent built into sinew-studio, the way the smoke test does.</summary>
    private static string FakeAgentCommand => $"dotnet \"{typeof(FakeAgent).Assembly.Location}\" {FakeAgent.Option}";

    private sealed class Host(string? openPath, string? answer) : IAgentHost
    {
        public string OpenText { get; set; } = "x = 1\ny = 2\n";

        public List<string> Questions { get; } = [];

        public string? ReadOpenFile(string path) => path == openPath ? OpenText : null;

        public Task<bool> WriteOpenFileAsync(string path, string content)
        {
            if (path != openPath)
            {
                return Task.FromResult(false);
            }

            OpenText = content;
            return Task.FromResult(true);
        }

        public bool MayUse(string path) => true;

        public Task<string?> AskPermissionAsync(AgentPermissionRequest request)
        {
            Questions.Add($"{request.Title}: {string.Join(", ", request.Options.Select(o => o.Name))}");
            return Task.FromResult(answer);
        }
    }

    [Fact]
    public void Tool_calls_name_their_files_in_locations_and_input()
    {
        string inside = Path.Combine(_folder, "a.snw");
        string outside = Path.Combine(Path.GetTempPath(), "b.snw");
        var call = new System.Text.Json.Nodes.JsonObject
        {
            ["locations"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["path"] = inside }),
            ["rawInput"] = new System.Text.Json.Nodes.JsonObject { ["file_path"] = outside, ["path"] = "relative.snw" },
        };

        Assert.Equal([inside, outside], AgentSession.ToolPaths(call).ToList());
    }

    [Fact]
    public async Task A_turn_streams_text_and_tool_calls_and_edits_the_open_file_when_allowed()
    {
        string file = Path.Combine(_folder, "report.snw");
        var host = new Host(file, "allow");
        await using var session = await AgentSession.StartAsync(FakeAgentCommand, _folder, [new AgentMcpServer("sinew", "/bin/sinew", ["mcp"])], host, TestContext.Current.CancellationToken);
        var text = new System.Text.StringBuilder();
        var tools = new List<AgentToolCall>();
        session.TextReceived += (part, _) => { lock (text) { text.Append(part); } };
        session.ToolCallChanged += call => { lock (tools) { tools.Add(call); } };

        string reason = await session.PromptAsync("hello", [file], TestContext.Current.CancellationToken);

        Assert.Equal("end_turn", reason);
        Assert.Equal("fake-agent 1.0", session.AgentName);
        Assert.Equal(["Edit report.snw: Allow, Reject"], host.Questions);
        Assert.Equal("x = 1\ny = 2\n# reviewed by the fake agent\n", host.OpenText);
        Assert.False(File.Exists(file)); // the edit went to the editor, not the disk
        Assert.Contains("You said: hello.", text.ToString(), StringComparison.Ordinal);
        Assert.Contains("I added a comment.", text.ToString(), StringComparison.Ordinal);
        Assert.Contains(tools, t => t.Id == "t1" && t.Status == "completed" && t.Detail == "2 lines");
    }

    [Fact]
    public async Task A_rejected_edit_leaves_the_file_alone_and_closed_files_are_read_from_disk()
    {
        string file = Path.Combine(_folder, "other.snw");
        await File.WriteAllTextAsync(file, "a = 1\n", TestContext.Current.CancellationToken);
        var host = new Host(openPath: null, answer: "reject");
        await using var session = await AgentSession.StartAsync(FakeAgentCommand, _folder, [], host, TestContext.Current.CancellationToken);
        var text = new System.Text.StringBuilder();
        session.TextReceived += (part, _) => { lock (text) { text.Append(part); } };

        Assert.Equal("end_turn", await session.PromptAsync("hi", [file], TestContext.Current.CancellationToken));
        Assert.Equal("a = 1\n", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("I left the file alone.", text.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Completions_come_from_a_session_apart_from_the_chat()
    {
        var host = new Host(null, null);
        await using var session = await AgentSession.StartAsync(FakeAgentCommand, _folder, [new AgentMcpServer("sinew", "/bin/sinew", ["mcp"])], host, TestContext.Current.CancellationToken);
        var chat = new System.Text.StringBuilder();
        session.TextReceived += (part, _) => { lock (chat) { chat.Append(part); } };
        var provider = new Sinew.Studio.Completion.AgentCompletionProvider(() => Task.FromResult<AgentSession?>(session));

        string suggestion = await provider.CompleteAsync(new("a.snw", "total = sales | summarize total = ", "", ""), TestContext.Current.CancellationToken);

        Assert.Equal("sum(b)", suggestion);
        Assert.Equal("", chat.ToString()); // nothing of it shows in the chat
    }

    [Fact]
    public async Task A_command_that_does_not_exist_fails_to_start()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => AgentSession.StartAsync("no-such-agent-command-xyz", _folder, [], new Host(null, null), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("npx -y @agentclientprotocol/claude-agent-acp", new[] { "npx", "-y", "@agentclientprotocol/claude-agent-acp" })]
    [InlineData("\"C:\\Program Files\\agent.exe\"  --acp", new[] { "C:\\Program Files\\agent.exe", "--acp" })]
    [InlineData("  ", new string[0])]
    public void Commands_split_into_words(string command, string[] words)
        => Assert.Equal(words, AgentSession.SplitCommand(command));
}
