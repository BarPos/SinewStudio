using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Sinew.Studio.Agents;

/// <summary>A tool call the agent made, as the agent pane shows it.</summary>
internal sealed record AgentToolCall(string Id, string Title, string Kind, string Status, string? Detail);

/// <summary>An option the agent offers when it asks for permission, such as "Allow once".</summary>
internal sealed record AgentPermissionOption(string Id, string Name, string Kind);

/// <summary>A question from the agent before it does something, such as editing a file or running a command.</summary>
internal sealed record AgentPermissionRequest(string Title, string? Detail, IReadOnlyList<AgentPermissionOption> Options);

/// <summary>What the agent pane gives the agent: the editor's open file, and the person's answers.</summary>
internal interface IAgentHost
{
    /// <summary>The text of <paramref name="path"/> when it is open in the editor (with unsaved changes), else null.</summary>
    string? ReadOpenFile(string path);

    /// <summary>
    /// Shows the agent's write of <paramref name="content"/> to <paramref name="path"/> in the editor: into the file's
    /// tab, unsaved, when it is open; true when Studio took care of it, false to write the file on disk as asked.
    /// </summary>
    Task<bool> WriteOpenFileAsync(string path, string content);

    /// <summary>Asks the person; returns the chosen option's id, or null when they cancel.</summary>
    Task<string?> AskPermissionAsync(AgentPermissionRequest request);

    /// <summary>Whether the agent may read or change <paramref name="path"/>: a file in the project folder, or one open in Studio.</summary>
    bool MayUse(string path);
}

/// <summary>
/// One agent process and one session in it, over the Agent Client Protocol (version 1). Studio starts the agent
/// (for Claude, the claude-agent-acp adapter, which uses the person's own Claude sign-in), gives it MCP servers (the
/// Studio console session and <c>sinew mcp</c>) so it can run Sinew, and answers its requests to read and write files.
/// </summary>
/// <summary>An MCP server the agent starts for a session: a stdio command with its arguments.</summary>
internal sealed record AgentMcpServer(string Name, string Command, IReadOnlyList<string> Args);

internal sealed class AgentSession : IAsyncDisposable
{
    public const int ProtocolVersion = 1;

    private readonly AcpConnection _connection;
    private readonly Process? _process;
    private readonly IAgentHost _host;
    private string? _sessionId;
    private string? _folder;
    private string? _completionSessionId;
    private StringBuilder? _completionText;
    private readonly SemaphoreSlim _completionGate = new(1, 1);

    private AgentSession(Stream fromAgent, Stream toAgent, Process? process, IAgentHost host)
    {
        _process = process;
        _host = host;
        _connection = new AcpConnection(fromAgent, toAgent, HandleRequestAsync);
        _connection.NotificationReceived += OnNotification;
        _connection.Closed += () => Closed?.Invoke();
    }

    /// <summary>Raised with a piece of the agent's reply; thought is true for its reasoning.</summary>
    public event Action<string, bool>? TextReceived;

    /// <summary>Raised when a tool call starts or changes.</summary>
    public event Action<AgentToolCall>? ToolCallChanged;

    /// <summary>Raised with each line the agent writes to its error output.</summary>
    public event Action<string>? LogLine;

    public event Action? Closed;

    /// <summary>Raised when Studio turned down a request to use a file outside the project, with the file's path.</summary>
    public event Action<string>? Refused;

    /// <summary>Whether the agent takes a file's text inside a prompt (ACP embedded context).</summary>
    public bool SupportsEmbeddedContext { get; private set; }

    /// <summary>The agent's name and version, from its answer to initialize.</summary>
    public string AgentName { get; private set; } = "agent";

    public bool IsClosed => _connection.IsClosed;

    /// <summary>Starts <paramref name="command"/> (such as <c>npx -y @agentclientprotocol/claude-agent-acp</c>) and opens a session in <paramref name="folder"/>.</summary>
    public static async Task<AgentSession> StartAsync(string command, string folder, IReadOnlyList<AgentMcpServer> mcpServers, IAgentHost host, CancellationToken cancellationToken = default)
    {
        // Started from Finder, Studio first learns the shell's PATH, where npx usually is.
        try
        {
            await StartupEnvironment.ShellPath.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Start with the PATH there is.
        }

        var start = StartInfo(command, folder);
        var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {command}");
        var session = new AgentSession(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, process, host);
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { } line)
            {
                session.LogLine?.Invoke(line);
            }
        };
        process.BeginErrorReadLine();
        try
        {
            await session.OpenAsync(folder, mcpServers, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return session;
    }

    /// <summary>A session over streams, for tests.</summary>
    internal static async Task<AgentSession> ConnectAsync(Stream fromAgent, Stream toAgent, string folder, IReadOnlyList<AgentMcpServer> mcpServers, IAgentHost host)
    {
        var session = new AgentSession(fromAgent, toAgent, null, host);
        await session.OpenAsync(folder, mcpServers, CancellationToken.None).ConfigureAwait(false);
        return session;
    }

    private async Task OpenAsync(string folder, IReadOnlyList<AgentMcpServer> mcpServers, CancellationToken cancellationToken)
    {
        var initialized = await _connection.RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["clientCapabilities"] = new JsonObject
            {
                ["fs"] = new JsonObject { ["readTextFile"] = true, ["writeTextFile"] = true },
                ["terminal"] = false,
            },
            ["clientInfo"] = new JsonObject { ["name"] = "sinew-studio", ["title"] = "Sinew Studio", ["version"] = StudioInfo.Version },
        }, cancellationToken).ConfigureAwait(false);
        int version = initialized?["protocolVersion"]?.GetValue<int>() ?? 0;
        if (version != ProtocolVersion)
        {
            throw new InvalidOperationException($"the agent speaks version {version} of the Agent Client Protocol; Studio speaks {ProtocolVersion}");
        }

        SupportsEmbeddedContext = initialized?["agentCapabilities"]?["promptCapabilities"]?["embeddedContext"]?.GetValue<bool>() ?? false;
        if (initialized?["agentInfo"] is { } info)
        {
            AgentName = $"{info["title"]?.GetValue<string>() ?? info["name"]?.GetValue<string>() ?? "agent"} {info["version"]?.GetValue<string>()}".Trim();
        }

        var servers = new JsonArray();
        foreach (var server in mcpServers)
        {
            servers.Add((JsonNode)new JsonObject
            {
                ["name"] = server.Name,
                ["command"] = server.Command,
                ["args"] = new JsonArray([.. server.Args.Select(a => (JsonNode)JsonValue.Create(a))]),
                ["env"] = new JsonArray(),
            });
        }

        JsonNode? created;
        try
        {
            created = await _connection.RequestAsync("session/new", new JsonObject { ["cwd"] = folder, ["mcpServers"] = servers }, cancellationToken).ConfigureAwait(false);
        }
        catch (AcpException ex) when (ex.Code == -32000)
        {
            throw new InvalidOperationException(SignInHelp(initialized), ex);
        }

        _sessionId = created?["sessionId"]?.GetValue<string>() ?? throw new InvalidOperationException("the agent did not open a session");
        _folder = folder;
    }

    /// <summary>What to tell the person when the agent needs a sign-in Studio cannot do for it.</summary>
    private static string SignInHelp(JsonNode? initialized)
    {
        var text = new StringBuilder("The agent needs you to sign in first.");
        if (initialized?["authMethods"] is JsonArray methods)
        {
            foreach (var method in methods)
            {
                string? name = method?["name"]?.GetValue<string>();
                string? description = method?["description"]?.GetValue<string>();
                if (name is not null)
                {
                    text.Append("\n- ").Append(name).Append(description is null ? "" : ": " + description);
                }
            }
        }

        text.Append("\nFor Claude, run `claude` once in a terminal and sign in with your Claude account, then connect again.");
        return text.ToString();
    }

    /// <summary>Sends a prompt and returns when the agent has finished its turn, with its stop reason.</summary>
    public Task<string> PromptAsync(string text, IReadOnlyList<string>? files = null, CancellationToken cancellationToken = default)
        => PromptAsync(text, files, null, cancellationToken);

    /// <summary>
    /// Sends a prompt. With <paramref name="open"/>, the agent also gets the file open in the editor as the person
    /// sees it (unsaved changes included, and also when it was never saved) and is told to change it through Studio.
    /// </summary>
    public async Task<string> PromptAsync(string text, IReadOnlyList<string>? files, StudioEditorState? open, CancellationToken cancellationToken = default)
    {
        var prompt = new JsonArray((JsonNode)new JsonObject { ["type"] = "text", ["text"] = text });
        if (open is not null)
        {
            string where = open.Path is null ? "It has never been saved, so it is not on disk." : open.HasUnsavedChanges ? $"It is {open.Path}, with unsaved changes, so the disk copy is out of date." : $"It is {open.Path}.";
            prompt.Add((JsonNode)new JsonObject
            {
                ["type"] = "text",
                ["text"] = $"(Sinew Studio: the user has {open.Name} open in the editor, cursor at line {open.CaretLine}. {where} Its current text is attached. To change it, use the sinew-studio tools studio_edit_file or studio_write_file, which edit it in the editor; read it again with studio_read_file. studio_state shows the console, problems and the chart on show.)",
            });
            if (SupportsEmbeddedContext)
            {
                prompt.Add((JsonNode)new JsonObject
                {
                    ["type"] = "resource",
                    ["resource"] = new JsonObject
                    {
                        ["uri"] = open.Path is null ? "untitled:" + open.Name : new Uri(open.Path).AbsoluteUri,
                        ["mimeType"] = open.IsNotebook ? "text/markdown" : "text/plain",
                        ["text"] = open.Text,
                    },
                });
            }
        }

        foreach (string file in files ?? [])
        {
            prompt.Add((JsonNode)new JsonObject
            {
                ["type"] = "resource_link",
                ["uri"] = new Uri(file).AbsoluteUri,
                ["name"] = Path.GetFileName(file),
            });
        }

        var result = await _connection.RequestAsync("session/prompt", new JsonObject { ["sessionId"] = _sessionId, ["prompt"] = prompt }, cancellationToken).ConfigureAwait(false);
        return result?["stopReason"]?.GetValue<string>() ?? "end_turn";
    }

    /// <summary>
    /// Asks the agent for a code completion in a session of its own, apart from the chat, and returns its reply text.
    /// One completion runs at a time; a cancelled one is stopped in the agent too.
    /// </summary>
    public async Task<string> CompleteAsync(string prompt, CancellationToken cancellationToken)
    {
        await _completionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_completionSessionId is null)
            {
                var created = await _connection.RequestAsync("session/new", new JsonObject { ["cwd"] = _folder ?? Environment.CurrentDirectory, ["mcpServers"] = new JsonArray() }, cancellationToken).ConfigureAwait(false);
                _completionSessionId = created?["sessionId"]?.GetValue<string>() ?? throw new InvalidOperationException("the agent did not open a session");
            }

            var text = new StringBuilder();
            _completionText = text;
            string id = _completionSessionId;
            using var cancel = cancellationToken.Register(() => _ = _connection.NotifyAsync("session/cancel", new JsonObject { ["sessionId"] = id }));
            await _connection.RequestAsync("session/prompt", new JsonObject
            {
                ["sessionId"] = id,
                ["prompt"] = new JsonArray((JsonNode)new JsonObject { ["type"] = "text", ["text"] = prompt }),
            }, CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (text)
            {
                return text.ToString();
            }
        }
        finally
        {
            _completionText = null;
            _completionGate.Release();
        }
    }

    /// <summary>Asks the agent to stop its current turn; the prompt then ends with the reason "cancelled".</summary>
    public Task CancelAsync() => _connection.NotifyAsync("session/cancel", new JsonObject { ["sessionId"] = _sessionId });

    private void OnNotification(string method, JsonNode? parameters)
    {
        if (method != "session/update" || parameters?["update"] is not JsonObject update)
        {
            return;
        }

        if (_completionSessionId is not null && parameters["sessionId"]?.GetValue<string>() == _completionSessionId)
        {
            // The completion session's reply is collected, not shown in the chat.
            if (update["sessionUpdate"]?.GetValue<string>() == "agent_message_chunk" && update["content"]?["text"]?.GetValue<string>() is { } chunk && _completionText is { } collected)
            {
                lock (collected)
                {
                    collected.Append(chunk);
                }
            }

            return;
        }

        string? kind = update["sessionUpdate"]?.GetValue<string>();
        string? text = update["content"] is JsonObject block ? block["text"]?.GetValue<string>() : null;
        string? id = update["toolCallId"]?.GetValue<string>();
        if (kind is "agent_message_chunk" or "agent_thought_chunk" && text is not null)
        {
            TextReceived?.Invoke(text, kind == "agent_thought_chunk");
        }
        else if (kind is "tool_call" or "tool_call_update" && id is not null)
        {
            ToolCallChanged?.Invoke(new AgentToolCall(
                id,
                update["title"]?.GetValue<string>() ?? "",
                update["kind"]?.GetValue<string>() ?? "",
                update["status"]?.GetValue<string>() ?? "",
                ToolText(update["content"])));
        }
    }

    /// <summary>The text parts of a tool call's content, such as a Sinew run's output; diffs are summed up by file.</summary>
    private static string? ToolText(JsonNode? content)
    {
        if (content is not JsonArray items || items.Count == 0)
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var item in items)
        {
            string? type = item?["type"]?.GetValue<string>();
            string? part = item?["content"] is JsonObject inner ? inner["text"]?.GetValue<string>() : null;
            string? path = item?["path"]?.GetValue<string>();
            if (type == "content" && part is not null)
            {
                text.Append(part).Append('\n');
            }
            else if (type == "diff" && path is not null)
            {
                text.Append("edits ").Append(path).Append('\n');
            }
        }

        return text.Length == 0 ? null : text.ToString().TrimEnd('\n');
    }

    private bool IsCompletionSession(JsonNode? parameters)
        => _completionSessionId is not null && parameters?["sessionId"]?.GetValue<string>() == _completionSessionId;

    private async Task<JsonNode?> HandleRequestAsync(string method, JsonNode? parameters)
    {
        switch (method)
        {
            case "session/request_permission" when IsCompletionSession(parameters):
                // A completion needs no tools; anything it asks for is turned down.
                return new JsonObject { ["outcome"] = new JsonObject { ["outcome"] = "cancelled" } };

            case "session/request_permission":
            {
                var call = parameters?["toolCall"];
                var options = (parameters?["options"] as JsonArray ?? [])
                    .Select(o => new AgentPermissionOption(
                        o?["optionId"]?.GetValue<string>() ?? "",
                        o?["name"]?.GetValue<string>() ?? "",
                        o?["kind"]?.GetValue<string>() ?? ""))
                    .ToList();
                if (ToolPaths(call).FirstOrDefault(path => !_host.MayUse(path)) is { } outside)
                {
                    // Outside the project: turned down without asking, so the agent stays in the folder it was given.
                    Refused?.Invoke(outside);
                    string? reject = options.FirstOrDefault(o => o.Kind == "reject_once")?.Id ?? options.FirstOrDefault(o => o.Kind.StartsWith("reject", StringComparison.Ordinal))?.Id;
                    return new JsonObject
                    {
                        ["outcome"] = reject is null
                            ? new JsonObject { ["outcome"] = "cancelled" }
                            : new JsonObject { ["outcome"] = "selected", ["optionId"] = reject },
                    };
                }

                var request = new AgentPermissionRequest(call?["title"]?.GetValue<string>() ?? "The agent asks for permission", ToolText(call?["content"]), options);
                string? chosen = await _host.AskPermissionAsync(request).ConfigureAwait(false);
                return new JsonObject
                {
                    ["outcome"] = chosen is null
                        ? new JsonObject { ["outcome"] = "cancelled" }
                        : new JsonObject { ["outcome"] = "selected", ["optionId"] = chosen },
                };
            }

            case "fs/read_text_file":
            {
                string path = Allowed(Absolute(parameters?["path"]?.GetValue<string>()));
                string text = _host.ReadOpenFile(path) ?? await File.ReadAllTextAsync(path).ConfigureAwait(false);
                int? line = parameters?["line"]?.GetValue<int?>();
                int? limit = parameters?["limit"]?.GetValue<int?>();
                if (line is not null || limit is not null)
                {
                    var lines = text.ReplaceLineEndings("\n").Split('\n').Skip(Math.Max(0, (line ?? 1) - 1));
                    text = string.Join('\n', limit is { } count ? lines.Take(count) : lines);
                }

                return new JsonObject { ["content"] = text };
            }

            case "fs/write_text_file":
            {
                string path = Allowed(Absolute(parameters?["path"]?.GetValue<string>()));
                string content = parameters?["content"]?.GetValue<string>() ?? "";
                if (!await _host.WriteOpenFileAsync(path, content).ConfigureAwait(false))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllTextAsync(path, content).ConfigureAwait(false);
                }

                return null;
            }

            default:
                throw new AcpException(-32601, $"Studio does not offer {method}");
        }
    }

    private string Allowed(string path)
    {
        if (_host.MayUse(path))
        {
            return path;
        }

        Refused?.Invoke(path);
        throw new AcpException(-32602, $"Studio only lets the agent use files in the project folder or open in Studio, not {path}");
    }

    /// <summary>The files a tool call names: its locations, and the path in its input (Claude's file_path, notebook_path or path).</summary>
    internal static IEnumerable<string> ToolPaths(JsonNode? call)
    {
        if (call?["locations"] is JsonArray locations)
        {
            foreach (var location in locations)
            {
                if (location?["path"] is JsonValue value && value.TryGetValue(out string? path) && Path.IsPathFullyQualified(path))
                {
                    yield return path;
                }
            }
        }

        if (call?["rawInput"] is JsonObject input)
        {
            foreach (string key in (string[])["file_path", "notebook_path", "path"])
            {
                if (input[key] is JsonValue value && value.TryGetValue(out string? path) && Path.IsPathFullyQualified(path))
                {
                    yield return path;
                }
            }
        }
    }

    private static string Absolute(string? path)
        => path is not null && Path.IsPathFullyQualified(path) ? path : throw new ArgumentException($"the agent must give an absolute path, not '{path}'");

    /// <summary>How to start an agent command line: words split on spaces, with double quotes around words that hold spaces.</summary>
    internal static ProcessStartInfo StartInfo(string command, string folder)
    {
        var words = SplitCommand(command);
        if (words.Count == 0)
        {
            throw new ArgumentException("the agent command is empty");
        }

        var start = new ProcessStartInfo
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        // On Windows, npx and other Node tools are .cmd scripts that only cmd.exe can start.
        if (OperatingSystem.IsWindows() && !Path.HasExtension(words[0]))
        {
            start.FileName = "cmd.exe";
            start.ArgumentList.Add("/c");
        }
        else
        {
            start.FileName = words[0];
            words.RemoveAt(0);
        }

        foreach (string word in words)
        {
            start.ArgumentList.Add(word);
        }

        return start;
    }

    internal static List<string> SplitCommand(string command)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in command)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    any = false;
                }
            }
            else
            {
                word.Append(c);
                any = true;
            }
        }

        if (any)
        {
            words.Add(word.ToString());
        }

        return words;
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        if (_process is not null)
        {
            try
            {
                if (!_process.WaitForExit(2000))
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }

            _process.Dispose();
        }
    }
}
