using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sinew.Studio.Views;

/// <summary>What the Files pane's right-click menu asks the window to do with a file or folder.</summary>
internal enum FileAction
{
    Open,
    Run,
    Import,
    NewFile,
    NewFolder,
    Rename,
    Delete,
    CopyPath,
    CopyRelativePath,
    Reveal,
    Refresh,
    NewProject,
    AddToSolution,
    RemoveFromSolution,
    OpenAsText,
    OpenElsewhere,
    ShowInReports,
}

/// <summary>
/// The Files pane: the project folder as a tree. Any text file opens in the editor on a double click; a right click
/// offers the rest (new, rename, delete, copy path, show in the file manager). Build output, version control and
/// Sinew's own folders are left out.
/// </summary>
internal sealed class ProjectView : DockPanel
{
    private static HashSet<string> Skipped => Palette.ProjectFiles.Skipped;
    private const int MaxEntries = 2000;

    private readonly TreeView _tree;
    private readonly TextBlock _title;
    private readonly TextBlock _hint;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private int _entries;

    public ProjectView()
    {
        var open = new Button { Content = "Open folder…", Classes = { "flat" }, HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += (_, _) => OpenFolderRequested?.Invoke();
        _title = new TextBlock { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel { Margin = new Thickness(8, 6, 4, 4) };
        SetDock(open, Avalonia.Controls.Dock.Right);
        header.Children.Add(open);
        header.Children.Add(_title);
        SetDock(header, Avalonia.Controls.Dock.Top);
        Children.Add(header);

        _hint = new TextBlock
        {
            Text = "Open a folder to work on a project. The agent may change files in the project folder; without one, only the open file.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 4),
            Classes = { "hint" },
        };
        _tree = new TreeView { Margin = new Thickness(2, 0) };
        _tree.DoubleTapped += (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: string path } && File.Exists(path))
            {
                FileOpened?.Invoke(path);
            }
        };
        _tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _tree.SelectedItem is TreeViewItem { Tag: string path } && File.Exists(path))
            {
                FileOpened?.Invoke(path);
                e.Handled = true;
            }
        };
        // A right click on empty space acts on the project folder itself.
        _tree.ContextMenu = new ContextMenu();
        _tree.ContextMenu.Opening += (_, e) =>
        {
            if (Folder is null)
            {
                e.Cancel = true;
                return;
            }

            Ui.Fill(_tree.ContextMenu, MenuItemsFor(Folder, folder: true, root: true));
        };
        Children.Add(new Panel { Children = { _hint, _tree } });
        Show(null);
    }

    /// <summary>Raised with the path of a file the person opened from the tree.</summary>
    public event Action<string>? FileOpened;

    /// <summary>
    /// For a folder: true when it is a member of the open solution, false when it is a project that could be one, and
    /// null when that does not apply.
    /// </summary>
    public Func<string, bool?>? MemberState { get; set; }

    /// <summary>Raised with what the person picked in the right-click menu and the file or folder it is for.</summary>
    public event Action<FileAction, string>? ActionRequested;

    /// <summary>The right-click menu for <paramref name="path"/>, as the tree shows it.</summary>
    internal ContextMenu MenuFor(string path, bool folder) => Ui.Menu(MenuItemsFor(path, folder));

    private MenuItem?[] MenuItemsFor(string path, bool folder, bool root = false)
    {
        MenuItem Do(string header, FileAction action) => Ui.Item(header, () => ActionRequested?.Invoke(action, path));
        string reveal = MainWindow.RevealLabel;
        if (folder)
        {
            bool? member = MemberState?.Invoke(path);
            return [
                Do("New file…", FileAction.NewFile),
                Do("New folder…", FileAction.NewFolder),
                Do(root ? "New project…" : "New project here…", FileAction.NewProject),
                null,
                member == false ? Do("Add to the solution", FileAction.AddToSolution) : null,
                member == true ? Do("Remove from the solution", FileAction.RemoveFromSolution) : null,
                null,
                root ? null : Do("Rename…", FileAction.Rename),
                root ? null : Do("Delete…", FileAction.Delete),
                null,
                Do("Copy path", FileAction.CopyPath),
                root ? null : Do("Copy relative path", FileAction.CopyRelativePath),
                Do(reveal, FileAction.Reveal),
                null,
                Do("Refresh", FileAction.Refresh),
            ];
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        bool sinew = extension is ".snw" or ".snwnb";
        bool data = extension is ".csv" or ".tsv" or ".xlsx" or ".parquet" or ".arrow" or ".json" or ".ndjson";
        return [
            Do("Open", FileAction.Open),
            extension == ".svg" ? Do("Open as text", FileAction.OpenAsText) : null,
            extension is ".html" or ".htm" ? Do("Show in Reports", FileAction.ShowInReports) : null,
            sinew ? null : Do("Open in its app", FileAction.OpenElsewhere),
            sinew ? Do("Run", FileAction.Run) : null,
            data ? Do("Import into the session", FileAction.Import) : null,
            null,
            Do("Rename…", FileAction.Rename),
            Do("Delete…", FileAction.Delete),
            null,
            Do("Copy path", FileAction.CopyPath),
            Do("Copy relative path", FileAction.CopyRelativePath),
            Do(reveal, FileAction.Reveal),
        ];
    }

    /// <summary>Raised when the person asks to open a folder.</summary>
    public event Action? OpenFolderRequested;

    /// <summary>The folder on show, or null.</summary>
    public string? Folder { get; private set; }

    /// <summary>The files and folders listed, as full paths, for tests.</summary>
    public IEnumerable<string> Paths => Walk(_tree.Items.OfType<TreeViewItem>()).Select(i => (string)i.Tag!);

    /// <summary>Shows <paramref name="folder"/>, or the hint when it is null. Folders that were open stay open.</summary>
    public void Show(string? folder)
    {
        if (folder != Folder)
        {
            _expanded.Clear();
        }
        else
        {
            foreach (var item in Walk(_tree.Items.OfType<TreeViewItem>()).Where(i => i.IsExpanded))
            {
                _expanded.Add((string)item.Tag!);
            }
        }

        Folder = folder;
        _tree.Items.Clear();
        _hint.IsVisible = folder is null;
        _tree.IsVisible = folder is not null;
        _title.Text = folder is null ? "No folder open" : Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : folder;
        ToolTip.SetTip(_title, folder);
        if (folder is null || !Directory.Exists(folder))
        {
            return;
        }

        _entries = 0;
        foreach (var item in Items(folder))
        {
            _tree.Items.Add(item);
        }
    }

    private IEnumerable<TreeViewItem> Items(string folder)
    {
        IEnumerable<string> folders, files;
        try
        {
            folders = Directory.EnumerateDirectories(folder).Where(d => !Skipped.Contains(Path.GetFileName(d))).Order(StringComparer.OrdinalIgnoreCase).ToList();
            files = Directory.EnumerateFiles(folder).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (string child in folders)
        {
            if (++_entries > MaxEntries)
            {
                yield break;
            }

            var item = new TreeViewItem { Header = Row("▸", Path.GetFileName(child), folder: true, ProjectNote(child)), Tag = child };
            item.ContextMenu = MenuFor(child, folder: true);
            foreach (var grandchild in Items(child))
            {
                item.Items.Add(grandchild);
            }

            item.IsExpanded = _expanded.Contains(child);
            yield return item;
        }

        foreach (string file in files)
        {
            if (++_entries > MaxEntries)
            {
                yield break;
            }

            string extension = Path.GetExtension(file).ToLowerInvariant();
            string mark = extension switch
            {
                ".snw" => "S",
                ".snwnb" => "N",
                ".csv" or ".tsv" or ".xlsx" or ".parquet" or ".arrow" or ".json" or ".ndjson" => "▦",
                _ => "·",
            };
            var item = new TreeViewItem { Header = Row(mark, Path.GetFileName(file), folder: false), Tag = file };
            item.ContextMenu = MenuFor(file, folder: false);
            ToolTip.SetTip(item, file);
            yield return item;
        }
    }

    /// <summary>
    /// A word after a folder that holds a sinew.toml: project, or a warning when it sits in the open solution
    /// without being one of its members (so the solution's settings do not reach it).
    /// </summary>
    internal string? ProjectNote(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "sinew.toml")))
        {
            return null;
        }

        return MemberState?.Invoke(folder) switch
        {
            true => "project",
            false => "not in the solution",
            _ => Projects.SinewProject.Load(folder) is { IsSolution: true } ? "solution" : "project",
        };
    }

    private static Control Row(string mark, string name, bool folder, string? note = null)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = mark, Width = 12, TextAlignment = TextAlignment.Center, Classes = { folder ? "folder-mark" : mark is "S" or "N" ? "sinew-mark" : "file-mark" } },
                new TextBlock { Text = name, FontWeight = folder ? FontWeight.Medium : FontWeight.Normal },
            },
        };
        if (note is not null)
        {
            var label = new TextBlock { Text = note, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Classes = { note == "not in the solution" ? "error-text" : "muted" } };
            if (note == "not in the solution")
            {
                ToolTip.SetTip(label, "The solution does not list this project in its members, so its settings do not apply here. Right-click, Add to the solution.");
            }

            row.Children.Add(label);
        }

        return row;
    }

    private static IEnumerable<TreeViewItem> Walk(IEnumerable<TreeViewItem> items)
    {
        foreach (var item in items)
        {
            yield return item;
            foreach (var child in Walk(item.Items.OfType<TreeViewItem>()))
            {
                yield return child;
            }
        }
    }
}
