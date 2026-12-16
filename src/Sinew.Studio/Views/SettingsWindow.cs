using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Agents;

namespace Sinew.Studio.Views;

/// <summary>
/// Studio's settings, in sections: General (the theme) and AI agent (the command that starts the agent, and
/// connecting to it). The Agent pane opens the AI agent section when no agent is set up or connecting fails.
/// </summary>
internal sealed class SettingsWindow : Window
{
    public const string General = "General";
    public const string Agent = "AI agent";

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
            ItemsSource = new[] { General, Agent },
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

        _page.Content = section == Agent ? AgentPage() : GeneralPage();
    }

    private Control GeneralPage()
    {
        var themes = new StackPanel { Spacing = 6 };
        foreach (var (value, label) in new[] { ("system", "Follow the system"), ("light", "Light"), ("dark", "Dark") })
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
