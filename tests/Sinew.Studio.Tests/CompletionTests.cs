using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Sinew.Studio.Completion;

namespace Sinew.Studio.Tests;

public sealed class CompletionTests
{
    [Theory]
    [InlineData("sum(b)", "x = ", "", "sum(b)")]
    [InlineData("```sinew\nsum(b)\n```", "x = ", "", "sum(b)")]
    [InlineData("x = sum(b)", "x = ", "", "sum(b)")]
    [InlineData("sum(b)\nshow x", "x = ", "\nshow x\n", "sum(b)")]
    [InlineData("  \n", "x = ", "", "")]
    [InlineData("<CURSOR>sum(b)", "x = ", "", "sum(b)")]
    public void Replies_are_cleaned_to_what_to_insert(string reply, string prefix, string suffix, string expected)
        => Assert.Equal(expected, CompletionPrompt.Clean(reply, prefix, suffix));

    [Fact]
    public void The_prompt_marks_the_cursor_and_lists_the_names()
    {
        string user = CompletionPrompt.User(new CompletionRequest("a.snw", "x = 1\ny = ", "\nshow y", "x: number"));

        Assert.Contains("x = 1\ny = <CURSOR>\nshow y", user, StringComparison.Ordinal);
        Assert.Contains("x: number", user, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_say_what_is_missing()
    {
        Assert.NotNull(new CompletionSettings { Source = CompletionSource.OpenAiCompatible, ServerModel = "" }.Problem(false));
        Assert.Null(new CompletionSettings { Source = CompletionSource.OpenAiCompatible, ServerModel = "coder" }.Problem(false));
        Assert.NotNull(new CompletionSettings { Source = CompletionSource.Off }.Problem(true));
    }

    [Fact]
    public async Task An_openai_compatible_server_is_asked_for_chat_completions()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string? body = null;
        string? auth = null;
        var token = TestContext.Current.CancellationToken;
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            using var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.UTF8);
            int length = 0;
            while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
            {
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    length = int.Parse(header[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                {
                    auth = header[14..].Trim();
                }
            }

            var buffer = new char[length];
            int read = 0;
            while (read < length)
            {
                read += await reader.ReadAsync(buffer.AsMemory(read), token);
            }

            body = new string(buffer);
            string answer = new JsonObject { ["choices"] = new JsonArray((JsonNode)new JsonObject { ["message"] = new JsonObject { ["content"] = "sum(b)" } }) }.ToJsonString();
            byte[] bytes = Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\nConnection: close\r\n\r\n{answer}");
            await stream.WriteAsync(bytes, token);
        }, token);

        var provider = new ServerCompletionProvider($"http://127.0.0.1:{port}/v1/", "coder", "secret");
        string suggestion = await provider.CompleteAsync(new CompletionRequest("a.snw", "x = ", "", ""), TestContext.Current.CancellationToken);
        await serving;
        listener.Stop();

        Assert.Equal("sum(b)", suggestion);
        Assert.Equal("Bearer secret", auth);
        var sent = JsonNode.Parse(body!)!;
        Assert.Equal("coder", sent["model"]!.GetValue<string>());
        Assert.Equal("system", sent["messages"]![0]!["role"]!.GetValue<string>());
        Assert.Contains("x = <CURSOR>", sent["messages"]![1]!["content"]!.GetValue<string>(), StringComparison.Ordinal);
    }
}
