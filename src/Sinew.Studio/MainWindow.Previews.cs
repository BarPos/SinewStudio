using System.Diagnostics;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Core;
using Sinew.Studio.Previews;
using Sinew.Studio.Projects;
using Sinew.Studio.Session;
using Sinew.Studio.Views;

namespace Sinew.Studio;

/// <summary>Files shown as pages instead of text, what a run saved, and packages the session has yet to see.</summary>
public partial class MainWindow
{
    private readonly List<(Document Document, PreviewView View)> _previews = [];

    /// <summary>The previews open in tabs, for the smoke test.</summary>
    internal IReadOnlyList<PreviewView> Previews => [.. _previews.Select(p => p.View)];

    /// <summary>Shows a PDF or a picture in a tab next to the editor, or goes to the tab it already has.</summary>
    internal PreviewView OpenPreview(string path)
    {
        string full = Path.GetFullPath(path);
        var open = _previews.FirstOrDefault(p => SamePath(full, p.View.FilePath) && IsPlaced(p.Document));
        if (open.View is null)
        {
            var view = new PreviewView(full);
            view.OpenElsewhereRequested += OpenElsewhere;
            view.OpenAsTextRequested += async file => await OpenFileAsync(file, asText: true);
            open = (new Document { Id = "Preview:" + full, Title = Path.GetFileName(full), Content = view, CanClose = true }, view);
            _previews.Add(open);
            _factory.AddDockable(_documents, open.Document);
        }

        open.View.Reload();
        _factory.SetActiveDockable(open.Document);
        _factory.SetFocusedDockable(_documents, open.Document);
        SetStatus(open.View.Problem ?? $"Opened {full}");
        return open.View;
    }

    /// <summary>Lets go of a preview whose tab was closed.</summary>
    private void ForgetPreview(IDockable? closed)
    {
        int at = _previews.FindIndex(p => ReferenceEquals(p.Document, closed));
        if (at >= 0)
        {
            _previews[at].View.Dispose();
            _previews.RemoveAt(at);
        }
    }

    private void ClosePreviews(string fileOrFolder)
    {
        foreach (var (document, _) in _previews.Where(p => Inside(p.View.FilePath, fileOrFolder)).ToList())
        {
            _factory.CloseDockable(document);
        }
    }

    /// <summary>
    /// Opens a file a run saved where it is best seen: a PDF or picture in a tab, a page in Reports, a Word or Excel
    /// file in its own program, and anything else in the editor.
    /// </summary>
    internal async Task OpenSavedAsync(string path)
    {
        if (!File.Exists(path))
        {
            SetStatus($"{path} is not there any more");
        }
        else if (IsPage(path))
        {
            ShowPage(path);
        }
        else
        {
            await OpenFromFilesAsync(path);
        }
    }

    private static bool IsPage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".html" or ".htm";

    /// <summary>Shows an HTML file in the Reports pane.</summary>
    private void ShowPage(string path)
    {
        ShowReportsPane();
        _reports.ShowFile(path);
        SetStatus($"Showing {path} in Reports");
    }

    /// <summary>Opens a file in the program this computer uses for it.</summary>
    private void OpenElsewhere(string path)
    {
        try
        {
            var start = OperatingSystem.IsWindows() ? new ProcessStartInfo(path) { UseShellExecute = true }
                : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [path]) { UseShellExecute = false };
            using var _ = Process.Start(start);
            SetStatus($"Opening {Path.GetFileName(path)} in its own program");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus($"Could not open {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    /// <summary>Shows the licences of the libraries Studio ships that ask for it.</summary>
    internal ValueView ShowLicences()
    {
        using var reader = new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt")!);
        return ShowText("Third-party licences", "licences", reader.ReadToEnd());
    }

    /// <summary>
    /// After the project's packages changed: the session read them when it started, so use of a new one needs a fresh
    /// session. With values bound it asks first, because they are removed.
    /// </summary>
    internal async Task OnPackagesChangedAsync()
    {
        if (_project is not { } project)
        {
            return;
        }

        int count = _environment.Bindings.Count;
        if (count > 0)
        {
            string? answer = await Dialogs.ChooseAsync(this, "The packages changed",
                $"The console uses the changed packages in a new session. Start one now? It removes the {(count == 1 ? "value" : $"{count} values")} in the environment; files stay as they are.",
                "New session", "Later");
            if (answer != "New session")
            {
                SetStatus("The console keeps the packages it started with until a new session (Console: Start a new session)");
                return;
            }
        }

        await ReloadSessionAsync(project, "the packages changed");
    }

    /// <summary>Starts the console session afresh, in the same project.</summary>
    internal Task NewSessionAsync() => ReloadSessionAsync(_session.ProjectDirectory ?? _project ?? _session.BaseDirectory, "started by hand");

    /// <summary>Puts the pages of the project's installed packages in the Help pane.</summary>
    private void ShowPackagePages(IReadOnlyList<PackageEntry> packages)
        => _help.SetPackagePages(_project is { } project ? Help.PackagePages.Read(project, packages) : []);
}
