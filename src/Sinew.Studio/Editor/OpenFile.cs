using Avalonia.Controls;
using AvaloniaEdit.Document;
using Dock.Model.Avalonia.Controls;

namespace Sinew.Studio.Editor;

/// <summary>What kind of file a tab holds, which decides how the editor shows it.</summary>
internal enum FileKind
{
    /// <summary>A Sinew script (.snw), checked by the language server and run in the console.</summary>
    Sinew,

    /// <summary>A Sinew notebook (.snwnb), shown as cells.</summary>
    Notebook,

    /// <summary>A Markdown file, with a preview beside it.</summary>
    Markdown,

    /// <summary>Any other text file, such as .csv, .json or .toml.</summary>
    Text,
}

/// <summary>
/// One file open in a tab. The window has one editor and one notebook view; switching tabs puts this file's document
/// (with its own undo history) into the editor, so each tab keeps its text, caret and unsaved changes.
/// </summary>
internal sealed class OpenFile
{
    public OpenFile(string? path, FileKind kind, string text, string? savedText)
    {
        Path = path;
        Kind = kind;
        SavedText = savedText;
        if (kind == FileKind.Notebook)
        {
            NotebookText = text;
            Text = new TextDocument();
        }
        else
        {
            Text = new TextDocument(text);
        }

        Tab = new Document { Id = "File:" + Guid.NewGuid().ToString("N"), Title = Name, Content = Host, CanClose = true };
    }

    /// <summary>The file on disk, or null for a new file that was never saved.</summary>
    public string? Path { get; set; }

    public FileKind Kind { get; set; }

    /// <summary>The text of a script or text file; the editor shows this document while the tab is active.</summary>
    public TextDocument Text { get; }

    /// <summary>A notebook's text, kept while another tab is active.</summary>
    public string? NotebookText { get; set; }

    /// <summary>The text as last read from or written to disk, to tell unsaved changes and changes on disk apart.</summary>
    public string? SavedText { get; set; }

    public bool Dirty { get; set; }

    public int Caret { get; set; }

    /// <summary>The tab next to the other files.</summary>
    public Document Tab { get; }

    /// <summary>Holds the editor while this tab is active, and nothing otherwise.</summary>
    public ContentControl Host { get; } = new();

    public string Name => Path is null ? (Kind == FileKind.Notebook ? "untitled.snwnb" : "untitled.snw") : System.IO.Path.GetFileName(Path);

    /// <summary>Whether this is a new, empty file nobody has typed in, which opening another file replaces.</summary>
    public bool IsBlank => Path is null && !Dirty && (Kind == FileKind.Notebook ? string.IsNullOrWhiteSpace(NotebookText) : Text.TextLength == 0);

    public static FileKind KindOf(string? path) => System.IO.Path.GetExtension(path ?? "").ToLowerInvariant() switch
    {
        "" when path is null => FileKind.Sinew,
        ".snw" => FileKind.Sinew,
        ".snwnb" => FileKind.Notebook,
        ".md" or ".markdown" => FileKind.Markdown,
        _ => FileKind.Text,
    };

    /// <summary>
    /// Whether the file looks like text: no NUL bytes in its first 8 KB. Spreadsheets, pictures and other binary
    /// files are not opened in the editor.
    /// </summary>
    public static bool LooksLikeText(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> buffer = stackalloc byte[8192];
        int read = stream.Read(buffer);
        return !buffer[..read].Contains((byte)0);
    }
}
