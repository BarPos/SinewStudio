using Avalonia.Controls;
using Avalonia.Input;
using AvaloniaEdit.Search;
using Sinew.Studio.Editor;
using Sinew.Studio.Views;

namespace Sinew.Studio;

/// <summary>
/// Everyday comforts: Studio asks before quitting with unsaved files, comes back to the folder and files it had open,
/// remembers recent folders, and the editor has find and replace, go to line, zoom, word wrap and the caret's line
/// and column in the status bar.
/// </summary>
public sealed partial class MainWindow
{
    private const int RecentKept = 10;
    private const double DefaultFontSize = 13.5;
    private SearchPanel? _search;
    private readonly List<string> _closedFiles = [];

    /// <summary>Whether to reopen the last folder and files when Studio starts; on unless turned off in settings.json.</summary>
    internal static bool ReopenOnStart => StudioSettings.Load("reopenOnStart") != "false";

    /// <summary>Sets up the comforts; called once the editor exists.</summary>
    private void SetUpComforts()
    {
        _search = SearchPanel.Install(_editor);
        _editor.TextArea.Caret.PositionChanged += (_, _) => ShowCaret();
        if (double.TryParse(StudioSettings.Load("editorFontSize"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double size) && size is >= 8 and <= 40)
        {
            _editor.FontSize = size;
        }

        _editor.WordWrap = StudioSettings.Load("wordWrap") == "true";
        ShowCaret();
    }

    /// <summary>The comfort commands, for the palette, the shortcuts and the macOS menu.</summary>
    private IEnumerable<Palette.StudioCommand> ComfortCommands()
    {
        Palette.StudioCommand Command(string category, string title, Palette.Shortcut? shortcut, Action run)
            => new(category, title, shortcut, () =>
            {
                run();
                return Task.CompletedTask;
            });
        yield return Command("Edit", "Find…", new(Key.F, Command: true), () => OpenSearch(replace: false));
        yield return Command("Edit", "Replace…", OperatingSystem.IsMacOS() ? new(Key.F, Command: true, Alt: true) : new(Key.H, Command: true), () => OpenSearch(replace: true));
        yield return new("Go", "Go to line…", new(Key.G, Command: true), () => GoToLineAsync());
        yield return Command("View", "Zoom in", new(Key.OemPlus, Command: true), () => Zoom(+1));
        yield return Command("View", "Zoom out", new(Key.OemMinus, Command: true), () => Zoom(-1));
        yield return Command("View", "Reset zoom", new(Key.D0, Command: true), () => Zoom(0));
        yield return Command("View", "Word wrap on or off", new(Key.Z, Alt: true), ToggleWordWrap);
        yield return new("File", "Save all", new(Key.S, Command: true, Alt: true), () => SaveAllAsync());
        yield return new("File", "Reopen the closed tab", null, ReopenClosedAsync);
        yield return new("File", "Open a recent folder…", null, OpenRecentAsync);
    }

    /// <summary>Opens the find bar over the editor, with the selection (when one line) as the text to find.</summary>
    internal void OpenSearch(bool replace)
    {
        if (_search is null || IsNotebookOpen)
        {
            return;
        }

        string selected = _editor.SelectedText;
        if (selected.Length > 0 && !selected.Contains('\n', StringComparison.Ordinal))
        {
            _search.SearchPattern = selected;
        }

        _search.IsReplaceMode = replace;
        _search.Open();
        _search.Reactivate();
    }

    /// <summary>The caret's line and column in the status bar, for the smoke test.</summary>
    internal TextBlock CaretPosition => CaretText;

    /// <summary>The find bar, for the smoke test.</summary>
    internal SearchPanel? Search => _search;

    /// <summary>Asks for a line number (line or line:column) and moves the caret there.</summary>
    internal async Task GoToLineAsync(string? answer = null)
    {
        if (IsNotebookOpen)
        {
            return;
        }

        var document = _editor.Document;
        int current = document.GetLineByOffset(_editor.CaretOffset).LineNumber;
        answer ??= await Dialogs.AskTextAsync(this, "Go to line", $"Line number (1 to {document.LineCount}), or line:column:", current.ToString(System.Globalization.CultureInfo.InvariantCulture), "Go");
        if (answer is null)
        {
            return;
        }

        string[] parts = answer.Trim().Split(':', ',');
        if (!int.TryParse(parts[0], out int line))
        {
            SetStatus($"{answer} is not a line number");
            return;
        }

        line = Math.Clamp(line, 1, document.LineCount);
        var target = document.GetLineByNumber(line);
        int column = parts.Length > 1 && int.TryParse(parts[1], out int c) ? Math.Clamp(c, 1, target.Length + 1) : 1;
        _editor.CaretOffset = target.Offset + column - 1;
        _editor.TextArea.Caret.BringCaretToView();
        _editor.Focus();
    }

    private void ShowCaret()
    {
        if (IsNotebookOpen)
        {
            CaretText.Text = "";
            return;
        }

        var caret = _editor.TextArea.Caret;
        int selected = _editor.SelectionLength;
        CaretText.Text = $"Ln {caret.Line}, Col {caret.Column}" + (selected > 0 ? $" ({selected} selected)" : "");
    }

    /// <summary>Makes the editor's and the console's text bigger (+1), smaller (-1) or the usual size (0), and keeps it.</summary>
    internal void Zoom(int step)
    {
        double size = step == 0 ? DefaultFontSize : Math.Clamp(_editor.FontSize + step, 8, 40);
        _editor.FontSize = size;
        _console.TextSize = size - 0.5;
        StudioSettings.Save("editorFontSize", size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SetStatus($"Text size {size}");
    }

    private void ToggleWordWrap()
    {
        _editor.WordWrap = !_editor.WordWrap;
        StudioSettings.Save("wordWrap", _editor.WordWrap ? "true" : "false");
        SetStatus(_editor.WordWrap ? "Word wrap on" : "Word wrap off");
    }

    /// <summary>The open files with unsaved changes, the one in front included.</summary>
    internal List<OpenFile> UnsavedFiles()
    {
        _active.Dirty = _dirty;
        return [.. _openFiles.Where(f => f.Dirty)];
    }

    /// <summary>
    /// Saves every changed file (or those of them <paramref name="only"/> names); returns false when one was not saved
    /// (Save as was cancelled).
    /// </summary>
    internal async Task<bool> SaveAllAsync(IReadOnlyCollection<string>? only = null)
    {
        var front = _active;
        foreach (var file in UnsavedFiles().Where(f => only is null || (f.Path is { } path && only.Contains(path))))
        {
            await ActivateAsync(file);
            await SaveAsync(saveAs: false);
            if (_dirty)
            {
                return false;
            }
        }

        if (_openFiles.Contains(front))
        {
            await ActivateAsync(front);
        }

        return true;
    }

    /// <summary>
    /// Before the window closes: asks what to do with unsaved files. Returns false when the person cancelled, so the
    /// window stays open.
    /// </summary>
    private async Task<bool> ConfirmCloseAsync()
    {
        var unsaved = UnsavedFiles();
        if (unsaved.Count == 0 || App.Options.SmokeTest)
        {
            return true;
        }

        string names = string.Join(", ", unsaved.Take(5).Select(f => f.Name)) + (unsaved.Count > 5 ? $" and {unsaved.Count - 5} more" : "");
        string? choice = await Dialogs.ChooseAsync(this, "Quit Sinew Studio",
            $"{(unsaved.Count == 1 ? "This file has" : "These files have")} unsaved changes: {names}.", "Save all", "Don't save", "Cancel");
        return choice switch
        {
            "Save all" => await SaveAllAsync(),
            "Don't save" => true,
            _ => false,
        };
    }

    /// <summary>Keeps the folder and the files open now, to open them again at the next start.</summary>
    private void RememberOpenFiles()
    {
        if (App.Options.SmokeTest)
        {
            return;
        }

        StudioSettings.Save("lastFolder", _project ?? "");
        StudioSettings.SaveList("lastFiles", _openFiles.Where(f => f.Path is not null).Select(f => f.Path!).Append(_active.Path ?? "").Where(p => p.Length > 0));
    }

    /// <summary>
    /// At start without a file or folder named: opens the folder and the files that were open when Studio last
    /// closed, the file in front last.
    /// </summary>
    private async Task ReopenLastAsync()
    {
        if (App.Options.SmokeTest || App.Options.File is not null || !ReopenOnStart)
        {
            return;
        }

        if (StudioSettings.Load("lastFolder") is { Length: > 0 } folder && Directory.Exists(folder))
        {
            OpenFolder(folder);
        }

        var files = StudioSettings.LoadList("lastFiles").Where(File.Exists).ToList();
        foreach (string file in files.Distinct(StringComparer.Ordinal).Concat(files.TakeLast(1)))
        {
            try
            {
                await OpenFileAsync(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Gone or unreadable since: skip it.
            }
        }
    }

    /// <summary>Puts <paramref name="folder"/> first in the recent folders.</summary>
    private static void RememberFolder(string folder)
    {
        if (App.Options.SmokeTest)
        {
            return;
        }

        var recent = StudioSettings.LoadList("recentFolders");
        recent.RemoveAll(f => SamePath(f, folder));
        recent.Insert(0, folder);
        StudioSettings.SaveList("recentFolders", recent.Take(RecentKept));
    }

    /// <summary>The recent folders that still exist, newest first.</summary>
    internal static List<string> RecentFolders() => [.. StudioSettings.LoadList("recentFolders").Where(Directory.Exists)];

    /// <summary>A submenu of the recent folders, for the Project menu.</summary>
    private MenuItem? RecentMenu()
    {
        var recent = RecentFolders().Where(f => _project is null || !SamePath(f, _project)).ToList();
        if (recent.Count == 0)
        {
            return null;
        }

        var menu = new MenuItem { Header = "Open recent" };
        Ui.Fill(menu, [.. recent.Select(f => (MenuItem?)Ui.Item($"{Path.GetFileName(f)}  —  {f}", () => OpenFolder(f)))]);
        return menu;
    }

    private async Task OpenRecentAsync()
    {
        var recent = RecentFolders();
        if (recent.Count == 0)
        {
            SetStatus("No recent folders yet");
            return;
        }

        if (await Dialogs.ChooseAsync(this, "Open a recent folder", "Which folder?", [.. recent.Take(4).Select(Path.GetFileName).OfType<string>(), "Cancel"]) is { } name && name != "Cancel"
            && recent.FirstOrDefault(f => Path.GetFileName(f) == name) is { } folder)
        {
            OpenFolder(folder);
        }
    }

    /// <summary>Notes a tab that closed, so Reopen the closed tab can bring it back.</summary>
    private void RememberClosed(OpenFile closed)
    {
        if (closed.Path is { } path)
        {
            _closedFiles.Remove(path);
            _closedFiles.Add(path);
        }
    }

    private async Task ReopenClosedAsync()
    {
        while (_closedFiles.Count > 0)
        {
            string path = _closedFiles[^1];
            _closedFiles.RemoveAt(_closedFiles.Count - 1);
            if (File.Exists(path))
            {
                await OpenFileAsync(path);
                return;
            }
        }

        SetStatus("No closed tab to reopen");
    }
}
