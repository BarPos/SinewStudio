using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Views;

/// <summary>
/// The Git pane: the changed files of the repository the project is in, staged and not staged, the diff of the
/// selected file, and a commit box. Everything goes through the git installed on the computer, so the person's own
/// settings apply, commit signing included.
/// </summary>
internal sealed class GitView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly ListBox _list = new() { Margin = new Thickness(2, 0), SelectionMode = SelectionMode.Single };
    private readonly SelectableTextBlock _diff = new() { FontFamily = Mono, FontSize = 12, Margin = new Thickness(6, 4), TextWrapping = TextWrapping.NoWrap };
    private readonly ScrollViewer _diffScroll;
    private readonly TextBlock _branch = new() { Classes = { "hint" }, Margin = new Thickness(8, 0, 8, 2), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _summary = new() { Classes = { "hint" }, Margin = new Thickness(8, 2), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _message = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 52,
        MaxHeight = 140,
        Margin = new Thickness(6, 2, 6, 4),
        PlaceholderText = "Commit message (the first line is the summary)",
    };
    private readonly Button _commit, _stageAll, _init;
    private readonly StackPanel _empty;
    private readonly TextBlock _emptyText;
    private readonly Grid _body;
    private readonly DockPanel _top;
    private string? _folder;
    private int _refreshes;

    public GitView()
    {
        _commit = Ui.Small("Commit", "Commit the staged files with the message above (Ctrl+Enter in the message box)");
        _commit.Click += async (_, _) => await CommitAsync();
        _stageAll = Ui.Flat("Stage all", "Stage every changed file");
        _stageAll.Click += async (_, _) => await StageAllAsync();
        var refresh = Ui.Flat("↻", "Read the repository's status again");
        refresh.Click += async (_, _) => await RefreshAsync();
        _init = Ui.Small("Create a repository", "Run git init in the project folder");
        _init.Click += async (_, _) => await InitAsync();
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(6, 6, 4, 4), Children = { _commit, _stageAll, refresh } };
        _message.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
            {
                e.Handled = true;
                await CommitAsync();
            }
        };
        _top = new DockPanel();
        var topStack = new StackPanel { Children = { toolbar, _branch, _message } };
        _top.Children.Add(topStack);
        SetDock(_top, Avalonia.Controls.Dock.Top);
        Children.Add(_top);
        SetDock(_summary, Avalonia.Controls.Dock.Bottom);
        Children.Add(_summary);

        _diffScroll = new ScrollViewer
        {
            Content = _diff,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            MaxHeight = 320,
            IsVisible = false,
        };
        _list.SelectionChanged += async (_, _) => await ShowDiffAsync(Selected);
        _list.DoubleTapped += async (_, _) => await ToggleAsync(Selected);
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && Selected is { } selected)
            {
                e.Handled = true;
                await ToggleAsync(selected);
            }
        };
        _body = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(_diffScroll, 1);
        _body.Children.Add(_list);
        _body.Children.Add(_diffScroll);
        _empty = Ui.EmptyState("No repository", "");
        _emptyText = (TextBlock)_empty.Children[1];
        _empty.Children.Add(_init);
        _init.HorizontalAlignment = HorizontalAlignment.Center;
        Children.Add(new Panel { Children = { _empty, _body } });
        Show(null);
    }

    /// <summary>A changed file as the list shows it: under Staged or under Changes.</summary>
    public sealed record Entry(GitChange Change, bool Staged);

    /// <summary>Raised when the person asks to open a changed file.</summary>
    public event Action<string>? FileOpened;

    /// <summary>The repository's status as last read; null outside a repository.</summary>
    public GitStatus? Status { get; private set; }

    /// <summary>The selected file, or null.</summary>
    public Entry? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as Entry;

    /// <summary>The diff shown under the list.</summary>
    public string DiffText => _diff.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<Run>().Select(r => r.Text)) : _diff.Text ?? "";

    /// <summary>The line under the list.</summary>
    public string Summary => _summary.Text ?? "";

    /// <summary>The line about the branch.</summary>
    public string BranchLine => _branch.Text ?? "";

    /// <summary>The text of the commit box.</summary>
    public string CommitMessage
    {
        get => _message.Text ?? "";
        set => _message.Text = value;
    }

    /// <summary>Shows the repository that <paramref name="folder"/> is in (null for none).</summary>
    public void Show(string? folder)
    {
        bool changed = folder != _folder;
        _folder = folder;
        if (changed)
        {
            Status = null;
            _summary.Text = "";
            Fill();
            _ = RefreshAsync();
        }
    }

    /// <summary>Reads the status again, keeping the selection where it can.</summary>
    public async Task RefreshAsync()
    {
        int refresh = ++_refreshes;
        string? folder = _folder;
        if (folder is null)
        {
            Status = null;
            Fill();
            return;
        }

        try
        {
            string? root = await GitRepo.FindRootAsync(folder);
            GitStatus? status = root is null ? null : await GitRepo.StatusAsync(root);
            string? signing = root is null ? null : await GitRepo.SigningAsync(root);
            string? last = root is null || status?.NoCommits == true ? null : await GitRepo.LastCommitAsync(root);
            if (refresh != _refreshes || folder != _folder)
            {
                return;
            }

            var keep = Selected;
            Status = status;
            Fill(signing, last);
            if (keep is not null)
            {
                Select(keep.Change.Path, keep.Staged);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException or IOException)
        {
            if (refresh == _refreshes)
            {
                Status = null;
                Fill();
                _emptyText.Text = ex is FileNotFoundException ? GitRepo.NotInstalled : ex.Message;
                _init.IsVisible = false;
            }
        }
    }

    /// <summary>Selects the file at <paramref name="path"/> in the staged or the unstaged list; false when it is not there.</summary>
    public bool Select(string path, bool staged)
    {
        foreach (var item in _list.Items.OfType<ListBoxItem>())
        {
            if (item.Tag is Entry entry && entry.Change.Path == path && entry.Staged == staged)
            {
                _list.SelectedItem = item;
                return true;
            }
        }

        return false;
    }

    /// <summary>Shows the diff of <paramref name="entry"/>: its staged part under Staged, the rest under Changes.</summary>
    public async Task ShowDiffAsync(Entry? entry)
    {
        if (entry is null || Status is not { } status)
        {
            _diffScroll.IsVisible = false;
            return;
        }

        string diff;
        try
        {
            diff = await GitRepo.DiffAsync(status.Root, entry.Change, entry.Staged);
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException)
        {
            diff = ex.Message;
        }

        if (!ReferenceEquals(Selected, entry) && Selected != entry)
        {
            return;
        }

        _diff.Text = null;
        _diff.Inlines ??= [];
        _diff.Inlines.Clear();
        foreach (string line in diff.Split('\n'))
        {
            var run = new Run(line + "\n");
            string? brush = line switch
            {
                _ when line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal) => null,
                _ when line.StartsWith('+') => "StudioSuccessBrush",
                _ when line.StartsWith('-') => "StudioErrorBrush",
                _ when line.StartsWith("@@", StringComparison.Ordinal) => "StudioAccentBrush",
                _ => null,
            };
            if (brush is not null && Application.Current?.TryFindResource(brush, Application.Current.ActualThemeVariant, out object? found) == true && found is IBrush color)
            {
                run.Foreground = color;
            }

            _diff.Inlines.Add(run);
        }

        _diffScroll.IsVisible = diff.Length > 0;
    }

    /// <summary>Stages <paramref name="entry"/> when it is not staged, and unstages it when it is.</summary>
    public Task<bool> ToggleAsync(Entry? entry)
        => entry is null ? Task.FromResult(false) : entry.Staged ? UnstageAsync(entry.Change) : StageAsync(entry.Change);

    /// <summary>Stages a file (git add).</summary>
    public async Task<bool> StageAsync(GitChange change)
        => Status is { } status && await DoAsync(GitRepo.StageAsync(status.Root, [change.Path]), $"Staged {change.Path}", change.Path, staged: true);

    /// <summary>Takes a file out of the next commit; the change stays in the folder.</summary>
    public async Task<bool> UnstageAsync(GitChange change)
        => Status is { } status && await DoAsync(GitRepo.UnstageAsync(status.Root, change.OldPath is { } old ? [old, change.Path] : [change.Path], status.NoCommits),
            $"Unstaged {change.Path}", change.Path, staged: false);

    /// <summary>Stages every changed file.</summary>
    public async Task<bool> StageAllAsync()
    {
        if (Status is not { } status || !status.Unstaged.Any())
        {
            return false;
        }

        return await DoAsync(GitRepo.StageAsync(status.Root, ["."]), "Staged every change", null, false);
    }

    /// <summary>Commits what is staged with the message in the box; returns whether git made the commit.</summary>
    public async Task<bool> CommitAsync()
    {
        if (Status is not { } status)
        {
            return false;
        }

        string message = CommitMessage.Trim();
        if (message.Length == 0)
        {
            _summary.Text = "Write a commit message first.";
            _message.Focus();
            return false;
        }

        if (!status.Staged.Any())
        {
            _summary.Text = "Nothing is staged. Stage files by double-clicking them, or use Stage all.";
            return false;
        }

        _commit.IsEnabled = false;
        _summary.Text = "Committing…";
        try
        {
            var result = await GitRepo.CommitAsync(status.Root, message);
            if (!result.Success)
            {
                _summary.Text = "git commit failed: " + result.Message;
                return false;
            }

            CommitMessage = "";
            await RefreshAsync();
            _summary.Text = $"Committed: {FirstLine(result.Output)}";
            return true;
        }
        catch (FileNotFoundException ex)
        {
            _summary.Text = ex.Message;
            return false;
        }
        finally
        {
            _commit.IsEnabled = true;
        }
    }

    private async Task InitAsync()
    {
        if (_folder is not { } folder)
        {
            return;
        }

        try
        {
            var result = await GitRepo.InitAsync(folder);
            _summary.Text = result.Success ? $"Created a repository in {folder}" : "git init failed: " + result.Message;
        }
        catch (FileNotFoundException ex)
        {
            _summary.Text = ex.Message;
        }

        await RefreshAsync();
    }

    private async Task<bool> DoAsync(Task<GitResult> action, string done, string? path, bool staged)
    {
        GitResult result;
        try
        {
            result = await action;
        }
        catch (FileNotFoundException ex)
        {
            _summary.Text = ex.Message;
            return false;
        }

        await RefreshAsync();
        _summary.Text = result.Success ? done : result.Message;
        if (result.Success && path is not null)
        {
            Select(path, staged);
        }

        return result.Success;
    }

    private void Fill(string? signing = null, string? lastCommit = null)
    {
        _list.Items.Clear();
        var status = Status;
        _empty.IsVisible = status is null;
        _body.IsVisible = status is not null;
        _top.IsVisible = status is not null;
        _init.IsVisible = _folder is not null;
        _emptyText.Text = _folder is null
            ? "Open a project folder to see its changes."
            : "The project is not in a Git repository. Create one to keep its history.";
        if (status is null)
        {
            _diffScroll.IsVisible = false;
            _branch.Text = "";
            return;
        }

        var parts = new List<string> { status.Branch ?? "detached HEAD" };
        if (status.Upstream is { } upstream)
        {
            parts[0] += " → " + upstream;
        }

        if (status.Ahead > 0)
        {
            parts.Add($"{status.Ahead} to push");
        }

        if (status.Behind > 0)
        {
            parts.Add($"{status.Behind} to pull");
        }

        parts.Add(signing is null ? "commits not signed" : $"commits signed ({signing})");
        _branch.Text = string.Join(" · ", parts);
        ToolTip.SetTip(_branch, lastCommit is null ? "No commits yet" : "Last commit: " + lastCommit);

        var staged = status.Staged.ToList();
        var unstaged = status.Unstaged.ToList();
        if (staged.Count > 0)
        {
            _list.Items.Add(Header($"Staged ({staged.Count})"));
            foreach (var change in staged)
            {
                _list.Items.Add(Row(new Entry(change, true)));
            }
        }

        if (unstaged.Count > 0)
        {
            _list.Items.Add(Header($"Changes ({unstaged.Count})"));
            foreach (var change in unstaged)
            {
                _list.Items.Add(Row(new Entry(change, false)));
            }
        }

        _stageAll.IsEnabled = unstaged.Count > 0;
        _commit.IsEnabled = staged.Count > 0;
        if (staged.Count == 0 && unstaged.Count == 0)
        {
            _diffScroll.IsVisible = false;
        }

        _summary.Text = staged.Count == 0 && unstaged.Count == 0
            ? "No changes" + (lastCommit is null ? "" : $" since {lastCommit}")
            : $"{Count(staged.Count, "file")} staged, {Count(unstaged.Count, "file")} not staged";
    }

    private static ListBoxItem Header(string text) => new()
    {
        Content = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 12 },
        IsEnabled = false,
        Padding = new Thickness(4, 6, 4, 2),
    };

    private ListBoxItem Row(Entry entry)
    {
        var change = entry.Change;
        string kind = change.Kind(entry.Staged);
        string name = change.Path;
        string? folder = Path.GetDirectoryName(name.Replace('/', Path.DirectorySeparatorChar));
        var row = new DockPanel { LastChildFill = true };
        var badge = new TextBlock
        {
            Text = kind,
            Classes = { "hint" },
            FontSize = 11,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (kind is "conflict" or "deleted" && Application.Current?.FindResource("StudioErrorBrush") is IBrush red)
        {
            badge.Foreground = red;
        }

        SetDock(badge, Avalonia.Controls.Dock.Right);
        row.Children.Add(badge);
        row.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(name) + (string.IsNullOrEmpty(folder) ? "" : "  " + folder.Replace(Path.DirectorySeparatorChar, '/')),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        ToolTip.SetTip(row, change.OldPath is { } old ? $"{old} → {name}" : name);
        var item = new ListBoxItem { Content = row, Tag = entry, Padding = new Thickness(14, 2, 4, 2) };
        string full = Status is { } status ? Path.Combine(status.Root, name.Replace('/', Path.DirectorySeparatorChar)) : name;
        item.ContextMenu = Ui.Menu(
            Ui.Item(entry.Staged ? "Unstage" : "Stage", () => _ = ToggleAsync(entry)),
            Ui.Item("Open the file", () => FileOpened?.Invoke(full), enabled: File.Exists(full)),
            Ui.Item("Copy the path", () => Copy(name)));
        return item;
    }

    private void Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
        }
    }

    private static string FirstLine(string text) => text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";

    private static string Count(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";
}
