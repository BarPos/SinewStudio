using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Sinew.Studio.Previews;

/// <summary>A PDF, drawn by PDFium (the library Chrome uses), so it looks the same on every platform.</summary>
internal sealed class PdfFile : PreviewFile
{
    // PDFium is not thread-safe: every call into it happens under this lock.
    private static readonly Lock Gate = new();
    private static bool _started;

    private readonly Size[] _sizes;
    private GCHandle _bytes;
    private nint _document;

    public PdfFile(byte[] bytes)
    {
        lock (Gate)
        {
            if (!_started)
            {
                FPDF_InitLibrary();
                _started = true;
            }

            // PDFium reads from the bytes for as long as the document is open.
            _bytes = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            _document = FPDF_LoadMemDocument64(_bytes.AddrOfPinnedObject(), (nuint)bytes.Length, 0);
            if (_document == 0)
            {
                ulong error = FPDF_GetLastError().Value;
                _bytes.Free();
                throw new InvalidDataException(error == PasswordError ? "the PDF needs a password" : "it is not a PDF that can be read");
            }

            _sizes = new Size[FPDF_GetPageCount(_document)];
            for (int i = 0; i < _sizes.Length; i++)
            {
                // Pages are measured in points, 72 to an inch.
                _sizes[i] = FPDF_GetPageSizeByIndexF(_document, i, out var size) != 0 && size is { Width: > 0, Height: > 0 }
                    ? new Size(size.Width * 96 / 72, size.Height * 96 / 72)
                    : new Size(794, 1123);
            }
        }
    }

    public override int PageCount => _sizes.Length;

    public override Size PageSize(int page) => _sizes[page];

    public override string Description => PageCount == 1 ? "1 page" : $"{PageCount} pages";

    public override Bitmap Render(int page, double scale)
    {
        var pixels = PixelsFor(_sizes[page], scale);
        var bitmap = new WriteableBitmap(pixels, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var target = bitmap.Lock();
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(_document == 0, this);
            nint surface = FPDFBitmap_CreateEx(pixels.Width, pixels.Height, Bgra, target.Address, target.RowBytes);
            if (surface == 0)
            {
                throw new InvalidDataException("there is not enough memory to draw the page");
            }

            try
            {
                _ = FPDFBitmap_FillRect(surface, 0, 0, pixels.Width, pixels.Height, new CULong(0xFFFFFFFF));
                nint opened = FPDF_LoadPage(_document, page);
                if (opened != 0)
                {
                    FPDF_RenderPageBitmap(surface, opened, 0, 0, pixels.Width, pixels.Height, 0, DrawAnnotations);
                    FPDF_ClosePage(opened);
                }
            }
            finally
            {
                FPDFBitmap_Destroy(surface);
            }
        }

        return bitmap;
    }

    public override void Dispose()
    {
        lock (Gate)
        {
            if (_document != 0)
            {
                FPDF_CloseDocument(_document);
                _document = 0;
                _bytes.Free();
            }
        }
    }

    private const int Bgra = 4;
    private const int DrawAnnotations = 1;
    private const ulong PasswordError = 4;
    private const string Library = "pdfium";

    [StructLayout(LayoutKind.Sequential)]
    private struct PageSizeF
    {
        public float Width;
        public float Height;
    }

    [DllImport(Library)]
    private static extern void FPDF_InitLibrary();

    [DllImport(Library)]
    private static extern CULong FPDF_GetLastError();

    [DllImport(Library)]
    private static extern nint FPDF_LoadMemDocument64(nint data, nuint size, nint password);

    [DllImport(Library)]
    private static extern void FPDF_CloseDocument(nint document);

    [DllImport(Library)]
    private static extern int FPDF_GetPageCount(nint document);

    [DllImport(Library)]
    private static extern int FPDF_GetPageSizeByIndexF(nint document, int page, out PageSizeF size);

    [DllImport(Library)]
    private static extern nint FPDF_LoadPage(nint document, int page);

    [DllImport(Library)]
    private static extern void FPDF_ClosePage(nint page);

    [DllImport(Library)]
    private static extern nint FPDFBitmap_CreateEx(int width, int height, int format, nint firstScan, int stride);

    [DllImport(Library)]
    private static extern int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, CULong color);

    [DllImport(Library)]
    private static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int left, int top, int width, int height, int rotate, int flags);

    [DllImport(Library)]
    private static extern void FPDFBitmap_Destroy(nint bitmap);
}
