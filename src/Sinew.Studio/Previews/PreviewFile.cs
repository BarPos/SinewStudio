using Avalonia;
using Avalonia.Media.Imaging;

namespace Sinew.Studio.Previews;

/// <summary>A file Studio shows as pages in a tab instead of as text: a PDF, or a picture (one page).</summary>
internal abstract class PreviewFile : IDisposable
{
    /// <summary>The most pixels one page is drawn with; a page zoomed further is drawn at this size and stretched.</summary>
    protected const double MaxPixels = 40_000_000;

    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".svg",
    };

    /// <summary>Documents that other programs open: Studio hands them to the system.</summary>
    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".doc", ".rtf", ".odt", ".epub", ".xlsx", ".xls", ".ods", ".pptx",
    };

    /// <summary>Whether <paramref name="path"/> opens as a preview, by its extension.</summary>
    public static bool CanPreview(string path) => Path.GetExtension(path) is { Length: > 0 } extension && (IsPdf(path) || Pictures.Contains(extension));

    /// <summary>Whether <paramref name="path"/> is a document for another program, such as Word.</summary>
    public static bool OpensElsewhere(string path) => Documents.Contains(Path.GetExtension(path));

    public static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool IsSvg(string path) => string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads <paramref name="path"/>. Throws <see cref="InvalidDataException"/> when it is not what its name says.</summary>
    public static PreviewFile Open(string path)
    {
        // Shared with writers: a run may save the file again while it is on show.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        byte[] bytes = copy.ToArray();
        return IsPdf(path) ? new PdfFile(bytes) : IsSvg(path) ? new SvgFile(bytes) : new PictureFile(bytes);
    }

    /// <summary>How many pages there are; 1 for a picture.</summary>
    public abstract int PageCount { get; }

    /// <summary>The size of a page at 100%, in device-independent pixels.</summary>
    public abstract Size PageSize(int page);

    /// <summary>Draws a page at <paramref name="scale"/> times its size. Safe to call from any thread.</summary>
    public abstract Bitmap Render(int page, double scale);

    /// <summary>What the toolbar says about the file, such as its size in pixels.</summary>
    public abstract string Description { get; }

    public abstract void Dispose();

    /// <summary>The size in pixels to draw <paramref name="size"/> at, within <see cref="MaxPixels"/>.</summary>
    protected static PixelSize PixelsFor(Size size, double scale)
    {
        double pixels = size.Width * size.Height * scale * scale;
        if (pixels > MaxPixels)
        {
            scale *= Math.Sqrt(MaxPixels / pixels);
        }

        return new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)));
    }
}
