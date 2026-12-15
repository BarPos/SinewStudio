using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sinew.Studio.Lsp;

/// <summary>
/// The client side of <c>sinew lsp</c>: Studio sends each open file as it changes and gets back errors,
/// completion, hover text and formatting, from the same server the VS Code extension uses.
/// </summary>
internal sealed class LanguageClient : IAsyncDisposable
{
    private readonly LspConnection _connection;
    private readonly Process? _process;
    private readonly Dictionary<string, int> _versions = new(StringComparer.Ordinal);

    internal LanguageClient(LspConnection connection, Process? process = null)
    {
        _connection = connection;
        _process = process;
        _connection.NotificationReceived += OnNotification;
    }

    /// <summary>Raised on a background thread when the server reports the problems of a file.</summary>
    public event Action<string, IReadOnlyList<LspDiagnostic>>? DiagnosticsPublished;

    public string? ServerVersion { get; private set; }

    public bool IsRunning => !_connection.IsClosed;

    /// <summary>Starts <c>sinew lsp</c> and initializes it for the folder <paramref name="rootPath"/>.</summary>
    public static async Task<LanguageClient> StartAsync(string sinewPath, string rootPath, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo(sinewPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = rootPath,
        };
        start.ArgumentList.Add("lsp");
        start.Environment["SINEW_NO_UPDATE_CHECK"] = "1";

        var process = Process.Start(start) ?? throw new IOException($"could not start {sinewPath}");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var client = new LanguageClient(new LspConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream), process);
        try
        {
            await client.InitializeAsync(rootPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return client;
    }

    public async Task InitializeAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        var result = await _connection.RequestAsync("initialize", new JsonObject
        {
            ["processId"] = Environment.ProcessId,
            ["clientInfo"] = new JsonObject { ["name"] = "Sinew Studio", ["version"] = StudioInfo.Version },
            ["rootUri"] = new Uri(Path.GetFullPath(rootPath)).AbsoluteUri,
            ["capabilities"] = new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["synchronization"] = new JsonObject { ["didSave"] = true },
                    ["completion"] = new JsonObject(),
                    ["hover"] = new JsonObject { ["contentFormat"] = new JsonArray("plaintext", "markdown") },
                    ["formatting"] = new JsonObject(),
                    ["publishDiagnostics"] = new JsonObject(),
                },
            },
        }, cancellationToken).ConfigureAwait(false);
        ServerVersion = result?["serverInfo"]?["version"]?.GetValue<string>();
        await _connection.NotifyAsync("initialized", new JsonObject(), cancellationToken).ConfigureAwait(false);
    }

    public Task OpenAsync(string uri, string text)
    {
        _versions[uri] = 1;
        return _connection.NotifyAsync("textDocument/didOpen", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "sinew", ["version"] = 1, ["text"] = text },
        });
    }

    public Task ChangeAsync(string uri, string text)
    {
        int version = _versions.TryGetValue(uri, out int v) ? v + 1 : 1;
        _versions[uri] = version;
        return _connection.NotifyAsync("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = version },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
        });
    }

    public Task SaveAsync(string uri, string text)
        => _connection.NotifyAsync("textDocument/didSave", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["text"] = text,
        });

    public Task CloseAsync(string uri)
    {
        _versions.Remove(uri);
        return _connection.NotifyAsync("textDocument/didClose", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri } });
    }

    public async Task<IReadOnlyList<LspCompletion>> CompleteAsync(string uri, LspPosition position, CancellationToken cancellationToken = default)
    {
        var result = await _connection.RequestAsync("textDocument/completion", At(uri, position), cancellationToken).ConfigureAwait(false);
        JsonArray? items = result switch
        {
            JsonArray array => array,
            JsonObject list => list["items"] as JsonArray,
            _ => null,
        };

        var completions = new List<LspCompletion>();
        foreach (var item in items ?? [])
        {
            if (item?["label"]?.GetValue<string>() is { } label)
            {
                completions.Add(new LspCompletion(
                    label,
                    item["kind"]?.GetValue<int>() ?? 1,
                    item["detail"]?.GetValue<string>(),
                    item["sortText"]?.GetValue<string>() ?? label));
            }
        }

        return completions;
    }

    public async Task<string?> HoverAsync(string uri, LspPosition position, CancellationToken cancellationToken = default)
    {
        var result = await _connection.RequestAsync("textDocument/hover", At(uri, position), cancellationToken).ConfigureAwait(false);
        string? text = result?["contents"] switch
        {
            JsonObject markup => markup["value"]?.GetValue<string>(),
            JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
            _ => null,
        };

        // The server wraps hover text in a Markdown code block; Studio shows it as plain text.
        return text?.Replace("```", "", StringComparison.Ordinal).Trim();
    }

    public async Task<IReadOnlyList<LspTextEdit>> FormatAsync(string uri, CancellationToken cancellationToken = default)
    {
        var result = await _connection.RequestAsync("textDocument/formatting", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["options"] = new JsonObject { ["tabSize"] = 2, ["insertSpaces"] = true },
        }, cancellationToken).ConfigureAwait(false);

        var edits = new List<LspTextEdit>();
        foreach (var edit in result as JsonArray ?? [])
        {
            if (edit?["range"] is { } range && edit["newText"]?.GetValue<string>() is { } newText)
            {
                edits.Add(new LspTextEdit(ReadRange(range), newText));
            }
        }

        return edits;
    }

    private void OnNotification(string method, JsonNode? parameters)
    {
        if (method != "textDocument/publishDiagnostics" || parameters?["uri"]?.GetValue<string>() is not { } uri)
        {
            return;
        }

        var diagnostics = new List<LspDiagnostic>();
        foreach (var d in parameters["diagnostics"] as JsonArray ?? [])
        {
            if (d?["range"] is { } range)
            {
                diagnostics.Add(new LspDiagnostic(
                    ReadRange(range),
                    (LspSeverity)(d["severity"]?.GetValue<int>() ?? 1),
                    d["message"]?.GetValue<string>() ?? ""));
            }
        }

        DiagnosticsPublished?.Invoke(uri, diagnostics);
    }

    private static JsonObject At(string uri, LspPosition position) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = uri },
        ["position"] = new JsonObject { ["line"] = position.Line, ["character"] = position.Character },
    };

    private static LspRange ReadRange(JsonNode range) => new(ReadPosition(range["start"]!), ReadPosition(range["end"]!));

    private static LspPosition ReadPosition(JsonNode position)
        => new(position["line"]!.GetValue<int>(), position["character"]!.GetValue<int>());

    public async ValueTask DisposeAsync()
    {
        if (!_connection.IsClosed)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _connection.RequestAsync("shutdown", null, timeout.Token).ConfigureAwait(false);
                await _connection.NotifyAsync("exit", null, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or LspException or ObjectDisposedException)
            {
                // Stopping anyway.
            }
        }

        if (_process is not null)
        {
            if (!_process.WaitForExit(2000))
            {
                _process.Kill(entireProcessTree: true);
            }

            _process.Dispose();
        }

        await _connection.DisposeAsync().ConfigureAwait(false);
    }
}
