using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Agents;
using Sinew.Studio.Completion;

namespace Sinew.Studio.Views;

/// <summary>
/// Studio's settings, in sections: General (the theme), AI agent (the command that starts the agent, and
/// connecting to it) and AI completion (where suggestions in the editor come from). The Agent pane opens the AI
/// agent section when no agent is set up or connecting fails.
/// </summary>
internal sealed class SettingsWindow : Window
{
    public const string General = "General";
    public const string Agent = "AI agent";
    public const string Completion = "AI completion";
    public const string Updates = "Updates";
    public const string Keyboard = "Keyboard";

    /// <summary>Every command with Studio's own keys, before any keymap.</summary>
    public Func<IReadOnlyList<Palette.StudioCommand>>? DefaultCommands { get; set; }

    /// <summary>Raised when the keymap or a key was changed and saved.</summary>
    public event Action? KeysChanged;

    /// <summary>Looks for a new version now, as Check now does.</summary>
    public Func<Task<Sinew.Studio.Updates.StudioRelease?>>? CheckForUpdates { get; set; }

    /// <summary>Raised when the AI completion settings were saved.</summary>
    public event Action? CompletionChanged;

    /// <summary>Tries completion settings on a small example; returns what came back, or throws.</summary>
    public Func<CompletionSettings, Task<string>>? TryCompletion { get; set; }

    private readonly ListBox _sections;
    private readonly ContentControl _page = new();
    private readonly AgentView _agentPane;
    private readonly TextBox _command;
    private readonly TextBlock _agentStatus;
    private readonly Button _connect;

    public SettingsWindow(AgentView agentPane, string section = General)
    {
        _agentPane = agentPane;
        Title = "Settings - Sinew Studio";
        Width = 720;
        Height = 460;
        MinWidth = 560;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _command = new TextBox { Text = AgentSettings.LoadCommand(), Classes = { "mono" }, FontSize = 12.5 };
        _agentStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Classes = { "muted" } };
        _connect = new Button { Classes = { "primary" } };
        _connect.Click += async (_, _) => await ConnectOrDisconnectAsync();

        _sections = new ListBox
        {
            ItemsSource = new[] { General, Keyboard, Agent, Completion, Updates },
            SelectedItem = section,
            Width = 170,
            Margin = new Thickness(8),
        };
        _sections.SelectionChanged += (_, _) => ShowSection(_sections.SelectedItem as string ?? General);
        var side = new Border
        {
            Background = Application.Current?.FindResource("StudioWorkbenchBrush") as IBrush,
            BorderBrush = Application.Current?.FindResource("StudioBorderBrush") as IBrush,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = _sections,
        };
        DockPanel.SetDock(side, Avalonia.Controls.Dock.Left);
        Content = new DockPanel { Children = { side, new ScrollViewer { Content = _page, Padding = new Thickness(24, 20) } } };
        ShowSection(section);
    }

    /// <summary>The section on show.</summary>
    public string Section => _sections.SelectedItem as string ?? General;

    /// <summary>The agent command in the box.</summary>
    public string Command
    {
        get => _command.Text ?? "";
        set => _command.Text = value;
    }

    /// <summary>Shows <paramref name="section"/>.</summary>
    public void ShowSection(string section)
    {
        if (!Equals(_sections.SelectedItem, section))
        {
            _sections.SelectedItem = section;
        }

        // The AI agent page reuses these controls; a page built before still holds them.
        foreach (Control shared in new Control[] { _command, _connect, _agentStatus })
        {
            if (shared.Parent is Panel parent)
            {
                parent.Children.Remove(shared);
            }
        }

        _page.Content = section switch
        {
            Agent => AgentPage(),
            Completion => CompletionPage(),
            Updates => UpdatesPage(),
            Keyboard => KeyboardPage(),
            _ => GeneralPage(),
        };
    }

    private Control GeneralPage()
    {
        var themes = new StackPanel { Spacing = 6 };
        foreach (var (value, label) in StudioThemes.All.Select(t => (t.Id, t.Label)).Prepend(("system", "Follow the system")))
        {
            var radio = new RadioButton { Content = label, GroupName = "theme", IsChecked = StudioSettings.Chosen == value };
            radio.IsCheckedChanged += (_, _) =>
            {
                if (radio.IsChecked == true)
                {
                    StudioSettings.ApplyTheme(value);
                }
            };
            themes.Children.Add(radio);
        }

        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("General"),
                new TextBlock { Text = "Theme", FontWeight = FontWeight.SemiBold },
                themes,
            },
        };
    }

    private Control UpdatesPage()
    {
        var settings = Sinew.Studio.Updates.UpdateSettings.Load();
        var automatic = new CheckBox { Content = "Look for a new version when Studio starts (at most once a day)", IsChecked = settings.Automatic };
        var preReleases = new CheckBox { Content = "Include pre-releases (every release before v1.0 is one)", IsChecked = settings.PreReleases };
        void Save() => (Sinew.Studio.Updates.UpdateSettings.Load() with
        {
            Automatic = automatic.IsChecked == true,
            PreReleases = preReleases.IsChecked == true,
        }).Save();
        automatic.IsCheckedChanged += (_, _) => Save();
        preReleases.IsCheckedChanged += (_, _) => Save();

        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Classes = { "muted" } };
        var check = new Button { Content = "Check now", Classes = { "primary" } };
        check.Click += async (_, _) =>
        {
            if (CheckForUpdates is null)
            {
                return;
            }

            check.IsEnabled = false;
            result.Text = "Looking…";
            var release = await CheckForUpdates();
            result.Text = release is null ? "No newer version (or GitHub could not be reached; the status bar says which)." : $"Sinew Studio {release.Number} is out.";
            check.IsEnabled = true;
        };

        var unignore = new Button { Content = $"Offer {settings.Ignored} again", IsVisible = settings.Ignored is not null };
        unignore.Click += (_, _) =>
        {
            (Sinew.Studio.Updates.UpdateSettings.Load() with { Ignored = null }).Save();
            unignore.IsVisible = false;
        };

        var installation = Sinew.Studio.Updates.Installation.Current;
        string how = installation.Kind switch
        {
            Sinew.Studio.Updates.InstallKind.WindowsInstaller => "Installed with the MSI: an update downloads the new MSI, checks it, installs it and opens Studio again.",
            Sinew.Studio.Updates.InstallKind.MacApp => "Installed from the disk image: an update downloads the new one, checks it, replaces this app and opens it again.",
            _ => "Not installed with the MSI or the disk image (a zip, Linux or a build from source): an update opens the release page to download it.",
        };

        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("Updates"),
                new TextBlock { Text = $"This is Sinew Studio {StudioInfo.Version}, with the Sinew engine {StudioInfo.EngineVersion}.", TextWrapping = TextWrapping.Wrap },
                automatic,
                preReleases,
                new TextBlock { Text = how, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Classes = { "muted" } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { check, unignore } },
                result,
            },
        };
    }

    private Control AgentPage()
    {
        UpdateAgentStatus();
        var useClaude = Ui.Flat("Use Claude (the default)", AgentSettings.DefaultCommand);
        useClaude.Click += (_, _) => _command.Text = AgentSettings.DefaultCommand;
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("AI agent"),
                new TextBlock
                {
                    Text = "The Agent pane chats with an AI agent that speaks the Agent Client Protocol. Claude is the default: it runs through npx (Node.js), signs in with your own Claude account, and its use counts against your plan. Any other ACP agent works by its command.",
                    TextWrapping = TextWrapping.Wrap,
                    Classes = { "hint" },
                },
                new TextBlock { Text = "Command that starts the agent", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) },
                _command,
                useClaude,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0), Children = { _connect } },
                _agentStatus,
                new TextBlock
                {
                    Text = "The agent works in the project folder (or the open file's folder). It may change files in the project folder, or only the open file when no folder is open, and it asks before it edits.",
                    TextWrapping = TextWrapping.Wrap,
                    Classes = { "hint" },
                    Margin = new Thickness(0, 8, 0, 0),
                },
            },
        };
    }

    private Control CompletionPage()
    {
        var current = CompletionSettings.Load();
        var sources = new (CompletionSource Source, string Label, string Hint)[]
        {
            (CompletionSource.Off, "Off", ""),
            (CompletionSource.Claude, "Claude API", "Fast suggestions from the Claude API with your own API key (from the Claude Console), billed to that key. Without a key here, Studio uses the ANTHROPIC_API_KEY variable."),
            (CompletionSource.OpenAiCompatible, "A local or OpenAI-compatible server", "Any server with an OpenAI-compatible chat completions endpoint: Ollama (http://localhost:11434/v1), LM Studio, vLLM, or a hosted service."),
            (CompletionSource.Agent, "Your Claude plan, through the AI agent", "No key: suggestions come from the agent set up in the AI agent section, in a session apart from the chat, and count against your plan. Each takes a few seconds, so ask with Alt+\\ rather than as you type."),
        };
        var claudeKey = new TextBox { Text = current.ClaudeKey, PasswordChar = '•', PlaceholderText = "sk-ant-… (empty: ANTHROPIC_API_KEY)", Classes = { "mono" } };
        var claudeModel = new TextBox { Text = current.ClaudeModel, Classes = { "mono" } };
        var serverUrl = new TextBox { Text = current.ServerUrl, Classes = { "mono" } };
        var serverModel = new TextBox { Text = current.ServerModel, PlaceholderText = "such as qwen2.5-coder:7b", Classes = { "mono" } };
        var serverKey = new TextBox { Text = current.ServerKey, PasswordChar = '•', PlaceholderText = "only if the server needs one", Classes = { "mono" } };
        var automatic = new CheckBox { Content = "Suggest as I pause typing (otherwise only on Alt+\\)", IsChecked = current.Automatic };
        var delay = new NumericUpDown { Value = current.DelayMs, Minimum = 150, Maximum = 5000, Increment = 50, Width = 140, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Left };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Classes = { "muted" } };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "hint" } };
        var claudePanel = Fields(("API key", claudeKey), ("Model", claudeModel));
        var serverPanel = Fields(("Server address", serverUrl), ("Model", serverModel), ("API key", serverKey));
        var radios = new StackPanel { Spacing = 6 };
        CompletionSource chosen = current.Source;

        CompletionSettings Read() => new()
        {
            Source = chosen,
            ClaudeKey = claudeKey.Text?.Trim() ?? "",
            ClaudeModel = claudeModel.Text?.Trim() is { Length: > 0 } model ? model : CompletionSettings.DefaultClaudeModel,
            ServerUrl = serverUrl.Text?.Trim() is { Length: > 0 } url ? url : CompletionSettings.DefaultServer,
            ServerModel = serverModel.Text?.Trim() ?? "",
            ServerKey = serverKey.Text?.Trim() ?? "",
            Automatic = automatic.IsChecked == true,
            DelayMs = (int)(delay.Value ?? 600),
        };

        void Update()
        {
            claudePanel.IsVisible = chosen == CompletionSource.Claude;
            serverPanel.IsVisible = chosen == CompletionSource.OpenAiCompatible;
            hint.Text = sources.First(s => s.Source == chosen).Hint;
            hint.IsVisible = hint.Text.Length > 0;
            status.Text = Read().Problem(_agentPane.Session is not null) ?? "Ready.";
        }

        foreach (var (source, label, _) in sources)
        {
            var radio = new RadioButton { Content = label, GroupName = "completion", IsChecked = source == chosen };
            radio.IsCheckedChanged += (_, _) =>
            {
                if (radio.IsChecked == true)
                {
                    chosen = source;
                    Update();
                }
            };
            radios.Children.Add(radio);
        }

        var save = new Button { Content = "Save", Classes = { "primary" } };
        save.Click += (_, _) =>
        {
            Read().Save();
            CompletionChanged?.Invoke();
            Update();
            status.Text = "Saved. " + status.Text;
        };
        var tryIt = new Button { Content = "Try it" };
        tryIt.Click += async (_, _) =>
        {
            if (TryCompletion is null || Read().Problem(_agentPane.Session is not null) is { } problem)
            {
                Update();
                return;
            }

            tryIt.IsEnabled = false;
            status.Text = "Asking for a suggestion…";
            try
            {
                string suggestion = await TryCompletion(Read());
                status.Text = suggestion.Length == 0 ? "It answered, with no suggestion." : "It suggested: " + suggestion.Replace('\n', ' ');
            }
            catch (Exception ex)
            {
                status.Text = "It failed: " + ex.Message;
            }
            finally
            {
                tryIt.IsEnabled = true;
            }
        };

        Update();
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("AI completion"),
                new TextBlock
                {
                    Text = "Suggestions appear in grey after the cursor. Tab accepts one, Esc hides it, Alt+\\ asks for one now.",
                    TextWrapping = TextWrapping.Wrap,
                    Classes = { "hint" },
                },
                new TextBlock { Text = "Where suggestions come from", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) },
                radios,
                hint,
                claudePanel,
                serverPanel,
                automatic,
                new TextBlock { Text = "Pause before asking (milliseconds)", FontWeight = FontWeight.SemiBold },
                delay,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0), Children = { save, tryIt } },
                status,
                new TextBlock
                {
                    Text = "Keys are kept in Studio's settings file on this computer.",
                    TextWrapping = TextWrapping.Wrap,
                    Classes = { "hint" },
                },
            },
        };
    }

    private static StackPanel Fields(params (string Label, Control Box)[] fields)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var (label, box) in fields)
        {
            panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold });
            panel.Children.Add(box);
        }

        return panel;
    }

    /// <summary>The keys of the keyboard page, by command label, for the smoke test.</summary>
    internal Dictionary<string, TextBox> KeyBoxes { get; } = new(StringComparer.Ordinal);

    private Control KeyboardPage()
    {
        KeyBoxes.Clear();
        var commands = DefaultCommands?.Invoke() ?? [];
        var presets = new ComboBox { ItemsSource = Keymaps.Keymap.Presets, SelectedItem = Keymaps.Keymap.LoadPreset(), MinWidth = 200 };
        var rows = new StackPanel { Spacing = 2 };
        var clashes = new TextBlock { Classes = { "hint" }, TextWrapping = TextWrapping.Wrap, Foreground = Application.Current?.FindResource("StudioErrorBrush") as IBrush };

        void Fill()
        {
            rows.Children.Clear();
            KeyBoxes.Clear();
            var own = Keymaps.Keymap.LoadOwn();
            var applied = Keymaps.Keymap.Apply(commands, Keymaps.Keymap.LoadPreset(), own);
            foreach (var command in applied.Where(c => !c.Title.StartsWith("Theme:", StringComparison.Ordinal)))
            {
                string label = command.Label;
                var box = new TextBox
                {
                    Text = command.Shortcut?.Text ?? "",
                    PlaceholderText = "press keys",
                    IsReadOnly = true,
                    Width = 170,
                    Classes = { "mono" },
                    FontSize = 12,
                };
                ToolTip.SetTip(box, "Click, then press the keys. Backspace or Delete leaves the command without a key.");
                box.AddHandler(KeyDownEvent, (_, e) =>
                {
                    if (e.Key is Avalonia.Input.Key.Tab)
                    {
                        return;
                    }

                    e.Handled = true;
                    if (e.Key is Avalonia.Input.Key.LeftCtrl or Avalonia.Input.Key.RightCtrl or Avalonia.Input.Key.LeftShift or Avalonia.Input.Key.RightShift
                        or Avalonia.Input.Key.LeftAlt or Avalonia.Input.Key.RightAlt or Avalonia.Input.Key.LWin or Avalonia.Input.Key.RWin)
                    {
                        return;
                    }

                    var mods = e.KeyModifiers;
                    string text = mods == Avalonia.Input.KeyModifiers.None && e.Key is Avalonia.Input.Key.Back or Avalonia.Input.Key.Delete
                        ? ""
                        : new Palette.Shortcut(e.Key,
                            mods.HasFlag(Avalonia.Input.KeyModifiers.Control) || mods.HasFlag(Avalonia.Input.KeyModifiers.Meta),
                            mods.HasFlag(Avalonia.Input.KeyModifiers.Shift),
                            mods.HasFlag(Avalonia.Input.KeyModifiers.Alt)).Text;
                    SetKey(label, text);
                    Fill();
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                KeyBoxes[label] = box;
                var reset = Ui.Flat("↺", "Back to the keymap's key");
                reset.IsVisible = own.ContainsKey(label);
                reset.Click += (_, _) =>
                {
                    var keys = Keymaps.Keymap.LoadOwn();
                    keys.Remove(label);
                    Keymaps.Keymap.SaveOwn(keys);
                    KeysChanged?.Invoke();
                    Fill();
                };
                var row = new DockPanel();
                var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { box, reset } };
                DockPanel.SetDock(right, Avalonia.Controls.Dock.Right);
                row.Children.Add(right);
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                rows.Children.Add(row);
            }

            var clash = Keymaps.Keymap.Clashes(applied).ToList();
            clashes.Text = clash.Count == 0 ? "" : "These keys run more than one command: " + string.Join("; ", clash.Select(g => g.Key.Text + " (" + string.Join(", ", g.Select(c => c.Label)) + ")"));
        }

        presets.SelectionChanged += (_, _) =>
        {
            if (presets.SelectedItem is string preset && preset != Keymaps.Keymap.LoadPreset())
            {
                Keymaps.Keymap.SavePreset(preset);
                KeysChanged?.Invoke();
                Fill();
            }
        };
        var resetAll = Ui.Flat("Use only the keymap's keys", "Forget every key you set yourself");
        resetAll.Click += (_, _) =>
        {
            Keymaps.Keymap.SaveOwn(new Dictionary<string, string>());
            KeysChanged?.Invoke();
            Fill();
        };
        Fill();
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("Keyboard"),
                new TextBlock
                {
                    Text = "A keymap sets the keys for the commands: Studio's own, RStudio's or VS Code's. Below it, click a command's key and press the keys you want; a key you give one command is taken from any other. Ctrl means Cmd on macOS.",
                    TextWrapping = TextWrapping.Wrap,
                    Classes = { "hint" },
                },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "Keymap", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, presets, resetAll } },
                clashes,
                rows,
            },
        };
    }

    /// <summary>Gives <paramref name="label"/> the key <paramref name="text"/> ("" for none) and saves it.</summary>
    internal void SetKey(string label, string text)
    {
        var keys = Keymaps.Keymap.LoadOwn();
        keys[label] = text;
        Keymaps.Keymap.SaveOwn(keys);
        KeysChanged?.Invoke();
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4) };

    private void UpdateAgentStatus()
    {
        bool connected = _agentPane.Session is not null;
        _connect.Content = connected ? "Disconnect" : "Save and connect";
        _command.IsEnabled = !connected;
        _agentStatus.Text = connected ? $"Connected to {_agentPane.Session!.AgentName}." : _agentPane.LastError ?? (AgentSettings.IsConfigured ? "Set up; the agent starts when you send it a message." : "Not set up yet.");
        _agentStatus.Classes.Set("error-text", !connected && _agentPane.LastError is not null);
    }

    private async Task ConnectOrDisconnectAsync()
    {
        if (_agentPane.Session is not null)
        {
            await _agentPane.DisconnectAsync();
            UpdateAgentStatus();
            return;
        }

        _connect.IsEnabled = false;
        _agentStatus.Text = "Starting the agent…";
        try
        {
            await _agentPane.ConnectAsync(Command, remember: true);
        }
        finally
        {
            _connect.IsEnabled = true;
            UpdateAgentStatus();
        }
    }
}
