using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Sinew.Studio.Lsp;

namespace Sinew.Studio.Tests;

public sealed class LspConnectionTests
{
    [Fact]
    public async Task Sends_framed_requests_and_matches_responses_by_id()
    {
        await using var pair = new PipePair();
        await using var connection = new LspConnection(pair.ClientInput, pair.ClientOutput);
        var ct = TestContext.Current.CancellationToken;

        var response = connection.RequestAsync("textDocument/hover", new JsonObject { ["x"] = 1 }, ct);
        JsonNode request = await pair.ReadAsync(ct);
        Assert.Equal("textDocument/hover", request["method"]!.GetValue<string>());
        Assert.Equal(1, request["params"]!["x"]!.GetValue<int>());

        await pair.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = "ünïcode" }, ct);

        JsonNode? result = await response;
        Assert.Equal("ünïcode", result!.GetValue<string>());
    }

    [Fact]
    public async Task Raises_notifications_and_answers_server_requests()
    {
        await using var pair = new PipePair();
        await using var connection = new LspConnection(pair.ClientInput, pair.ClientOutput);
        var ct = TestContext.Current.CancellationToken;
        var notified = new TaskCompletionSource<string>();
        connection.NotificationReceived += (method, _) => notified.TrySetResult(method);

        await pair.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "textDocument/publishDiagnostics", ["params"] = new JsonObject() }, ct);
        Assert.Equal("textDocument/publishDiagnostics", await notified.Task.WaitAsync(ct));

        await pair.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "window/workDoneProgress/create" }, ct);
        JsonNode answer = await pair.ReadAsync(ct);
        Assert.Equal(7, answer["id"]!.GetValue<int>());
        Assert.Null(answer["result"]);
    }

    [Fact]
    public async Task Fails_pending_requests_when_the_server_stops()
    {
        var pair = new PipePair();
        await using var connection = new LspConnection(pair.ClientInput, pair.ClientOutput);
        var ct = TestContext.Current.CancellationToken;

        var response = connection.RequestAsync("shutdown", null, ct);
        await pair.ReadAsync(ct);
        await pair.DisposeAsync();

        await Assert.ThrowsAsync<IOException>(() => response);
        Assert.True(connection.IsClosed);
    }

    [Fact]
    public async Task Turns_error_responses_into_exceptions()
    {
        await using var pair = new PipePair();
        await using var connection = new LspConnection(pair.ClientInput, pair.ClientOutput);
        var ct = TestContext.Current.CancellationToken;

        var response = connection.RequestAsync("nope", null, ct);
        JsonNode request = await pair.ReadAsync(ct);
        await pair.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "unknown method" } }, ct);

        var error = await Assert.ThrowsAsync<LspException>(() => response);
        Assert.Equal("unknown method", error.Message);
    }

    /// <summary>Two pipes standing in for a language server's standard input and output.</summary>
    private sealed class PipePair : IAsyncDisposable
    {
        private readonly AnonymousPipeServerStream _toClient = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _fromClient = new(PipeDirection.In);

        public PipePair()
        {
            ClientInput = new AnonymousPipeClientStream(PipeDirection.In, _toClient.ClientSafePipeHandle);
            ClientOutput = new AnonymousPipeClientStream(PipeDirection.Out, _fromClient.ClientSafePipeHandle);
        }

        public Stream ClientInput { get; }

        public Stream ClientOutput { get; }

        public async Task WriteAsync(JsonNode message, CancellationToken cancellationToken)
        {
            byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
            await _toClient.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), cancellationToken);
            await _toClient.WriteAsync(body, cancellationToken);
            await _toClient.FlushAsync(cancellationToken);
        }

        public async Task<JsonNode> ReadAsync(CancellationToken cancellationToken)
        {
            var header = new StringBuilder();
            byte[] one = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await _fromClient.ReadExactlyAsync(one, cancellationToken);
                header.Append((char)one[0]);
            }

            string line = header.ToString().Split("\r\n")[0];
            int length = int.Parse(line["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            byte[] body = new byte[length];
            await _fromClient.ReadExactlyAsync(body, cancellationToken);
            return JsonNode.Parse(body)!;
        }

        public async ValueTask DisposeAsync()
        {
            await _toClient.DisposeAsync();
            await _fromClient.DisposeAsync();
        }
    }
}
