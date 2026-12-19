using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sinew.Studio.Data;
using Sinew.Studio.Session;

namespace Sinew.Studio.Agents;

/// <summary>What the Studio MCP server can do in the window: run code where the person sees it.</summary>
internal interface IStudioTools
{
    /// <summary>Runs code in the console session, as if typed in the console: it shows there, in Plots and in the Environment pane.</summary>
    Task<RunOutcome> RunInConsoleAsync(string code);

    SessionHost Session { get; }

    /// <summary>The file in the editor as the person sees it, unsaved changes included.</summary>
    Task<StudioEditorState> GetEditorAsync();

    /// <summary>Puts <paramref name="text"/> in the editor, unsaved and undoable, and returns null; or says why it could not.</summary>
    Task<string?> SetEditorTextAsync(string text);

    /// <summary>What Studio shows: the open file, the project, the console, problems, charts and reports.</summary>
    Task<StudioWindowState> GetWindowStateAsync();
}

/// <summary>The open file. <paramref name="Path"/> is null for a file that was never saved.</summary>
internal sealed record StudioEditorState(string? Path, string Name, string Text, bool IsNotebook, bool HasUnsavedChanges, int CaretLine, int CaretColumn, string Selection);

/// <summary>A problem in the open file, lines and columns from 1.</summary>
internal sealed record StudioProblem(int Line, int Column, bool IsError, string Message);

internal sealed record StudioWindowState(
    StudioEditorState Editor,
    string? ProjectFolder,
    string Console,
    IReadOnlyList<StudioProblem> Problems,
    byte[]? Chart,
    int ChartCount,
    string Status);

/// <summary>Exact text replacement, as the agent asks for it in <c>studio_edit_file</c>.</summary>
internal static class TextEdits
{
    /// <summary>Replaces <paramref name="oldText"/> with <paramref name="newText"/>; returns null and the new text, or why it could not.</summary>
    public static string? Replace(string text, string oldText, string newText, bool all, out string result)
    {
        result = text;
        if (oldText.Length == 0)
        {
            return "old_text is empty; give the exact text to replace, or use studio_write_file for the whole file";
        }

        int first = text.IndexOf(oldText, StringComparison.Ordinal);
        if (first < 0)
        {
            return "old_text was not found in the open file; read it again with studio_read_file";
        }

        if (!all && text.IndexOf(oldText, first + 1, StringComparison.Ordinal) >= 0)
        {
            return "old_text appears more than once; give more surrounding text, or set all to true";
        }

        result = all ? text.Replace(oldText, newText, StringComparison.Ordinal) : string.Concat(text.AsSpan(0, first), newText, text.AsSpan(first + oldText.Length));
        return null;
    }
}

/// <summary>
/// An MCP server inside Studio, on a loopback port with a secret token, that agents reach through
/// <c>sinew-studio --mcp-bridge</c> (an MCP stdio server that relays to this port). Its tools work on Studio's
/// own console session, so what an agent runs appears in the console, Plots and Environment panes, and the agent
/// sees the names the person bound. The engine's own <c>sinew mcp</c> still gives the agent the reference.
/// </summary>
internal sealed class StudioMcpServer : IAsyncDisposable
{
    public const string BridgeOption = "--mcp-bridge";

    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly IStudioTools _tools;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;

    public StudioMcpServer(IStudioTools tools)
    {
        _tools = tools;
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    /// <summary>The secret a bridge sends first, so that no other program on the computer can use the session.</summary>
    public string Token { get; }

    /// <summary>The command line an agent runs to reach this server, for ACP's mcpServers.</summary>
    public (string Command, string[] Args) BridgeCommand
    {
        get
        {
            string port = Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string program = Environment.ProcessPath ?? "sinew-studio";
            // Under `dotnet sinew-studio.dll` (tests, dotnet run without an apphost) the bridge needs the dll too.
            return Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? (program, [Path.Combine(AppContext.BaseDirectory, "sinew-studio.dll"), BridgeOption, port, Token])
                : (program, [BridgeOption, port, Token]);
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, new UTF8Encoding(false));
                using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                string? first = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (first is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(first.Trim()), Encoding.ASCII.GetBytes(Token)))
                {
                    return;
                }

                while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
                {
                    if (line.Trim().Length == 0 || JsonNode.Parse(line) is not JsonObject message)
                    {
                        continue;
                    }

                    if (await AnswerAsync(message).ConfigureAwait(false) is { } answer)
                    {
                        await writer.WriteLineAsync(answer.ToJsonString(Json)).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException)
            {
                // The agent went away.
            }
        }
    }

    /// <summary>The response to one MCP message, or null for a notification.</summary>
    internal async Task<JsonObject?> AnswerAsync(JsonObject message)
    {
        string? method = message["method"]?.GetValue<string>();
        var id = message["id"];
        if (id is null)
        {
            return null;
        }

        try
        {
            JsonNode? result = method switch
            {
                "initialize" => new JsonObject
                {
                    ["protocolVersion"] = message["params"]?["protocolVersion"]?.GetValue<string>() is { } asked && Versions.Contains(asked) ? asked : Versions[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "sinew-studio", ["title"] = "Sinew Studio", ["version"] = StudioInfo.Version },
                    ["instructions"] = "These tools work in the user's Sinew Studio window. The file the user has open lives in Studio's editor and may have unsaved changes or not be on disk at all: read it with studio_read_file and change it with studio_edit_file or studio_write_file, never with disk reads or writes. studio_state shows the console, problems, the project and the chart on show. Use studio_run to run Sinew where the user sees it (console, Plots and Environment panes); the names the user bound are there. Read the language reference with the sinew server's sinew_docs.",
                },
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject { ["tools"] = Tools() },
                "tools/call" => await CallAsync(message["params"]).ConfigureAwait(false),
                _ => null,
            };
            return result is null
                ? Error(id, -32601, $"unknown method {method}")
                : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
        {
            return Error(id, -32602, ex.Message);
        }
    }

    private static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    private static JsonArray Tools() => new(
        Tool("studio_run", "Run Sinew code in the user's Studio console session. The user sees the code and its result in the console; charts go to the Plots pane and new names to the Environment pane. Returns what it printed, its value or error, and a chart as a PNG image.",
            new JsonObject { ["code"] = Text("The Sinew code to run.") }, "code"),
        Tool("studio_read_file", "Read the file open in the user's Studio editor exactly as they see it, unsaved changes included (it may not be saved to disk at all). Always use this, not a disk read, for the open file. Also gives its path, whether it has unsaved changes, the cursor and the selection. Lines are numbered from 1.", new JsonObject()),
        Tool("studio_edit_file", "Change the file open in the user's Studio editor by replacing exact text. The change lands in the editor, unsaved and undoable with Ctrl+Z; the user saves it. Use this, not a disk write, for the open file, saved or not.",
            new JsonObject
            {
                ["old_text"] = Text("The exact text to replace, unique in the file unless all is true."),
                ["new_text"] = Text("The text to put in its place."),
                ["all"] = new JsonObject { ["type"] = "boolean", ["description"] = "Replace every occurrence, false by default." },
            }, "old_text", "new_text"),
        Tool("studio_write_file", "Replace the whole text of the file open in the user's Studio editor (unsaved, undoable). For a notebook, give the whole .snwnb text.",
            new JsonObject { ["text"] = Text("The file's new text.") }, "text"),
        Tool("studio_state", "See what the user sees in Sinew Studio: the open file and its problems (errors and warnings from the language server), the project folder, the console's recent text, the status bar, and the chart on show in the Plots pane (as an image).",
            new JsonObject { ["console_chars"] = new JsonObject { ["type"] = "integer", ["description"] = "How much of the console's end to return, 4000 characters by default.", ["minimum"] = 0, ["maximum"] = 60000 } }),
        Tool("studio_check", "Check Sinew code against the names bound in the user's console session, without running it.",
            new JsonObject { ["code"] = Text("The Sinew code to check.") }, "code"),
        Tool("studio_names", "List the names bound in the user's console session, with types, units, previews and table columns.", new JsonObject()),
        Tool("studio_table", "Show the first rows of a table bound in the user's console session.",
            new JsonObject
            {
                ["name"] = Text("The name the table is bound to."),
                ["rows"] = new JsonObject { ["type"] = "integer", ["description"] = "How many rows, 20 by default, at most 500.", ["minimum"] = 1, ["maximum"] = 500 },
            }, "name"));

    private static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Tool(string name, string description, JsonObject properties, params string[] required)
    {
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Length > 0)
        {
            schema["required"] = new JsonArray([.. required.Select(r => (JsonNode)JsonValue.Create(r))]);
        }

        return new JsonObject { ["name"] = name, ["description"] = description, ["inputSchema"] = schema };
    }

    private async Task<JsonObject> CallAsync(JsonNode? parameters)
    {
        string name = parameters?["name"]?.GetValue<string>() ?? throw new ArgumentException("tools/call needs a tool name");
        var arguments = parameters["arguments"] as JsonObject ?? [];
        string Required(string key) => arguments[key]?.GetValue<string>() ?? throw new ArgumentException($"{name} needs '{key}'");
        switch (name)
        {
            case "studio_run":
            {
                var outcome = await _tools.RunInConsoleAsync(Required("code")).ConfigureAwait(false);
                var text = new StringBuilder(outcome.Output);
                if (outcome.Error is { } error)
                {
                    text.Append(error);
                    return Result(true, TextContent(text.ToString()));
                }

                if (outcome.Display is { } display)
                {
                    text.Append(display);
                }
                else if (outcome.Html is not null && outcome.Png is null)
                {
                    text.Append("(report shown in the Reports pane)");
                }

                string body = text.ToString().TrimEnd('\n');
                var content = new List<JsonObject> { TextContent(body.Length == 0 ? "(done, nothing printed)" : body) };
                foreach (byte[] shown in outcome.Pictures)
                {
                    content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(shown), ["mimeType"] = "image/png" });
                }

                if (outcome.Png is { } png)
                {
                    content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(png), ["mimeType"] = "image/png" });
                }

                return Result(false, [.. content]);
            }

            case "studio_read_file":
            {
                var editor = await _tools.GetEditorAsync().ConfigureAwait(false);
                return Result(false, TextContent(Describe(editor) + "\n\n" + Numbered(editor.Text)));
            }

            case "studio_edit_file":
            {
                var editor = await _tools.GetEditorAsync().ConfigureAwait(false);
                string? problem = TextEdits.Replace(editor.Text, Required("old_text"), Required("new_text"), arguments["all"]?.GetValue<bool>() ?? false, out string changed);
                problem ??= await _tools.SetEditorTextAsync(changed).ConfigureAwait(false);
                return problem is null
                    ? Result(false, TextContent($"Changed {editor.Name} in the editor (not saved)."))
                    : Result(true, TextContent(problem));
            }

            case "studio_write_file":
            {
                string? problem = await _tools.SetEditorTextAsync(Required("text")).ConfigureAwait(false);
                return problem is null
                    ? Result(false, TextContent("Replaced the open file's text in the editor (not saved)."))
                    : Result(true, TextContent(problem));
            }

            case "studio_state":
            {
                int chars = Math.Clamp(arguments["console_chars"]?.GetValue<int>() ?? 4000, 0, 60_000);
                var state = await _tools.GetWindowStateAsync().ConfigureAwait(false);
                var text = new StringBuilder();
                text.Append(Describe(state.Editor)).Append('\n');
                text.Append("Project folder: ").Append(state.ProjectFolder ?? "none open").Append('\n');
                text.Append("Status bar: ").Append(state.Status).Append('\n');
                text.Append(state.Problems.Count == 0 ? "Problems in the open file: none\n" : "Problems in the open file:\n");
                foreach (var p in state.Problems)
                {
                    text.Append($"  line {p.Line}, column {p.Column}: {(p.IsError ? "error" : "warning")}: {p.Message}\n");
                }

                text.Append(state.ChartCount == 0 ? "Plots pane: no charts yet\n" : $"Plots pane: {state.ChartCount} charts in its history; the one on show is attached\n");
                string console = state.Console.Length > chars ? "…" + state.Console[^chars..] : state.Console;
                text.Append("Console (most recent last):\n").Append(console.Length == 0 ? "(empty)" : console);
                var content = new List<JsonObject> { TextContent(text.ToString()) };
                if (state.Chart is { } chart)
                {
                    content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(chart), ["mimeType"] = "image/png" });
                }

                return Result(false, [.. content]);
            }

            case "studio_check":
            {
                var (error, warnings) = await _tools.Session.CheckAsync(Required("code")).ConfigureAwait(false);
                string notes = string.Concat(warnings.Select(w => w.Formatted + "\n"));
                return error is null
                    ? Result(false, TextContent(notes.Length == 0 ? "ok: no problems found" : "ok, with warnings:\n" + notes))
                    : Result(true, TextContent(notes + error.Formatted));
            }

            case "studio_names":
            {
                var bindings = await _tools.Session.GetBindingsAsync().ConfigureAwait(false);
                var text = new StringBuilder();
                foreach (var b in bindings)
                {
                    text.Append(b.Name).Append(": ").Append(b.Type);
                    if (b.Unit is { } unit)
                    {
                        text.Append(" (").Append(unit).Append(')');
                    }

                    text.Append(b.Columns is { } columns
                        ? ", columns " + string.Join(", ", columns.Select(c => $"{c.Name} {c.Type}"))
                        : " = " + b.Preview).Append('\n');
                }

                return Result(false, TextContent(text.Length == 0 ? "No names are bound yet." : text.ToString().TrimEnd('\n')));
            }

            case "studio_table":
            {
                string table = Required("name");
                int rows = Math.Clamp(arguments["rows"]?.GetValue<int>() ?? 20, 1, 500);
                var batch = await _tools.Session.GetTableAsync(table).ConfigureAwait(false);
                if (batch is null)
                {
                    return Result(true, TextContent($"no table is bound to '{table}'; studio_names lists what is"));
                }

                var text = new StringBuilder();
                text.Append(string.Join(" | ", Enumerable.Range(0, batch.Schema.FieldsList.Count).Select(i => batch.Schema.FieldsList[i].Name))).Append('\n');
                foreach (var row in ArrowText.Rows(batch, rows))
                {
                    text.Append(string.Join(" | ", row)).Append('\n');
                }

                text.Append($"({Math.Min(rows, batch.Length)} of {batch.Length} rows)");
                return Result(false, TextContent(text.ToString()));
            }

            default:
                throw new ArgumentException($"unknown tool {name}");
        }
    }

    private static string Describe(StudioEditorState editor)
    {
        string where = editor.Path is null ? "never saved (it exists only in the editor)" : editor.Path;
        string selection = editor.Selection.Length == 0 ? "" : $", selection: \"{(editor.Selection.Length > 500 ? editor.Selection[..500] + "…" : editor.Selection)}\"";
        return $"Open {(editor.IsNotebook ? "notebook" : "file")}: {editor.Name}, {where}{(editor.HasUnsavedChanges ? ", with unsaved changes" : "")}; cursor at line {editor.CaretLine}, column {editor.CaretColumn}{selection}";
    }

    private static string Numbered(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            sb.Append((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(4)).Append('\t').Append(lines[i]).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    private static JsonObject TextContent(string text) => new() { ["type"] = "text", ["text"] = text.Length > 60_000 ? text[..60_000] + "\n… (cut)" : text };

    private static JsonObject Result(bool isError, params JsonObject[] content)
        => new() { ["content"] = new JsonArray([.. content]), ["isError"] = isError };

    private static JsonObject Error(JsonNode id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    /// <summary>
    /// <c>sinew-studio --mcp-bridge port token</c>: an MCP stdio server for agents that relays every line to the
    /// Studio window listening on <paramref name="port"/>, and its answers back.
    /// </summary>
    public static int RunBridge(string port, string token)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, int.Parse(port, System.Globalization.CultureInfo.InvariantCulture));
            using var stream = client.GetStream();
            stream.Write(Encoding.ASCII.GetBytes(token + "\n"));
            using var stdin = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();
            var up = stdin.CopyToAsync(stream).ContinueWith(_ => client.Client.Shutdown(SocketShutdown.Send), TaskScheduler.Default);
            var down = stream.CopyToAsync(stdout);
            Task.WaitAny(up, down);
            down.Wait(TimeSpan.FromSeconds(5));
            return 0;
        }
        catch (Exception ex) when (ex is SocketException or IOException or FormatException or AggregateException)
        {
            Console.Error.WriteLine($"sinew-studio: cannot reach the Studio window: {ex.Message}");
            return 1;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        try
        {
            await _accepting.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
    }
}
