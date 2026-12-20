using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Views;

/// <summary>
/// A form over a project's or solution's sinew.toml: its name and entry, its settings, tasks, packages, databases
/// and (for a solution) members. Saving writes only the keys that changed, so comments and order stay. The Secrets
/// page works on the OS keychain through sinew straight away; it never writes sinew.toml.
/// </summary>
internal sealed class ProjectSettingsWindow : Window
{
    public const string General = "General";
    public const string SettingsPage = "Settings";
    public const string TasksPage = "Tasks";
    public const string PackagesPage = "Packages";
    public const string DatabasesPage = "Databases";
    public const string MembersPage = "Members";
    public const string SecretsPage = "Secrets";

    private readonly string _file;
    private readonly string _read;
    private readonly ProjectSettings _settings;
    private readonly ListBox _sections;
    private readonly ContentControl _page = new();
    private readonly TextBlock _problem = new() { Classes = { "error-text" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Raised after the file was saved.</summary>
    public event Action? Saved;

    /// <summary>Raised after the project was added to the solution around it.</summary>
    public event Action<string>? JoinedSolution;

    /// <summary>Raised when the person asks to edit the file as text.</summary>
    public event Action? OpenAsText;

    /// <summary>Asks for a folder, for adding solution members; null when the person cancels.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    public ProjectSettingsWindow(string file, string page = General)
    {
        _file = file;
        _read = File.ReadAllText(file);
        _settings = ProjectSettings.Read(_read, file);
        string folder = Path.GetFileName(Path.GetDirectoryName(file)) ?? "";
        Title = $"{(_settings.IsSolution ? "Solution" : "Project")} settings: {folder} - Sinew Studio";
        Width = 760;
        Height = 520;
        MinWidth = 600;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        string[] pages = _settings.IsSolution
            ? [General, SettingsPage, MembersPage, TasksPage, DatabasesPage, SecretsPage]
            : [General, SettingsPage, TasksPage, PackagesPage, DatabasesPage, SecretsPage];
        _sections = new ListBox { ItemsSource = pages, SelectedItem = pages.Contains(page) ? page : General, Width = 150, Margin = new Thickness(8) };
        _sections.SelectionChanged += (_, _) => ShowPage(_sections.SelectedItem as string ?? General);
        var side = new Border
        {
            Background = Application.Current?.FindResource("StudioWorkbenchBrush") as IBrush,
            BorderBrush = Application.Current?.FindResource("StudioBorderBrush") as IBrush,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = _sections,
        };
        DockPanel.SetDock(side, Avalonia.Controls.Dock.Left);

        var save = new Button { Content = "Save", Classes = { "primary" } };
        save.Click += async (_, _) => await SaveAsync(close: true);
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => Close();
        var asText = Ui.Flat("Edit sinew.toml as text", "Open the file in the editor");
        asText.Click += (_, _) =>
        {
            OpenAsText?.Invoke();
            Close();
        };
        var buttons = new DockPanel { Margin = new Thickness(16, 10), LastChildFill = true };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, save } };
        DockPanel.SetDock(right, Avalonia.Controls.Dock.Right);
        DockPanel.SetDock(asText, Avalonia.Controls.Dock.Left);
        buttons.Children.Add(right);
        buttons.Children.Add(asText);
        buttons.Children.Add(_problem);
        var bottom = new Border
        {
            BorderBrush = Application.Current?.FindResource("StudioBorderBrush") as IBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = buttons,
        };
        DockPanel.SetDock(bottom, Avalonia.Controls.Dock.Bottom);
        Content = new DockPanel { Children = { bottom, side, new ScrollViewer { Content = _page, Padding = new Thickness(24, 20) } } };
        ShowPage(_sections.SelectedItem as string ?? General);
    }

    /// <summary>The sinew.toml the form edits.</summary>
    internal string FilePath => _file;

    /// <summary>The values being edited, for the smoke test.</summary>
    internal ProjectSettings Values => _settings;

    /// <summary>Shows <paramref name="page"/>.</summary>
    public void ShowPage(string page)
    {
        if (!Equals(_sections.SelectedItem, page))
        {
            _sections.SelectedItem = page;
        }

        _page.Content = page switch
        {
            SettingsPage => FieldsPage("Settings", _settings.Solution is null
                ? "Settings of the data and of how programs run. Empty means Sinew's default; a value written in code beats these."
                : "Settings of the data and of how programs run. A value written in code beats these.", "Settings"),
            TasksPage => ListPage(ProjectSettings.Tasks, "Tasks", "A task is a list of sinew commands separated by &&, such as check && test. Run them from the Tasks pane.", "Name", "Commands", "run src/main.snw"),
            PackagesPage => ListPage(ProjectSettings.Dependencies, "Packages", "A version from the registry (^2.1), or an inline table such as { path = \"../common\" }. Run Install the packages after a change.", "Package", "Version", "^1.0"),
            DatabasesPage => ListPage(ProjectSettings.Databases, "Databases", "Names for read sql and watch sql. Write ${NAME} for a password kept in .env, never the password itself.", "Name", "Connection", "data/local.db"),
            MembersPage => MembersList(),
            SecretsPage => SecretsList(),
            _ => FieldsPage(_settings.IsSolution ? "Solution" : "Project", "Paths are relative to this sinew.toml.", "General"),
        };
    }

    /// <summary>Checks and writes the file; returns whether it was saved.</summary>
    internal async Task<bool> SaveAsync(bool close)
    {
        if (_settings.Problem() is { } problem)
        {
            _problem.Text = problem;
            return false;
        }

        try
        {
            string current = await File.ReadAllTextAsync(_file);
            if (current != _read)
            {
                _problem.Text = "sinew.toml changed on disk while this was open; Cancel and open the settings again.";
                return false;
            }

            string text = _settings.Write();

            if (text != current)
            {
                await File.WriteAllTextAsync(_file, text);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _problem.Text = "Could not save: " + ex.Message;
            return false;
        }

        Saved?.Invoke();
        if (close)
        {
            Close();
        }

        return true;
    }

    private Control FieldsPage(string title, string note, string group)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 14, ColumnSpacing = 16 };
        int row = 0;
        foreach (var field in _settings.Fields.Where(f => f.Group == group))
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new StackPanel
            {
                Width = 260,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = field.Label, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = field.Help, TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, FontSize = 11.5 },
                },
            };
            Grid.SetRow(label, row);
            var editor = Editor(field);
            Grid.SetRow(editor, row);
            Grid.SetColumn(editor, 1);
            grid.Children.Add(label);
            grid.Children.Add(editor);
            row++;
        }

        var page = new StackPanel { Spacing = 12, Children = { Heading(title) } };
        if (group == "Settings" && SolutionBanner() is { } banner)
        {
            page.Children.Add(banner);
        }

        page.Children.Add(Note(note));
        page.Children.Add(grid);
        return page;
    }

    /// <summary>What the person should know about the solution around this file, for the Settings page.</summary>
    private Control? SolutionBanner()
    {
        if (_settings.IsSolution)
        {
            return Note(_settings.Members.Count == 0
                ? "Projects you add to this solution (Members) use these settings unless they set their own."
                : $"Every member ({string.Join(", ", _settings.Members)}) uses these settings unless it sets its own; a setting a member sets says so under it.");
        }

        if (_settings.Solution is { } solution)
        {
            return Note($"This project is in the solution {solution.Name}. A setting left empty here uses the solution's value, shown under it; a value set here wins for this project only.");
        }

        if (_settings.UnlistedIn is not { } outside)
        {
            return null;
        }

        var join = new Button { Content = $"Add it to {outside.Name}", HorizontalAlignment = HorizontalAlignment.Left };
        join.Click += async (_, _) => await JoinSolutionAsync(outside);
        return new Border
        {
            Classes = { "card" },
            BorderBrush = Application.Current?.FindResource("StudioBorderBrush") as IBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = $"This project is inside the folder of the solution {outside.Name}, but the solution does not list it as a member, so the solution's settings do not apply to it.",
                    },
                    join,
                },
            },
        };
    }

    /// <summary>Adds this project to the members of the solution around it and shows the settings it now gets.</summary>
    internal async Task JoinSolutionAsync(SinewProject solution)
    {
        string solutionFile = Path.Combine(solution.Folder, SinewProject.FileName);
        string project = Path.GetDirectoryName(Path.GetFullPath(_file))!;
        string member = Path.GetRelativePath(solution.Folder, project).Replace('\\', '/');
        try
        {
            string text = await File.ReadAllTextAsync(solutionFile);
            await File.WriteAllTextAsync(solutionFile, SolutionMembers.Add(text, member));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _problem.Text = "Could not change the solution: " + ex.Message;
            return;
        }

        _settings.ReadSurroundings(project);
        ShowPage(_sections.SelectedItem as string ?? SettingsPage);
        JoinedSolution?.Invoke(solution.Name);
    }

    private Control Editor(SettingField field)
    {
        string value = _settings.Values.GetValueOrDefault(field, "");
        string? inherited = _settings.Inherited.GetValueOrDefault(field);
        string Label(string word) => field.Kind == SettingKind.Switch ? word == "true" ? "On" : "Off" : word;
        var hint = new TextBlock { Classes = { "muted" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        var reset = Ui.Small("Use the solution's", "Take this setting out of this project's sinew.toml, so the solution's value applies");
        Control control;
        Action clear;
        switch (field.Kind)
        {
            case SettingKind.Choice:
            case SettingKind.Switch:
            {
                string[] words = field.Kind == SettingKind.Switch ? ["true", "false"] : field.Choices ?? [];
                string empty = inherited is null ? "Default" : $"The solution's ({Label(inherited)})";
                var items = words.Select(Label).Prepend(empty).ToArray();
                var box = new ComboBox { ItemsSource = items, SelectedIndex = Array.IndexOf(words, value) + 1, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
                box.SelectionChanged += (_, _) =>
                {
                    _settings.Values[field] = box.SelectedIndex <= 0 ? "" : words[box.SelectedIndex - 1];
                    Explain();
                };
                control = box;
                clear = () => box.SelectedIndex = 0;
                break;
            }

            default:
            {
                var box = new TextBox { Text = value, PlaceholderText = inherited ?? field.Example, VerticalAlignment = VerticalAlignment.Center };
                box.TextChanged += (_, _) =>
                {
                    _settings.Values[field] = box.Text ?? "";
                    _problem.Text = "";
                    Explain();
                };
                control = box;
                clear = () => box.Text = "";
                break;
            }
        }

        reset.Click += (_, _) => clear();
        void Explain()
        {
            string now = _settings.Values.GetValueOrDefault(field, "").Trim();
            reset.IsVisible = inherited is not null && now.Length > 0;
            hint.Text = inherited is not null
                ? now.Length == 0 ? $"From the solution {_settings.Solution!.Name}: {Label(inherited)}" : $"Overrides the solution's {Label(inherited)}"
                : _settings.SetByMembers.TryGetValue(field, out var members) ? $"Set differently in {string.Join(", ", members)}" : "";
            hint.IsVisible = hint.Text.Length > 0;
        }

        Explain();
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(reset, Avalonia.Controls.Dock.Right);
        reset.Margin = new Thickness(8, 0, 0, 0);
        reset.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(reset);
        row.Children.Add(control);
        return new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { row, hint } };
    }

    private Control ListPage(string table, string title, string note, string keyLabel, string valueLabel, string example)
    {
        var rows = _settings.Tables[table];
        var list = new StackPanel { Spacing = 6 };
        void Fill()
        {
            list.Children.Clear();
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*,Auto"), ColumnSpacing = 8 };
            header.Children.Add(new TextBlock { Text = keyLabel, Classes = { "muted" } });
            var valueHeader = new TextBlock { Text = valueLabel, Classes = { "muted" } };
            Grid.SetColumn(valueHeader, 1);
            header.Children.Add(valueHeader);
            list.Children.Add(header);
            foreach (var item in rows)
            {
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*,Auto"), ColumnSpacing = 8 };
                var key = new TextBox { Text = item.Key, Classes = { "mono" } };
                key.TextChanged += (_, _) =>
                {
                    item.Key = key.Text ?? "";
                    _problem.Text = "";
                };
                var value = new TextBox { Text = item.Value, Classes = { "mono" } };
                value.TextChanged += (_, _) =>
                {
                    item.Value = value.Text ?? "";
                    _problem.Text = "";
                };
                Grid.SetColumn(value, 1);
                var remove = Ui.Small("Remove", $"Take {item.Key} out of [{table}]");
                remove.Click += (_, _) =>
                {
                    rows.Remove(item);
                    Fill();
                };
                Grid.SetColumn(remove, 2);
                line.Children.Add(key);
                line.Children.Add(value);
                line.Children.Add(remove);
                list.Children.Add(line);
            }

            if (rows.Count == 0)
            {
                list.Children.Add(Note("None yet."));
            }
        }

        Fill();
        var add = new Button { Content = "Add", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) =>
        {
            string name = table == ProjectSettings.Tasks ? "task" : table == ProjectSettings.Dependencies ? "package" : "db";
            string unique = name;
            for (int n = 2; rows.Any(r => r.Key == unique); n++)
            {
                unique = name + n;
            }

            rows.Add(new ProjectSettings.KeyValue(unique, example));
            Fill();
            if (list.Children[^1] is Grid { Children: [TextBox first, ..] })
            {
                first.Focus();
                first.SelectAll();
            }
        };
        return new StackPanel { Spacing = 12, Children = { Heading(title), Note(note), list, add } };
    }

    private Control MembersList()
    {
        var list = new StackPanel { Spacing = 6 };
        void Fill()
        {
            list.Children.Clear();
            for (int i = 0; i < _settings.Members.Count; i++)
            {
                int index = i;
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
                var folder = new TextBox { Text = _settings.Members[i], Classes = { "mono" } };
                folder.TextChanged += (_, _) => _settings.Members[index] = folder.Text ?? "";
                var remove = Ui.Small("Remove", "Take it out of the solution; its files stay");
                remove.Click += (_, _) =>
                {
                    _settings.Members.RemoveAt(index);
                    Fill();
                };
                Grid.SetColumn(remove, 1);
                line.Children.Add(folder);
                line.Children.Add(remove);
                list.Children.Add(line);
            }

            if (_settings.Members.Count == 0)
            {
                list.Children.Add(Note("No projects yet."));
            }
        }

        Fill();
        var add = new Button { Content = "Add a project folder…", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += async (_, _) =>
        {
            if (PickFolder is null || await PickFolder() is not { } picked)
            {
                return;
            }

            string solution = Path.GetDirectoryName(_file)!;
            string relative = Path.GetRelativePath(solution, picked).Replace('\\', '/');
            if (!File.Exists(Path.Combine(picked, SinewProject.FileName)))
            {
                _problem.Text = $"{relative} has no sinew.toml, so it is not a project.";
                return;
            }

            if (!_settings.Members.Contains(relative))
            {
                _settings.Members.Add(relative);
            }

            Fill();
        };
        return new StackPanel
        {
            Spacing = 12,
            Children = { Heading("Members"), Note("The project folders of this solution, relative to it. Taking one out keeps its files."), list, add },
        };
    }

    /// <summary>The secrets list as last shown, for the smoke test; null until it loaded.</summary>
    internal SecretsReport? Secrets { get; private set; }

    /// <summary>Finishes when the Secrets page has (re)loaded, for the smoke test.</summary>
    internal Task SecretsLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>The environment the Secrets page shows (--env); empty for the plain secrets.</summary>
    internal TextBox SecretsEnvironment { get; private set; } = new();

    /// <summary>Stores a secret through sinew and reloads the list, for the page and the smoke test.</summary>
    internal async Task<bool> SetSecretAsync(string name, string value)
    {
        var (ok, message) = await ProjectSecrets.SetAsync(Folder, name, SecretsEnv, value);
        _problem.Text = ok ? "" : message;
        return ok;
    }

    /// <summary>Removes a secret from the keychain through sinew, for the page and the smoke test.</summary>
    internal async Task<bool> RemoveSecretAsync(string name)
    {
        var (ok, message) = await ProjectSecrets.RemoveAsync(Folder, name, SecretsEnv);
        _problem.Text = ok ? "" : message;
        return ok;
    }

    private string Folder => Path.GetDirectoryName(_file)!;

    private string? SecretsEnv => string.IsNullOrWhiteSpace(SecretsEnvironment.Text) ? null : SecretsEnvironment.Text.Trim();

    private Control SecretsList()
    {
        var list = new StackPanel { Spacing = 6 };
        var status = Note("");
        SecretsEnvironment = new TextBox { Text = SecretsEnvironment.Text, PlaceholderText = "none", Width = 160, Classes = { "mono" } };

        async Task LoadAsync()
        {
            list.Children.Clear();
            status.Text = "Looking for secret() in the code…";
            SecretsReport report;
            try
            {
                report = await ProjectSecrets.CheckAsync(Folder, SecretsEnv);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                status.Text = ex.Message;
                return;
            }

            Secrets = report;
            status.Text = report.Keychain is null
                ? "There is no keychain on this computer, so keep these in .env (see .env.example) or in environment variables."
                : $"Values you store here go into the {report.Keychain}, never into a file of the project.";
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*,Auto,Auto"), ColumnSpacing = 8 };
            header.Children.Add(new TextBlock { Text = "Name", Classes = { "muted" } });
            var whereHeader = new TextBlock { Text = "Value", Classes = { "muted" } };
            Grid.SetColumn(whereHeader, 1);
            header.Children.Add(whereHeader);
            list.Children.Add(header);
            foreach (var secret in report.Secrets)
            {
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*,Auto,Auto"), ColumnSpacing = 8 };
                var name = new TextBlock { Text = secret.Name, Classes = { "mono" }, VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(name, secret.UsedIn.Count == 0 ? "Not used in the code" : "Used in " + string.Join(", ", secret.UsedIn));
                var where = new TextBlock { Text = ProjectSecrets.Describe(secret), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                if (!secret.IsSet)
                {
                    where.Classes.Add("error-text");
                }

                Grid.SetColumn(where, 1);
                line.Children.Add(name);
                line.Children.Add(where);
                if (report.Keychain is not null)
                {
                    var set = Ui.Small(secret.InKeychain ? "Change…" : "Store…", $"Keep the value of {secret.Name} in the {report.Keychain}");
                    set.Click += async (_, _) => await AskAndStoreAsync(secret.Name);
                    Grid.SetColumn(set, 2);
                    line.Children.Add(set);
                }

                if (secret.InKeychain)
                {
                    var remove = Ui.Small("Remove", $"Take {secret.Name} out of the {report.Keychain}");
                    remove.Click += async (_, _) =>
                    {
                        if (await RemoveSecretAsync(secret.Name))
                        {
                            await (SecretsLoaded = LoadAsync());
                        }
                    };
                    Grid.SetColumn(remove, 3);
                    line.Children.Add(remove);
                }

                list.Children.Add(line);
            }

            if (report.Secrets.Count == 0)
            {
                list.Children.Add(Note("The code uses no secret() yet."));
            }
        }

        async Task AskAndStoreAsync(string? name)
        {
            if (name is null)
            {
                name = await Dialogs.AskTextAsync(this, "Store a secret", "The name the code reads with secret(\"NAME\"):", "", "Next");
                if (string.IsNullOrWhiteSpace(name))
                {
                    return;
                }

                name = name.Trim();
                if (!ProjectSecrets.IsName(name))
                {
                    _problem.Text = $"'{name}' cannot name a secret: use letters, digits, _ . and -";
                    return;
                }
            }

            string scope = SecretsEnv is { } env ? $" for --env {env}" : "";
            string? value = await Dialogs.AskTextAsync(this, "Store a secret", $"The value of {name}{scope}. It goes into the keychain and is not shown again.", "", "Store", hidden: true);
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            if (await SetSecretAsync(name, value))
            {
                await (SecretsLoaded = LoadAsync());
            }
        }

        var reload = Ui.Small("Refresh", "Look for secret() in the code again");
        reload.Click += async (_, _) => await (SecretsLoaded = LoadAsync());
        SecretsEnvironment.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                await (SecretsLoaded = LoadAsync());
            }
        };
        var add = new Button { Content = "Store another secret…", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += async (_, _) => await AskAndStoreAsync(null);
        var environmentRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new TextBlock { Text = "Environment (--env)", VerticalAlignment = VerticalAlignment.Center }, SecretsEnvironment, reload },
        };
        SecretsLoaded = LoadAsync();
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Heading("Secrets"),
                Note("The secrets the code reads with secret(). sinew looks for a value in environment variables, then .env files, then the keychain. Changes here apply at once; Save is not needed."),
                environmentRow,
                status,
                list,
                add,
            },
        };
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold };

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, FontSize = 12.5 };
}
