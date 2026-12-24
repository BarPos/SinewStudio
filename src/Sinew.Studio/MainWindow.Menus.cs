using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Sinew.Studio.Editor;
using Sinew.Studio.Views;

namespace Sinew.Studio;

/// <summary>The right-click menus of the editor, the tabs and the Files pane, and what their items do.</summary>
public sealed partial class MainWindow
{
    private static KeyModifiers PlatformKey => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>A menu item that runs the command <paramref name="title"/>, showing its shortcut as set now.</summary>
    private MenuItem CommandItem(string title, string? header = null, bool enabled = true)
    {
        var command = Commands.FirstOrDefault(c => c.Title == title);
        return Ui.Item(header ?? title, () => _ = command?.Run(), command?.Shortcut?.Gesture, enabled && command is not null);
    }

    /// <summary>
    /// The script editor's right-click menu: run, the clipboard, editing commands and help. It is built as it opens, so
    /// it shows the shortcuts of the keymap in use and only what fits the file in front.
    /// </summary>
    private void SetUpEditorMenu()
    {
        var menu = new ContextMenu();
        menu.Opening += (_, _) => Ui.Fill(menu, EditorMenuItems());
        _editor.TextArea.ContextMenu = menu;
        // A right click outside the selection moves the cursor there first, so Run line and Look up act on that spot.
        _editor.TextArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(_editor.TextArea).Properties.IsRightButtonPressed
                || _editor.GetPositionFromPoint(e.GetPosition(_editor)) is not { } position)
            {
                return;
            }

            int offset = _editor.Document.GetOffset(position.Location);
            if (_editor.SelectionLength == 0 || offset < _editor.SelectionStart || offset > _editor.SelectionStart + _editor.SelectionLength)
            {
                _editor.SelectionLength = 0;
                _editor.CaretOffset = offset;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>The editor menu's items for the file in front, for the menu and the smoke test.</summary>
    internal MenuItem?[] EditorMenuItems()
    {
        bool sinew = _active.Kind == FileKind.Sinew;
        bool selected = _editor.SelectionLength > 0;
        return
        [
            CommandItem("Run line or selection", selected ? "Run selection" : "Run line", sinew),
            CommandItem("Run file", enabled: sinew),
            null,
            Ui.Item("Cut", _editor.Cut, new KeyGesture(Key.X, PlatformKey), selected && !_editor.IsReadOnly),
            Ui.Item("Copy", _editor.Copy, new KeyGesture(Key.C, PlatformKey), selected),
            Ui.Item("Paste", _editor.Paste, new KeyGesture(Key.V, PlatformKey), !_editor.IsReadOnly),
            Ui.Item("Select all", _editor.SelectAll, new KeyGesture(Key.A, PlatformKey)),
            null,
            sinew ? CommandItem("Comment or uncomment lines") : null,
            sinew ? CommandItem("Insert a pipe ( | )") : null,
            sinew ? CommandItem("Format the file") : null,
            sinew ? CommandItem("Rename the name…", "Rename…") : null,
            sinew ? CommandItem("Go to definition") : null,
            sinew ? CommandItem("Find references") : null,
            sinew ? CommandItem("Suggest code with AI (Alt+\\)", "Suggest code with AI") : null,
            null,
            sinew ? CommandItem("Look up the word at the cursor", "Look up in the Sinew reference") : null,
            _active.Path is { } path ? Ui.Item("Copy path", () => _ = CopyTextAsync(path)) : null,
            _active.Path is { } shown ? Ui.Item(RevealLabel, () => Reveal(shown)) : null,
        ];
    }

    /// <summary>"Reveal in Finder" on macOS, as each system names it.</summary>
    internal static string RevealLabel => OperatingSystem.IsMacOS() ? "Reveal in Finder" : OperatingSystem.IsWindows() ? "Show in Explorer" : "Show in the file manager";

    /// <summary>Does what the person picked in the Files pane's right-click menu.</summary>
    internal async Task OnFileActionAsync(FileAction action, string path)
    {
        try
        {
            switch (action)
            {
                case FileAction.Open:
                    await OpenFromFilesAsync(path);
                    break;
                case FileAction.OpenAsText:
                    await OpenFileAsync(path, asText: true);
                    break;
                case FileAction.OpenElsewhere:
                    OpenElsewhere(path);
                    break;
                case FileAction.ShowInReports:
                    ShowPage(path);
                    break;
                case FileAction.Run:
                    await OpenFromFilesAsync(path);
                    if (SamePath(path, _active.Path))
                    {
                        _lastRun = default;
                        await RunFileOnceAsync();
                    }

                    break;
                case FileAction.Import:
                    await ImportDataAsync(path);
                    break;
                case FileAction.NewFile:
                    await NewFileInAsync(path);
                    break;
                case FileAction.NewFolder:
                    await NewFolderInAsync(path);
                    break;
                case FileAction.Rename:
                    await RenameAsync(path);
                    break;
                case FileAction.Delete:
                    await DeleteAsync(path);
                    break;
                case FileAction.CopyPath:
                    await CopyTextAsync(path);
                    break;
                case FileAction.CopyRelativePath:
                    await CopyTextAsync(_project is null ? path : Path.GetRelativePath(_project, path).Replace('\\', '/'));
                    break;
                case FileAction.Reveal:
                    Reveal(path);
                    break;
                case FileAction.Refresh:
                    ShowProject();
                    break;
                case FileAction.NewProject:
                    await NewProjectAsync(path);
                    break;
                case FileAction.AddToSolution:
                    await SetMemberAsync(path, member: true);
                    break;
                case FileAction.RemoveFromSolution:
                    await SetMemberAsync(path, member: false);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetStatus($"Could not do that with {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    /// <summary>Asks for a name and makes an empty file in <paramref name="folder"/>, then opens it.</summary>
    internal async Task<string?> NewFileInAsync(string folder, string? name = null)
    {
        name ??= await Dialogs.AskTextAsync(this, "New file", $"Name of the new file in {Path.GetFileName(folder)}:", "untitled.snw", "Create");
        if (NewPath(folder, name) is not { } path)
        {
            return null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "");
        ShowProject();
        await OpenFileAsync(path);
        return path;
    }

    /// <summary>Asks for a name and makes a folder in <paramref name="folder"/>.</summary>
    internal async Task<string?> NewFolderInAsync(string folder, string? name = null)
    {
        name ??= await Dialogs.AskTextAsync(this, "New folder", $"Name of the new folder in {Path.GetFileName(folder)}:", "data", "Create");
        if (NewPath(folder, name) is not { } path)
        {
            return null;
        }

        Directory.CreateDirectory(path);
        ShowProject();
        SetStatus($"Made the folder {path}");
        return path;
    }

    /// <summary>Asks for a new name for a file or folder and renames it; open tabs follow.</summary>
    internal async Task<string?> RenameAsync(string path, string? name = null)
    {
        string old = Path.GetFileName(path);
        name ??= await Dialogs.AskTextAsync(this, "Rename", $"New name for {old}:", old, "Rename");
        if (name is null || name.Trim() == old || NewPath(Path.GetDirectoryName(path)!, name) is not { } target)
        {
            return null;
        }

        bool folder = Directory.Exists(path);
        if (folder)
        {
            Directory.Move(path, target);
        }
        else
        {
            File.Move(path, target);
        }

        foreach (var open in _openFiles.Where(f => f.Path is not null && Inside(f.Path, path)))
        {
            open.Path = target + open.Path![path.Length..];
            open.Kind = OpenFile.KindOf(open.Path);
            if (open == _active)
            {
                _file = open.Path;
            }
        }

        UpdateTitle();
        foreach (var open in _openFiles)
        {
            open.Tab.Title = open == _active ? _active.Tab.Title : open.Name + (open.Dirty ? " •" : "");
        }

        ShowProject();
        Watch();
        SetStatus($"Renamed {old} to {Path.GetFileName(target)}");
        return target;
    }

    /// <summary>Deletes a file or folder after asking; its open tabs close without saving.</summary>
    internal async Task<bool> DeleteAsync(string path, bool confirm = true)
    {
        bool folder = Directory.Exists(path);
        string name = Path.GetFileName(path);
        if (confirm)
        {
            string text = folder
                ? $"Delete the folder {name} and everything in it? This cannot be undone."
                : $"Delete {name}? This cannot be undone.";
            if (await Dialogs.ChooseAsync(this, "Delete " + name, text, "Delete", "Cancel") != "Delete")
            {
                return false;
            }
        }

        foreach (var open in _openFiles.Where(f => f.Path is not null && Inside(f.Path, path)).ToList())
        {
            _closingConfirmed = open;
            _factory.CloseDockable(open.Tab);
        }

        ClosePreviews(path);
        if (folder)
        {
            Directory.Delete(path, recursive: true);
        }
        else
        {
            File.Delete(path);
        }

        ShowProject();
        SetStatus($"Deleted {name}");
        return true;
    }

    private string? NewPath(string folder, string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars().Where(c => c is not '/' and not '\\').ToArray()) >= 0 || name.Split('/', '\\').Any(part => part is "" or "." or ".."))
        {
            SetStatus($"{name} is not a name a file can have");
            return null;
        }

        string path = Path.GetFullPath(Path.Combine(folder, name));
        if (File.Exists(path) || Directory.Exists(path))
        {
            SetStatus($"{name} already exists in {Path.GetFileName(folder)}");
            return null;
        }

        return path;
    }

    private static bool Inside(string path, string folderOrFile)
        => SamePath(path, folderOrFile)
            || path.StartsWith(folderOrFile.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private async Task CopyTextAsync(string text)
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            SetStatus("Copied " + text);
        }
    }

    /// <summary>Shows a file in Finder, Explorer or the file manager.</summary>
    private void Reveal(string path)
    {
        try
        {
            var start = OperatingSystem.IsMacOS() ? new ProcessStartInfo("open", ["-R", path])
                : OperatingSystem.IsWindows() ? new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                : new ProcessStartInfo("xdg-open", [Directory.Exists(path) ? path : Path.GetDirectoryName(path)!]);
            start.UseShellExecute = false;
            using var _ = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus($"Could not open the file manager: {ex.Message}");
        }
    }
}
