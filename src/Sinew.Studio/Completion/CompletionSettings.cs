namespace Sinew.Studio.Completion;

/// <summary>Where AI code completion comes from.</summary>
internal enum CompletionSource
{
    Off,

    /// <summary>The Claude API with the person's own API key.</summary>
    Claude,

    /// <summary>Any server with an OpenAI-compatible chat completions endpoint, such as Ollama or LM Studio.</summary>
    OpenAiCompatible,

    /// <summary>The connected ACP agent (Claude with the person's plan), in a session of its own.</summary>
    Agent,
}

/// <summary>AI completion settings, kept in settings.json next to the theme and the agent command.</summary>
internal sealed record CompletionSettings
{
    public const string DefaultClaudeModel = "claude-opus-5-5";
    public const string DefaultServer = "http://localhost:11434/v1";

    public CompletionSource Source { get; init; }

    /// <summary>The Claude API key; empty means the ANTHROPIC_API_KEY variable.</summary>
    public string ClaudeKey { get; init; } = "";

    public string ClaudeModel { get; init; } = DefaultClaudeModel;

    public string ServerUrl { get; init; } = DefaultServer;

    public string ServerModel { get; init; } = "";

    public string ServerKey { get; init; } = "";

    /// <summary>Suggest as you pause typing; otherwise only on Alt+\.</summary>
    public bool Automatic { get; init; } = true;

    /// <summary>How long typing must pause before a suggestion is asked for.</summary>
    public int DelayMs { get; init; } = 600;

    /// <summary>The key in use: the one saved, else ANTHROPIC_API_KEY.</summary>
    public string EffectiveClaudeKey => ClaudeKey.Length > 0 ? ClaudeKey : Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") ?? "";

    public static CompletionSettings Load() => new()
    {
        Source = Enum.TryParse(StudioSettings.Load("completion.source"), ignoreCase: true, out CompletionSource source) ? source : CompletionSource.Off,
        ClaudeKey = StudioSettings.Load("completion.claudeKey") ?? "",
        ClaudeModel = StudioSettings.Load("completion.claudeModel") is { Length: > 0 } model ? model : DefaultClaudeModel,
        ServerUrl = StudioSettings.Load("completion.serverUrl") is { Length: > 0 } url ? url : DefaultServer,
        ServerModel = StudioSettings.Load("completion.serverModel") ?? "",
        ServerKey = StudioSettings.Load("completion.serverKey") ?? "",
        Automatic = StudioSettings.Load("completion.automatic") is not "false",
        DelayMs = int.TryParse(StudioSettings.Load("completion.delayMs"), out int delay) ? Math.Clamp(delay, 150, 5000) : 600,
    };

    public void Save()
    {
        StudioSettings.Save("completion.source", Source.ToString());
        StudioSettings.Save("completion.claudeKey", ClaudeKey);
        StudioSettings.Save("completion.claudeModel", ClaudeModel);
        StudioSettings.Save("completion.serverUrl", ServerUrl);
        StudioSettings.Save("completion.serverModel", ServerModel);
        StudioSettings.Save("completion.serverKey", ServerKey);
        StudioSettings.Save("completion.automatic", Automatic ? "true" : "false");
        StudioSettings.Save("completion.delayMs", DelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Why completion cannot run with these settings, or null when it can.</summary>
    public string? Problem(bool agentConnected) => Source switch
    {
        CompletionSource.Off => "AI completion is off.",
        CompletionSource.Claude when EffectiveClaudeKey.Length == 0 => "Add a Claude API key, or set ANTHROPIC_API_KEY.",
        CompletionSource.OpenAiCompatible when !Uri.TryCreate(ServerUrl, UriKind.Absolute, out _) => "The server address is not a valid URL.",
        CompletionSource.OpenAiCompatible when ServerModel.Trim().Length == 0 => "Name the model the server should use.",
        CompletionSource.Agent when !agentConnected && !Agents.AgentSettings.IsConfigured => "Set up the AI agent first.",
        _ => null,
    };
}
