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
        yield return Command("Edit the project settings (sinew.toml)", EditSettingsAsync);
    }

    /// <summary>The Tasks pane's Manage menu, fitted to the folder that is open.</summary>
    private MenuItem?[] ManageMenuItems()
    {
        var project = OpenProject;
        bool solution = project is { IsSolution: true };
        bool single = project is { IsSolution: false };
        MenuItem Run(string title, Func<Task> run, bool enabled = true) => Ui.Item(title, () => _ = run(), enabled: enabled);
        return
        [
            Run(solution ? "New project in this solution…" : "New project…", () => NewProjectAsync()),
            Run("New solution…", () => NewSolutionAsync()),
            solution ? Run("Add a project to the solution…", AddExistingProjectAsync) : null,
            null,
            single ? Run("Add a package…", () => PackageAsync("add")) : null,
            single ? Run("Remove a package…", () => PackageAsync("remove")) : null,
            single ? Run("Install the packages", () => PackageAsync("install")) : null,
            null,
            project is not null ? Run("Edit sinew.toml", EditSettingsAsync) : null,
        ];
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
