using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Sinew.Studio.Agents;

namespace Sinew.Studio.Views;

/// <summary>
/// The Agent pane: a chat with an AI agent over the Agent Client Protocol. Claude is the default, through the
/// claude-agent-acp adapter, which uses the person's own Claude sign-in and plan limits. The agent gets the Sinew
/// MCP server, so it can run Sinew in its own session, and it reads and edits the file open in the editor
/// through Studio, after asking.
/// </summary>
internal sealed class AgentView : DockPanel
{
    private readonly Border _setup;
    private readonly TextBlock _setupText;
    private readonly TextBlock _status;
    private readonly StackPanel _items = new() { Spacing = 10, Margin = new Thickness(10, 4, 10, 10) };
    private readonly ScrollViewer _scroller;
    private readonly TextBox _prompt;
    private readonly Button _send;
    private readonly Button _stop;
    private readonly CheckBox _includeFile;
    private readonly Dictionary<string, (Border Box, TextBlock Title, SelectableTextBlock Detail)> _tools = new(StringComparer.Ordinal);
    private SelectableTextBlock? _reply;
    private bool _replyIsThought;
    private TaskCompletionSource<string?>? _permission;
    private StackPanel? _permissionCard;

    public AgentView()
    {
        _status = new TextBlock { FontSize = 12, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var settings = Ui.Flat("Settings", "AI agent settings: which agent, connect and disconnect");
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        SetDock(settings, Avalonia.Controls.Dock.Right);
        var header = new Border { Classes = { "pane-bar" }, Child = new DockPanel { Children = { settings, _status } } };
        SetDock(header, Avalonia.Controls.Dock.Top);
        Children.Add(header);

        // Shown when no agent is set up yet, or when starting it failed: the way to the AI agent settings.
        _setupText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var openSettings = new Button { Content = "Open AI agent settings", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Left };
        openSettings.Click += (_, _) => SettingsRequested?.Invoke();
        _setup = new Border
        {
            Classes = { "card" },
            Margin = new Thickness(10, 10, 10, 0),
            Child = new StackPanel { Spacing = 10, Children = { _setupText, openSettings } },
        };
        SetDock(_setup, Avalonia.Controls.Dock.Top);
        Children.Add(_setup);

        _prompt = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 140,
            PlaceholderText = "Ask the agent. Enter sends, Shift+Enter starts a new line.",
        };
        _prompt.AddHandler(KeyDownEvent, OnPromptKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _send = new Button { Content = "Send", IsEnabled = false, Classes = { "primary" } };
        _send.Click += async (_, _) => await SendAsync();
        _stop = new Button { Content = "Stop", IsEnabled = false, Classes = { "small" } };
        _stop.Click += async (_, _) => await StopAsync();
        _includeFile = new CheckBox { Content = "Include the open file", IsChecked = true, FontSize = 12, Margin = new Thickness(6, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(_send);
        buttons.Children.Add(_stop);
        buttons.Children.Add(_includeFile);
        var bottom = new StackPanel { Spacing = 6, Margin = new Thickness(8) };
        bottom.Children.Add(_prompt);
        bottom.Children.Add(buttons);
        SetDock(bottom, Avalonia.Controls.Dock.Bottom);
        Children.Add(bottom);

        _scroller = new ScrollViewer { Content = _items, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Children.Add(_scroller);        Refresh();
    }

    private StudioMcpServer? _mcp;

    /// <summary>The console session the agent's studio_* tools work on; set by the window.</summary>
    public IStudioTools? Tools { get; set; }

    /// <summary>The editor side of the agent's requests; set by the window.</summary>
    public IAgentHost? Host { get; set; }

    /// <summary>The folder the agent works in: the project folder, else the open file's folder.</summary>
    public Func<string>? Folder { get; set; }

    /// <summary>The file open in the editor, or null.</summary>
    public Func<StudioEditorState?>? OpenFile { get; set; }

    public AgentSession? Session { get; private set; }

    public bool IsBusy { get; private set; }

    /// <summary>Everything the pane shows, as text, for the smoke test.</summary>
    public string Transcript => string.Join("\n", _items.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

    /// <summary>The permission question waiting for an answer, or null.</summary>
    public AgentPermissionRequest? PendingPermission { get; private set; }

    public string StatusText => _status.Text ?? "";

    /// <summary>Why the last try to start the agent failed, or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Whether the pane shows the way to the AI agent settings (no agent set up, or it failed to start).</summary>
    public bool ShowsSetup => _setup.IsVisible;

    /// <summary>Raised when the person asks for the AI agent settings.</summary>
    public event Action? SettingsRequested;

    /// <summary>Shows the pane as it stands: the setup card when needed, and the status line.</summary>
    public void Refresh()
    {
        bool configured = AgentSettings.IsConfigured;
        _setup.IsVisible = Session is null && (!configured || LastError is not null);
        _setupText.Text = LastError is { } error
            ? $"The agent could not start: {error}"
            : "No AI agent is set up yet. Choose one in Settings: Claude is the default, signed in with your own Claude account.";
        if (Session is null && !IsBusy)
        {
            SetStatus(configured ? "Ready. The agent starts when you send a message." : "Not set up.");
        }

        UpdateButtons();
    }

    /// <summary>Starts the agent and opens a session; false (with the reason in the status line) when it cannot.</summary>
    /// <param name="command">The command that starts the agent.</param>
    /// <param name="remember">Save the command in the settings once it works, as the Connect button does.</param>
    public async Task<bool> ConnectAsync(string command, bool remember = false)
    {
        if (Host is null || Folder is null)
        {
            return false;
        }

        command = command.Trim();
        SetStatus($"Starting {command}…");
        try
        {
            var servers = new List<AgentMcpServer>();
            if (Tools is not null)
            {
                _mcp ??= new StudioMcpServer(Tools);
                var (bridge, args) = _mcp.BridgeCommand;
                servers.Add(new AgentMcpServer("sinew-studio", bridge, args));
            }

            if (Lsp.SinewLocator.Find() is { } sinew)
            {
                servers.Add(new AgentMcpServer("sinew", sinew, ["mcp"]));
            }

            var session = await AgentSession.StartAsync(command, Folder(), servers, Host);
            session.TextReceived += (text, thought) => Dispatcher.UIThread.Post(() => AppendText(text, thought));
            session.ToolCallChanged += call => Dispatcher.UIThread.Post(() => ShowToolCall(call));
            session.Refused += path => Dispatcher.UIThread.Post(() => AppendNote($"Studio turned down {path}: the agent may only use files in {Folder()} and files open in Studio."));
            session.Closed += () => Dispatcher.UIThread.Post(() =>
            {
                if (Session == session)
                {
                    Session = null;
                    SetStatus("The agent stopped.");
                    UpdateButtons();
                }
            });
            Session = session;
            if (remember && Environment.GetEnvironmentVariable(AgentSettings.Variable) is null)
            {
                AgentSettings.SaveCommand(command);
            }

            LastError = null;
            SetStatus($"Connected to {session.AgentName} in {Folder()}");
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or AcpException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            LastError = ex.Message + (ex is System.ComponentModel.Win32Exception ? " The default agent needs Node.js (npx) on the PATH." : "");
            SetStatus("Could not start the agent.");
            return false;
        }
        finally
        {
            Refresh();
        }
    }

    public async Task DisconnectAsync()
    {
        if (Session is { } session)
        {
            Session = null;
            _permission?.TrySetResult(null);
            await session.DisposeAsync();
            if (_mcp is { } mcp)
            {
                _mcp = null;
                await mcp.DisposeAsync();
            }

            Refresh();
            SetStatus("Disconnected.");
        }
    }

    /// <summary>Sends the prompt box's text; returns the agent's stop reason, or null when nothing was sent.</summary>
    public async Task<string?> SendAsync(string? text = null)
    {
        text ??= _prompt.Text;
        if (IsBusy || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // A set-up agent starts with the first message.
        if (Session is null && AgentSettings.IsConfigured)
        {
            await ConnectAsync(AgentSettings.LoadCommand());
        }

        if (Session is not { } session)
        {
            Refresh();
            return null;
        }

        _prompt.Text = "";
        AddBubble(text.Trim());
        _reply = null;
        IsBusy = true;
        UpdateButtons();
        SetStatus("The agent is working… (Stop ends its turn)");
        try
        {
            var open = _includeFile.IsChecked == true ? OpenFile?.Invoke() : null;
            string[] files = open?.Path is { } file ? [file] : [];
            string reason = await session.PromptAsync(text.Trim(), files, open);
            SetStatus(reason switch
            {
                "end_turn" => $"Connected to {session.AgentName}",
                "cancelled" => "Stopped.",
                "refusal" => "The agent declined.",
                _ => $"The agent stopped: {reason.Replace('_', ' ')}",
            });
            return reason;
        }
        catch (Exception ex) when (ex is AcpException or IOException or InvalidOperationException)
        {
            SetStatus("The agent returned an error: " + ex.Message);
            return "error";
        }
        finally
        {
            IsBusy = false;
            _reply = null;
            UpdateButtons();
        }
    }

    private async Task StopAsync()
    {
        _permission?.TrySetResult(null);
        if (Session is { } session)
        {
            await session.CancelAsync();
        }
    }

    /// <summary>Shows the agent's question with its options and waits for the person to pick one.</summary>
    public Task<string?> AskPermissionAsync(AgentPermissionRequest request)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            _permission?.TrySetResult(null);
            _permission = answer;
            PendingPermission = request;
            var card = new StackPanel { Spacing = 4 };
            card.Children.Add(new TextBlock { Text = request.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (request.Detail is { } detail)
            {
                card.Children.Add(new SelectableTextBlock { Text = detail, FontFamily = NotebookView.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
            }

            var options = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var option in request.Options)
            {
                var button = new Button { Content = option.Name, Margin = new Thickness(0, 0, 6, 4), Classes = { option.Kind.StartsWith("allow", StringComparison.Ordinal) ? "primary" : "small" } };
                button.Click += (_, _) => AnswerPermission(option.Id);
                options.Children.Add(button);
            }

            card.Children.Add(options);
            _permissionCard = card;
            _items.Children.Add(new Border { Child = card, Classes = { "permission" } });
            _reply = null;
            ScrollToEnd();
            SetStatus("The agent is waiting for your answer.");
        });
        return answer.Task;
    }

    /// <summary>Answers the waiting permission question with the option <paramref name="optionId"/>.</summary>
    public void AnswerPermission(string? optionId)
    {
        if (_permission is not { } waiting || PendingPermission is not { } request)
        {
            return;
        }

        _permission = null;
        PendingPermission = null;
        if (_permissionCard is { } card)
        {
            card.Children[^1] = new TextBlock
            {
                Text = optionId is null ? "No answer" : "You chose: " + request.Options.FirstOrDefault(o => o.Id == optionId)?.Name,
                Classes = { "muted" },
                FontSize = 12,
            };
        }

        SetStatus("The agent is working…");
        waiting.TrySetResult(optionId);
    }

    private void AddBubble(string text)
    {
        _items.Children.Add(new Border
        {
            Child = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            Classes = { "user-message" },
            MaxWidth = 520,
        });
        ScrollToEnd();
    }

    private void AppendNote(string text)
    {
        _items.Children.Add(new TextBlock { Text = text, FontSize = 12, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        _reply = null;
        ScrollToEnd();
    }

    private void AppendText(string text, bool thought)
    {
        if (_reply is null || _replyIsThought != thought)
        {
            _reply = new SelectableTextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontStyle = thought ? FontStyle.Italic : FontStyle.Normal,
                LineHeight = 19,
            };
            if (thought)
            {
                _reply.Classes.Add("muted");
            }

            _replyIsThought = thought;
            _items.Children.Add(_reply);
        }

        _reply.Text += text;
        ScrollToEnd();
    }

    private void ShowToolCall(AgentToolCall call)
    {
        if (!_tools.TryGetValue(call.Id, out var row))
        {
            var title = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
            var detail = new SelectableTextBlock { FontFamily = NotebookView.Mono, FontSize = 11.5, TextWrapping = TextWrapping.NoWrap, IsVisible = false, MaxHeight = 240 };
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(title);
            panel.Children.Add(detail);
            var box = new Border { Child = panel, Classes = { "tool-call" } };
            row = (box, title, detail);
            _tools[call.Id] = row;
            _items.Children.Add(box);
            _reply = null;
        }

        string name = call.Title.Length > 0 ? call.Title : row.Title.Tag as string ?? "Tool";
        row.Title.Tag = name;
        string status = call.Status switch
        {
            "completed" => "✓",
            "failed" => "✗",
            "in_progress" => "…",
            "pending" => "…",
            _ => row.Title.Text?.Split(' ')[0] ?? "…",
        };
        row.Title.Text = $"{status} {name}";
        if (call.Detail is { } text)
        {
            row.Detail.Text = text.Length > 4000 ? text[..4000] + "\n…" : text;
            row.Detail.IsVisible = true;
        }

        ScrollToEnd();
    }

    private void ScrollToEnd() => Dispatcher.UIThread.Post(() => _scroller.ScrollToEnd(), DispatcherPriority.Background);

    private void SetStatus(string text) => _status.Text = text;

    private void UpdateButtons()
    {
        bool connected = Session is not null;
        _send.IsEnabled = (connected || AgentSettings.IsConfigured) && !IsBusy;
        _stop.IsEnabled = connected && IsBusy;
    }

    private async void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            await SendAsync();
        }
    }
}
