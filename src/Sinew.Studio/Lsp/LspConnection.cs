using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sinew.Studio.Lsp;

/// <summary>
/// JSON-RPC over a pair of streams, framed the way the Language Server Protocol frames it: a
/// Content-Length header, a blank line, then UTF-8 JSON.
/// </summary>
internal sealed class LspConnection : IAsyncDisposable
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly Task _reader;
    private int _nextId;

    /// <param name="input">What the server writes (its standard output).</param>
    /// <param name="output">What the server reads (its standard input).</param>
    public LspConnection(Stream input, Stream output)
    {
        _input = input;
        _output = output;
        _reader = Task.Run(ReadLoopAsync);
    }

    /// <summary>Raised on the reader thread for each notification from the server.</summary>
    public event Action<string, JsonNode?>? NotificationReceived;

    /// <summary>Raised once when the server's output ends.</summary>
    public event Action? Closed;

    public bool IsClosed { get; private set; }

    public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken = default)
    {
        if (IsClosed)
        {
            throw new IOException("the language server has stopped");
        }

        int id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        using var registration = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(id, out var pending))
            {
                pending.TrySetCanceled(cancellationToken);
            }
        });

        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, cancellationToken).ConfigureAwait(false);
        return await completion.Task.ConfigureAwait(false);
    }

    public Task NotifyAsync(string method, JsonNode? parameters, CancellationToken cancellationToken = default)
        => SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters }, cancellationToken);

    private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
        byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await _output.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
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
            while (await ReadMessageAsync().ConfigureAwait(false) is { } message)
            {
                await DispatchAsync(message).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or JsonException or InvalidOperationException)
        {
            // The server went away; the pending requests learn it below.
        }
        finally
        {
            IsClosed = true;
            foreach (var pending in _pending.Values)
            {
                pending.TrySetException(new IOException("the language server has stopped"));
            }

            _pending.Clear();
            Closed?.Invoke();
        }
    }

    private async Task DispatchAsync(JsonNode message)
    {
        string? method = message["method"]?.GetValue<string>();
        JsonNode? id = message["id"];
        if (method is null)
        {
            if (id is not null && id.GetValueKind() == JsonValueKind.Number && _pending.TryRemove(id.GetValue<int>(), out var completion))
            {
                if (message["error"] is { } error)
                {
                    completion.TrySetException(new LspException(error["message"]?.GetValue<string>() ?? "the language server returned an error"));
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

        // A request from the server (such as window/workDoneProgress/create): Studio has nothing to add.
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = null }, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<JsonNode?> ReadMessageAsync()
    {
        while (true)
        {
            int length = -1;
            while (await ReadHeaderLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0)
                {
                    break;
                }

                int colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    length = int.Parse(line[(colon + 1)..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            if (length < 0)
            {
                return null;
            }

            byte[] body = new byte[length];
            await _input.ReadExactlyAsync(body).ConfigureAwait(false);
            try
            {
                return JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                continue;
            }
        }
    }

    private async Task<string?> ReadHeaderLineAsync()
    {
        var bytes = new List<byte>();
        byte[] one = new byte[1];
        while (true)
        {
            int read = await _input.ReadAsync(one).ConfigureAwait(false);
            if (read == 0)
            {
                return bytes.Count == 0 ? null : Encoding.ASCII.GetString([.. bytes]);
            }

            if (one[0] == '\n')
            {
                return Encoding.ASCII.GetString([.. bytes]).TrimEnd('\r');
            }

            bytes.Add(one[0]);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _output.DisposeAsync().ConfigureAwait(false);
        await _input.DisposeAsync().ConfigureAwait(false);
        try
        {
            await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The reader is blocked on a stream that will not close; the process is going away anyway.
        }

        _writeLock.Dispose();
    }
}

/// <summary>An error the language server returned for a request.</summary>
internal sealed class LspException(string message) : Exception(message);
