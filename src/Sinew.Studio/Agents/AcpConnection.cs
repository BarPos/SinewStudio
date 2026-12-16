using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sinew.Studio.Agents;

/// <summary>An error an agent returned for a request.</summary>
internal sealed class AcpException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// JSON-RPC 2.0 over an agent's standard input and output, one message per line, as the Agent Client Protocol
/// uses it. Both sides send requests: Studio asks the agent to start sessions and answer prompts, and the agent asks
/// Studio for permission and for files.
/// </summary>
internal sealed class AcpConnection : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly StreamReader _input;
    private readonly Stream _output;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly Func<string, JsonNode?, Task<JsonNode?>> _handleRequest;
    private readonly Task _reader;
    private long _nextId;

    /// <param name="fromAgent">The agent's standard output.</param>
    /// <param name="toAgent">The agent's standard input.</param>
    /// <param name="handleRequest">Answers a request from the agent; throw <see cref="AcpException"/> to answer with an error.</param>
    public AcpConnection(Stream fromAgent, Stream toAgent, Func<string, JsonNode?, Task<JsonNode?>> handleRequest)
    {
        _input = new StreamReader(fromAgent, new UTF8Encoding(false));
        _output = toAgent;
        _handleRequest = handleRequest;
        _reader = Task.Run(ReadLoopAsync);
    }

    /// <summary>Raised on the reader thread for each notification from the agent.</summary>
    public event Action<string, JsonNode?>? NotificationReceived;

    /// <summary>Raised once when the agent's output ends.</summary>
    public event Action? Closed;

    public bool IsClosed { get; private set; }

    public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken = default)
    {
        if (IsClosed)
        {
            throw new IOException("the agent has stopped");
        }

        long id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        using var registration = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(id, out var pending))
            {
                pending.TrySetCanceled(cancellationToken);
            }
        });

        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }).ConfigureAwait(false);
        return await completion.Task.ConfigureAwait(false);
    }

    public Task NotifyAsync(string method, JsonNode? parameters)
        => SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

    private async Task SendAsync(JsonObject message)
    {
        byte[] line = Encoding.UTF8.GetBytes(message.ToJsonString(Json) + "\n");
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(line).ConfigureAwait(false);
            await _output.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _input.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Trim().Length == 0)
                {
                    continue;
                }

                JsonNode? message;
                try
                {
                    message = JsonNode.Parse(line);
                }
                catch (JsonException)
                {
                    continue; // an agent's stray log line on stdout
                }

                if (message is JsonObject request)
                {
                    Dispatch(request);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The agent went away; the pending requests learn it below.
        }
        finally
        {
            IsClosed = true;
            foreach (var pending in _pending.Values)
            {
                pending.TrySetException(new IOException("the agent has stopped"));
            }

            _pending.Clear();
            Closed?.Invoke();
        }
    }

    private void Dispatch(JsonObject message)
    {
        string? method = message["method"]?.GetValue<string>();
        JsonNode? id = message["id"];
        if (method is null)
        {
            if (id is not null && id.GetValueKind() == JsonValueKind.Number && _pending.TryRemove(id.GetValue<long>(), out var completion))
            {
                if (message["error"] is { } error)
                {
                    completion.TrySetException(new AcpException(error["code"]?.GetValue<int>() ?? -32603, error["message"]?.GetValue<string>() ?? "the agent returned an error"));
                }
                else
                {
                    completion.TrySetResult(message["result"]?.DeepClone());
                }
            }

            return;
        }

        if (id is null)
        {
            NotificationReceived?.Invoke(method, message["params"]?.DeepClone());
            return;
        }

        // Requests are answered off the reader thread: a permission question waits for the user.
        var parameters = message["params"]?.DeepClone();
        var requestId = id.DeepClone();
        _ = Task.Run(async () =>
        {
            JsonObject response;
            try
            {
                var result = await _handleRequest(method, parameters).ConfigureAwait(false);
                response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = requestId, ["result"] = result ?? new JsonObject() };
            }
            catch (AcpException ex)
            {
                response = Error(requestId, ex.Code, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                response = Error(requestId, -32603, ex.Message);
            }

            try
            {
                await SendAsync(response).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // the agent stopped while Studio was answering
            }
        });
    }

    private static JsonObject Error(JsonNode id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    public async ValueTask DisposeAsync()
    {
        _input.Dispose();
        await _output.DisposeAsync().ConfigureAwait(false);
        try
        {
            await _reader.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        _writeLock.Dispose();
    }
}
