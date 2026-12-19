using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Sinew.Studio.Completion;

/// <summary>A source of AI code completions.</summary>
internal interface ICompletionProvider
{
    /// <summary>The text to insert at the cursor, or "" for none.</summary>
    Task<string> CompleteAsync(CompletionRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Completions from the Claude API (Messages API), with the person's own key. Studio is a Native AOT program and the
/// Anthropic .NET SDK serializes JSON by reflection, which Native AOT does not allow, so this calls the HTTP API
/// directly with JSON built by hand.
/// </summary>
internal sealed class ClaudeCompletionProvider(string apiKey, string model, string? baseUrl = null) : ICompletionProvider
{
    public const string ApiVersion = "2023-06-01";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public async Task<string> CompleteAsync(CompletionRequest request, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 4096,
            // Suggestions have to keep up with typing: the least thinking the model allows.
            ["output_config"] = new JsonObject { ["effort"] = "low" },
            ["system"] = CompletionPrompt.System,
            ["messages"] = new JsonArray((JsonNode)new JsonObject { ["role"] = "user", ["content"] = CompletionPrompt.User(request) }),
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, (baseUrl ?? "https://api.anthropic.com").TrimEnd('/') + "/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("x-api-key", apiKey);
        message.Headers.Add("anthropic-version", ApiVersion);

        using var response = await Http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var reply = JsonNode.Parse(json);
        if (!response.IsSuccessStatusCode)
        {
            string detail = reply?["error"]?["message"]?.GetValue<string>() ?? json;
            throw new HttpRequestException($"the Claude API answered {(int)response.StatusCode}: {(detail.Length > 300 ? detail[..300] : detail)}");
        }

        if (reply?["stop_reason"]?.GetValue<string>() == "refusal")
        {
            return "";
        }

        var text = new StringBuilder();
        foreach (var block in reply?["content"] as JsonArray ?? [])
        {
            if (block?["type"]?.GetValue<string>() == "text")
            {
                text.Append(block["text"]?.GetValue<string>());
            }
        }

        return CompletionPrompt.Clean(text.ToString(), request.Prefix, request.Suffix);
    }
}

/// <summary>Completions from a server with an OpenAI-compatible chat completions endpoint (Ollama, LM Studio, vLLM and others).</summary>
internal sealed class ServerCompletionProvider(string baseUrl, string model, string apiKey) : ICompletionProvider
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public async Task<string> CompleteAsync(CompletionRequest request, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 256,
            ["stream"] = false,
            ["messages"] = new JsonArray(
                (JsonNode)new JsonObject { ["role"] = "system", ["content"] = CompletionPrompt.System },
                (JsonNode)new JsonObject { ["role"] = "user", ["content"] = CompletionPrompt.User(request) }),
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (apiKey.Length > 0)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await Http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string detail = JsonNode.Parse(json)?["error"]?["message"]?.GetValue<string>() ?? json;
            throw new HttpRequestException($"the server answered {(int)response.StatusCode}: {(detail.Length > 300 ? detail[..300] : detail)}");
        }

        string reply = JsonNode.Parse(json)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
        return CompletionPrompt.Clean(reply, request.Prefix, request.Suffix);
    }
}

/// <summary>Completions from the connected ACP agent (Claude with the person's plan), in a session apart from the chat.</summary>
internal sealed class AgentCompletionProvider(Func<Task<Agents.AgentSession?>> session) : ICompletionProvider
{
    public async Task<string> CompleteAsync(CompletionRequest request, CancellationToken cancellationToken)
    {
        var agent = await session().ConfigureAwait(false) ?? throw new InvalidOperationException("the AI agent is not connected");
        string reply = await agent.CompleteAsync(CompletionPrompt.Single(request), cancellationToken).ConfigureAwait(false);
        return CompletionPrompt.Clean(reply, request.Prefix, request.Suffix);
    }
}
