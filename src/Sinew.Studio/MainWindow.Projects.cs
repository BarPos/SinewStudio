using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Sinew.Studio.Projects;
using Sinew.Studio.Views;

namespace Sinew.Studio;

/// <summary>
/// Making and managing projects and solutions: new ones through <c>sinew new</c>, solution members kept in the
/// solution's sinew.toml, and packages added or removed through <c>sinew add</c> and <c>sinew remove</c>.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The project or solution of the open folder, as its sinew.toml says; null without one.</summary>
    internal SinewProject? OpenProject => SinewProject.Load(_project) is { } project && File.Exists(Path.Combine(project.Folder, SinewProject.FileName)) ? project : null;

    /// <summary>The project and solution commands, for the palette, the macOS menu and the Tasks pane.</summary>
    private IEnumerable<Palette.StudioCommand> ProjectCommands()
    {
        Palette.StudioCommand Command(string title, Func<Task> run) => new("Project", title, null, run);
        yield return Command("New project…", () => NewProjectAsync());
        yield return Command("New solution…", () => NewSolutionAsync());
        yield return Command("Add a project to the solution…", AddExistingProjectAsync);
        yield return Command("Add a package…", () => PackageAsync("add"));
        yield return Command("Remove a package…", () => PackageAsync("remove"));
        yield return Command("Install the packages (sinew install)", () => PackageAsync("install"));
        yield return Command("Project settings…", () => { OpenProjectSettings(); return Task.CompletedTask; });
        yield return Command("Secrets…", () => { OpenProjectSettings(ProjectSettingsWindow.SecretsPage); return Task.CompletedTask; });
        yield return Command("Edit sinew.toml as text", EditSettingsAsync);
        yield return Command("Add a task…", () => AddTaskAsync());
        yield return Command("New test…", () => NewTestAsync());
    }

    /// <summary>What the toolbar's Project button says, for the smoke test.</summary>
    internal string? ProjectButtonLabel => ProjectButtonText.Text;

    /// <summary>Clicks the toolbar's Project button, for the smoke test.</summary>
    internal void ProjectButtonClick() => ProjectButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    /// <summary>The toolbar's Project menu, for the smoke test.</summary>
    internal MenuFlyout? ProjectFlyout { get; private set; }

    /// <summary>
    /// The solution the open project belongs to (the nearest sinew.toml above it, when that is a solution listing
    /// it), or null.
    /// </summary>
    internal SinewProject? ParentSolution
        => OpenProject is { IsSolution: false } project
            && Directory.GetParent(project.Folder) is { } parent
            && SinewProject.ProjectFolderOf(parent.FullName) is null
            && FindSolutionAbove(project.Folder) is { } solution
            && solution.Members.Any(m => SamePath(Path.Combine(solution.Folder, m), project.Folder))
                ? solution
                : null;

    private static SinewProject? FindSolutionAbove(string folder)
    {
        for (var dir = new DirectoryInfo(folder).Parent; dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, SinewProject.FileName)))
            {
                return SinewProject.Load(dir.FullName) is { IsSolution: true } solution ? solution : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Shows on the toolbar's Project button what is open: the solution, the project, or both when the console
    /// works in a member of the open solution.
    /// </summary>
    private void ShowProjectName()
    {
        var open = OpenProject;
        string? session = _session.ProjectDirectory is { } folder ? SinewProject.Load(folder)?.Name ?? Path.GetFileName(folder) : null;
        ProjectButtonText.Text = open switch
        {
            null => _project is null ? "No project" : Path.GetFileName(_project),
            { IsSolution: true } when session is not null => $"{open.Name} › {session}",
            { IsSolution: true } => $"{open.Name} (solution)",
            _ => ParentSolution is { } solution ? $"{solution.Name} › {open.Name}" : open.Name,
        };
        ToolTip.SetTip(ProjectButton, open is { IsSolution: true } && session is not null
            ? $"The solution {open.Name}; the console works in its project {session} (the project of the file you ran last)"
            : "The open project or solution: new projects, members, settings and packages");
    }

    /// <summary>The Project menu (toolbar) and the Tasks pane's Manage menu, fitted to the folder that is open.</summary>
    private MenuItem?[] ManageMenuItems()
    {
        var project = OpenProject;
        bool solution = project is { IsSolution: true };
        bool single = project is { IsSolution: false };
        var parent = single ? ParentSolution : null;
        MenuItem Run(string title, Func<Task> run, bool enabled = true) => Ui.Item(title, () => _ = run(), enabled: enabled);
        var items = new List<MenuItem?>
        {
            Run(solution ? "New project in this solution…" : "New project…", () => NewProjectAsync()),
            Run("New solution…", () => NewSolutionAsync()),
            solution ? Run("Add an existing project to the solution…", AddExistingProjectAsync) : null,
            Run("Open a folder…", OpenFolderAsync),
            RecentMenu(),
            null,
        };

        if (project is { IsSolution: true } open)
        {
            foreach (string member in open.Members)
            {
                items.Add(MemberMenu(open, member));
            }

            items.Add(null);
        }

        items.AddRange(
        [
            single ? Run("Add a package…", () => PackageAsync("add")) : null,
            single ? Run("Remove a package…", () => PackageAsync("remove")) : null,
            single ? Run("Install the packages", () => PackageAsync("install")) : null,
            null,
            project is not null ? Ui.Item(solution ? "Solution settings…" : "Project settings…", () => OpenProjectSettings()) : null,
            parent is not null ? Ui.Item($"Settings of the solution {parent.Name}…", () => OpenProjectSettings(folder: parent.Folder)) : null,
            parent is not null ? Run($"Open the solution {parent.Name}", () => { OpenFolder(parent.Folder); return Task.CompletedTask; }) : null,
            project is not null ? Ui.Item("Secrets…", () => OpenProjectSettings(ProjectSettingsWindow.SecretsPage)) : null,
            project is not null ? Run("Add a task…", () => AddTaskAsync()) : null,
            single ? Run("New test…", () => NewTestAsync()) : null,
            project is not null ? Run("Edit sinew.toml as text", EditSettingsAsync) : null,
        ]);
        return [.. items];
    }

    /// <summary>A submenu for one member of the open solution: open its entry, its settings, or take it out.</summary>
    private MenuItem MemberMenu(SinewProject solution, string member)
    {
        string folder = Path.GetFullPath(Path.Combine(solution.Folder, member));
        var project = SinewProject.Load(folder);
        bool exists = project is not null && File.Exists(Path.Combine(folder, SinewProject.FileName));
        var menu = new MenuItem { Header = exists ? $"Project {project!.Name}" : $"Project {member} (missing)" };
        var entry = project?.Entry is { } e ? Path.Combine(folder, e) : null;
        Ui.Fill(menu,
        [
            entry is not null && File.Exists(entry) ? Ui.Item($"Open {Path.GetFileName(entry)}", () => _ = OpenFileAsync(entry)) : null,
            exists ? Ui.Item("Settings…", () => OpenProjectSettings(folder: folder)) : null,
            exists ? Ui.Item("Run its entry (sinew run)", () => _ = RunMemberAsync(folder, project!.Name)) : null,
            null,
            Ui.Item("Remove from the solution", () => _ = SetMemberAsync(folder, member: false)),
        ]);
        return menu;
    }

    /// <summary>Runs <c>sinew run</c> in a member's folder, in the Tasks pane.</summary>
    private async Task RunMemberAsync(string folder, string name)
    {
        ShowTool("Tasks");
        await _tasks.RunAsync(["run"], $"Run {name}", folder);
    }

    /// <summary>
    /// Makes a project with <c>sinew new project</c>: in the open solution (and adds it to its members), in the open
    /// folder, or in a folder the person picks. A new project outside the open folder is opened as the project.
    /// </summary>
    internal async Task<string?> NewProjectAsync(string? parent = null, string? name = null)
    {
        parent ??= _project ?? await PickFolderAsync("Where to make the project");
        if (parent is null)
        {
            return null;
        }

        name ??= await Dialogs.AskTextAsync(this, "New project", "Name of the project (letters, digits, - and _):", "analysis", "Create");
        if (await NewWithSinewAsync("project", parent, name) is not { } folder)
        {
            return null;
        }

        if (SinewProject.Load(parent) is { IsSolution: true })
        {
            await EditSolutionAsync(parent, text => SolutionMembers.Add(text, Path.GetRelativePath(parent, folder)));
        }

        if (_project is null || !Inside(folder, _project))
        {
            OpenFolder(folder);
        }
        else
        {
            ShowProject();
        }

        if (SinewProject.Load(folder)?.Entry is { } entry && File.Exists(Path.Combine(folder, entry)))
        {
            await OpenFileAsync(Path.Combine(folder, entry));
        }

        SetStatus($"Made the project {Path.GetFileName(folder)}");
        return folder;
    }

    /// <summary>Makes a solution with <c>sinew new solution</c> in a folder the person picks, and opens it.</summary>
    internal async Task<string?> NewSolutionAsync(string? parent = null, string? name = null)
    {
        parent ??= await PickFolderAsync("Where to make the solution");
        if (parent is null)
        {
            return null;
        }

        name ??= await Dialogs.AskTextAsync(this, "New solution", "Name of the solution (letters, digits, - and _):", "work", "Create");
        if (await NewWithSinewAsync("solution", parent, name) is not { } folder)
        {
            return null;
        }

        OpenFolder(folder);
        await OpenFileAsync(Path.Combine(folder, SinewProject.FileName));
        SetStatus($"Made the solution {Path.GetFileName(folder)}; add projects to it from Tasks, Manage");
        return folder;
    }

    /// <summary>Adds a project folder the person picks to the open solution.</summary>
    private async Task AddExistingProjectAsync()
    {
        if (OpenProject is not { IsSolution: true } solution)
        {
            SetStatus("Open a solution folder first");
            return;
        }

        if (await PickFolderAsync("Pick a project folder to add to " + solution.Name) is { } folder)
        {
            await SetMemberAsync(folder, member: true);
        }
    }

    /// <summary>Adds <paramref name="folder"/> to the open solution's members, or takes it out.</summary>
    internal async Task<bool> SetMemberAsync(string folder, bool member)
    {
        if (OpenProject is not { IsSolution: true } solution)
        {
            SetStatus("Open a solution folder first");
            return false;
        }

        if (member && !File.Exists(Path.Combine(folder, SinewProject.FileName)))
        {
            SetStatus($"{Path.GetFileName(folder)} has no sinew.toml, so it is not a project");
            return false;
        }

        string relative = Path.GetRelativePath(solution.Folder, folder);
        await EditSolutionAsync(solution.Folder, text => member ? SolutionMembers.Add(text, relative) : SolutionMembers.Remove(text, relative));
        ShowProject();
        SetStatus(member ? $"Added {relative} to the solution {solution.Name}" : $"Took {relative} out of the solution {solution.Name}; its files stay");
        return true;
    }

    /// <summary>Whether <paramref name="folder"/> is a member of the open solution.</summary>
    internal bool IsMember(string folder)
        => OpenProject is { IsSolution: true } solution
            && solution.Members.Any(m => SamePath(Path.GetFullPath(Path.Combine(solution.Folder, m)), folder));

    /// <summary>Runs <c>sinew add</c>, <c>remove</c> or <c>install</c> in the open project, in the Tasks pane.</summary>
    private async Task PackageAsync(string verb)
    {
        if (OpenProject is not { IsSolution: false } project)
        {
            SetStatus("Open a project folder first (one with a sinew.toml that has [project])");
            return;
        }

        string? name = null;
        if (verb != "install")
        {
            name = await Dialogs.AskTextAsync(this, verb == "add" ? "Add a package" : "Remove a package",
                verb == "add" ? "Package to add: a name from the registry (common, common@^1.2) or a GitHub repository (owner/repo):" : "Package to remove:",
                "", verb == "add" ? "Add" : "Remove");
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }
        }

        string[] arguments = name is null ? [verb] : [verb, name.Trim()];
        ShowTool("Tasks");
        int code = await _tasks.RunAsync(arguments, name is null ? "Install the packages" : $"{char.ToUpperInvariant(verb[0])}{verb[1..]} {name.Trim()}");
        ShowProject();
        SetStatus(code == 0 ? $"sinew {string.Join(' ', arguments)}: done in {project.Name}" : $"sinew {string.Join(' ', arguments)} failed; see Tasks");
    }

    private ProjectSettingsWindow? _projectSettings;

    /// <summary>
    /// Opens the settings form of the open project or solution, or of the project or solution in
    /// <paramref name="folder"/>, on <paramref name="page"/>.
    /// </summary>
    internal ProjectSettingsWindow? OpenProjectSettings(string page = ProjectSettingsWindow.General, string? folder = null)
    {
        var project = folder is null ? OpenProject : SinewProject.Load(folder);
        if (project is null || !File.Exists(Path.Combine(project.Folder, SinewProject.FileName)))
        {
            SetStatus("The open folder has no sinew.toml: make a project first (Project, New project)");
            return null;
        }

        string file = Path.Combine(project.Folder, SinewProject.FileName);
        if (_projectSettings is { } open)
        {
            if (SamePath(open.FilePath, file))
            {
                open.ShowPage(page);
                open.Activate();
                return open;
            }

            open.Close();
        }

        var window = _projectSettings = new ProjectSettingsWindow(file, page);
        window.PickFolder = () => PickFolderAsync("Pick a project folder to add");
        window.Saved += () =>
        {
            ShowProject();
            _ = _databases.RefreshAsync();
            SetStatus($"Saved the settings of {project.Name}");
            // The console session keeps the settings it started with: start it afresh when they changed for it.
            if (_session.ProjectDirectory is null ? project.IsSolution && SamePath(project.Folder, _project ?? "") : SamePath(project.Folder, _session.ProjectDirectory)
                || (project.IsSolution && _session.SolutionDirectory is { } s && SamePath(project.Folder, s)))
            {
                _ = ReloadSessionAsync(_session.ProjectDirectory ?? project.Folder, "the settings changed");
            }
        };
        window.OpenAsText += () => _ = OpenFileAsync(file);
        window.JoinedSolution += solution =>
        {
            ShowProject();
            SetStatus($"Added {project.Name} to the solution {solution}; its settings now apply where {project.Name} sets none");
        };
        window.Closed += (_, _) =>
        {
            if (_projectSettings == window)
            {
                _projectSettings = null;
            }
        };
        window.Show(this);
        return window;
    }

    /// <summary>Asks for a task's name and commands and adds it to [tasks] in the open project's sinew.toml.</summary>
    internal async Task<bool> AddTaskAsync(string? name = null, string? command = null)
    {
        if (OpenProject is not { } project)
        {
            SetStatus("The open folder has no sinew.toml: make a project first (Project, New project)");
            return false;
        }

        name ??= await Dialogs.AskTextAsync(this, "Add a task", "Name of the task (letters, digits, - and _), such as ci or monthly:", "", "Next");
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (!TomlEdit.IsBareKey(name))
        {
            SetStatus($"{name} cannot name a task: use letters, digits, - and _");
            return false;
        }

        if (project.Tasks.Any(t => t.Name == name))
        {
            SetStatus($"There is already a task named {name}; change it in the project settings");
            OpenProjectSettings(ProjectSettingsWindow.TasksPage);
            return false;
        }

        string suggestion = project.Entry is { } entry ? $"run {entry}" : "check && test";
        command ??= await Dialogs.AskTextAsync(this, "Add a task", $"What {name} runs: sinew commands separated by &&, such as check && test or run src/report.snw:", suggestion, "Add");
        command = command?.Trim();
        if (string.IsNullOrEmpty(command))
        {
            return false;
        }

        string file = Path.Combine(project.Folder, SinewProject.FileName);
        string text = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, TomlEdit.Set(text, ProjectSettings.Tasks, name, TomlEdit.Quote(command)));
        ShowProject();
        ShowTool("Tasks");
        SetStatus($"Added the task {name}");
        return true;
    }

    /// <summary>Takes the task <paramref name="name"/> out of the open project's sinew.toml, after asking.</summary>
    private async Task RemoveTaskAsync(string name)
    {
        if (OpenProject is not { } project)
        {
            return;
        }

        if (await Dialogs.ChooseAsync(this, "Remove the task", $"Remove the task {name} from sinew.toml?", "Remove", "Cancel") != "Remove")
        {
            return;
        }

        string file = Path.Combine(project.Folder, SinewProject.FileName);
        string text = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, TomlEdit.Set(text, ProjectSettings.Tasks, name, null));
        ShowProject();
        SetStatus($"Removed the task {name}");
    }

    /// <summary>
    /// Makes tests/<paramref name="name"/>.snw in the open project with an example expect, and opens it. It passes when
    /// it runs without an error; Update in the Tests pane turns it into a golden test.
    /// </summary>
    internal async Task<string?> NewTestAsync(string? name = null)
    {
        if (SinewProject.Load(_project) is not { IsSolution: false } project)
        {
            SetStatus("Open a project folder first: tests live in its tests folder");
            return null;
        }

        name ??= await Dialogs.AskTextAsync(this, "New test", "Name of the test (letters, digits, - and _), such as totals:", "", "Create");
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (name.EndsWith(".snw", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        if (!TomlEdit.IsBareKey(name))
        {
            SetStatus($"{name} cannot name a test: use letters, digits, - and _");
            return null;
        }

        string file = Path.Combine(project.TestsFolder, name + ".snw");
        if (File.Exists(file))
        {
            SetStatus($"tests/{name}.snw already exists");
            await OpenFileAsync(file);
            return null;
        }

        Directory.CreateDirectory(project.TestsFolder);
        await File.WriteAllTextAsync(file,
            $"# Test {name}: it passes when it runs without an error and every expect holds.\n" +
            "# Update in the Tests pane saves what it prints as " + name + ".out; from then on the output must match too.\n" +
            "\n" +
            "total = 2 + 3\n" +
            "expect total == 5\n");
        ShowProject();
        await OpenFileAsync(file);
        ShowTool("Tests");
        SetStatus($"Made tests/{name}.snw; Run in the Tests pane runs it");
        return file;
    }

    private async Task EditSettingsAsync()
    {
        if (OpenProject is { } project)
        {
            await OpenFileAsync(Path.Combine(project.Folder, SinewProject.FileName));
        }
        else
        {
            SetStatus("The open folder has no sinew.toml");
        }
    }

    /// <summary>Runs <c>sinew new kind name</c> in <paramref name="parent"/>; returns the new folder, or null when it failed.</summary>
    private async Task<string?> NewWithSinewAsync(string kind, string parent, string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || !char.IsAsciiLetter(name[0]))
        {
            SetStatus($"{name} cannot name a {kind}: use letters, digits, - and _, starting with a letter");
            return null;
        }

        string folder = Path.Combine(parent, name);
        if (Directory.Exists(folder))
        {
            SetStatus($"{folder} already exists");
            return null;
        }

        var output = new List<string>();
        int code;
        try
        {
            code = await SinewRunner.RunAsync(["new", kind, name], parent, line =>
            {
                lock (output)
                {
                    output.Add(line);
                }
            }, CancellationToken.None);
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus($"Could not make the {kind}: {ex.Message}");
            return null;
        }

        if (code != 0 || !Directory.Exists(folder))
        {
            SetStatus($"sinew new {kind} {name} failed: {output.LastOrDefault() ?? $"exit code {code}"}");
            return null;
        }

        return folder;
    }

    private static async Task EditSolutionAsync(string solutionFolder, Func<string, string> change)
    {
        string file = Path.Combine(solutionFolder, SinewProject.FileName);
        string text = await File.ReadAllTextAsync(file);
        string changed = change(text);
        if (changed != text)
        {
            await File.WriteAllTextAsync(file, changed);
        }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders is [var picked] ? picked.TryGetLocalPath() : null;
    }
}
