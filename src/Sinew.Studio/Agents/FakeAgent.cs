using System.Text;
using System.Text.Json.Nodes;

namespace Sinew.Studio.Agents;

/// <summary>
/// <c>sinew-studio --fake-agent</c>: a scripted Agent Client Protocol agent, so the smoke test can check the agent
/// pane on every platform without an AI service. For each prompt it replies, reports a tool call, reads the file
/// linked in the prompt, asks permission, and when allowed appends a comment to that file.
/// </summary>
internal static class FakeAgent
{
    public const string Option = "--fake-agent";

    public static int Run()
    {
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        int nextId = 1000;
        JsonArray mcpServers = [];
        void Send(JsonObject message) => output.WriteLine(message.ToJsonString());

        JsonNode? Ask(string method, JsonObject parameters)
        {
            int id = nextId++;
            Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            while (input.ReadLine() is { } line)
            {
                if (JsonNode.Parse(line) is JsonObject reply && reply["method"] is null && reply["id"]?.GetValue<int>() == id)
                {
                    return reply["result"];
                }
            }

            return null;
        }

        void Update(string sessionId, JsonObject update)
            => Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "session/update", ["params"] = new JsonObject { ["sessionId"] = sessionId, ["update"] = update } });

        JsonObject Chunk(string text) => new() { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JsonObject { ["type"] = "text", ["text"] = text } };

        while (input.ReadLine() is { } line)
        {
            if (JsonNode.Parse(line) is not JsonObject message || message["id"] is not { } id)
            {
                continue;
            }

            var parameters = message["params"];
            bool withoutServers = parameters?["mcpServers"] is JsonArray { Count: 0 };
            string? sessionId = parameters?["sessionId"]?.GetValue<string>();
            JsonNode result;
            switch (message["method"]?.GetValue<string>())
            {
                case "initialize":
                    result = new JsonObject { ["protocolVersion"] = 1, ["agentInfo"] = new JsonObject { ["name"] = "fake-agent", ["version"] = "1.0" }, ["authMethods"] = new JsonArray() };
                    break;
                case "session/new" when withoutServers && mcpServers.Count > 0:
                    // A second session without tools: Studio's AI completion.
                    result = new JsonObject { ["sessionId"] = "fake-completion" };
                    break;
                case "session/new":
                    mcpServers = parameters?["mcpServers"]?.DeepClone() as JsonArray ?? [];
                    string servers = string.Join(",", mcpServers.Select(s => s?["name"]?.GetValue<string>()));
                    result = new JsonObject { ["sessionId"] = "fake-" + servers };
                    break;
                case "session/prompt" when sessionId == "fake-completion":
                    Update("fake-completion", Chunk("```sinew\nsum(b)\n```"));
                    result = new JsonObject { ["stopReason"] = "end_turn" };
                    break;
                case "session/prompt":
                {
                    string session = parameters!["sessionId"]!.GetValue<string>();
                    var blocks = parameters["prompt"] as JsonArray ?? [];
                    string text = blocks.Select(b => b?["text"]?.GetValue<string>()).FirstOrDefault(t => t is not null) ?? "";
                    string? uri = blocks.Select(b => b?["uri"]?.GetValue<string>()).FirstOrDefault(u => u is not null);
                    Update(session, Chunk($"You said: {text}. "));
                    Update(session, new JsonObject { ["sessionUpdate"] = "tool_call", ["toolCallId"] = "t1", ["title"] = "Read the open file", ["kind"] = "read", ["status"] = "in_progress" });
                    string? path = uri is null ? null : new Uri(uri).LocalPath;
                    string content = path is null ? "" : Ask("fs/read_text_file", new JsonObject { ["sessionId"] = session, ["path"] = path })?["content"]?.GetValue<string>() ?? "";
                    int lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                    Update(session, new JsonObject
                    {
                        ["sessionUpdate"] = "tool_call_update",
                        ["toolCallId"] = "t1",
                        ["status"] = "completed",
                        ["content"] = new JsonArray((JsonNode)new JsonObject { ["type"] = "content", ["content"] = new JsonObject { ["type"] = "text", ["text"] = $"{lines} lines" } }),
                    });
                    if (mcpServers.FirstOrDefault(m => m?["name"]?.GetValue<string>() == "sinew-studio") is { } studio)
                    {
                        string ran = CallStudio(studio, "agent_answer = 6 * 7\nagent_answer");
                        Update(session, new JsonObject
                        {
                            ["sessionUpdate"] = "tool_call",
                            ["toolCallId"] = "t3",
                            ["title"] = "studio_run",
                            ["kind"] = "execute",
                            ["status"] = "completed",
                            ["content"] = new JsonArray((JsonNode)new JsonObject { ["type"] = "content", ["content"] = new JsonObject { ["type"] = "text", ["text"] = ran } }),
                        });
                    }

                    if (path is not null)
                    {
                        var answer = Ask("session/request_permission", new JsonObject
                        {
                            ["sessionId"] = session,
                            ["toolCall"] = new JsonObject { ["toolCallId"] = "t2", ["title"] = $"Edit {Path.GetFileName(path)}", ["kind"] = "edit" },
                            ["options"] = new JsonArray(
                                (JsonNode)new JsonObject { ["optionId"] = "allow", ["name"] = "Allow", ["kind"] = "allow_once" },
                                new JsonObject { ["optionId"] = "reject", ["name"] = "Reject", ["kind"] = "reject_once" }),
                        });
                        if (answer?["outcome"]?["optionId"]?.GetValue<string>() == "allow")
                        {
                            Ask("fs/write_text_file", new JsonObject { ["sessionId"] = session, ["path"] = path, ["content"] = content.TrimEnd('\n') + "\n# reviewed by the fake agent\n" });
                            Update(session, Chunk("I added a comment."));
                        }
                        else
                        {
                            Update(session, Chunk("I left the file alone."));
                        }
                    }

                    result = new JsonObject { ["stopReason"] = "end_turn" };
                    break;
                }

                default:
                    Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "not supported" } });
                    continue;
            }

            Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
        }

        return 0;
    }

    /// <summary>Starts the Studio MCP bridge as an agent would, and runs <paramref name="code"/> with studio_run.</summary>
    private static string CallStudio(JsonNode server, string code)
    {
        var start = new System.Diagnostics.ProcessStartInfo(server["command"]!.GetValue<string>())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var arg in server["args"] as JsonArray ?? [])
        {
            start.ArgumentList.Add(arg!.GetValue<string>());
        }

        using var bridge = System.Diagnostics.Process.Start(start)!;
        bridge.StandardInput.AutoFlush = true;
        bridge.StandardInput.NewLine = "\n";
        bridge.StandardInput.WriteLine("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"fake-agent","version":"1.0"}}}""");
        bridge.StandardOutput.ReadLine();
        bridge.StandardInput.WriteLine(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "studio_run", ["arguments"] = new JsonObject { ["code"] = code } },
        }.ToJsonString());
        string? reply = bridge.StandardOutput.ReadLine();
        bridge.StandardInput.Close();
        bridge.WaitForExit(5000);
        return JsonNode.Parse(reply ?? "{}")?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "no answer: " + reply;
    }
}
