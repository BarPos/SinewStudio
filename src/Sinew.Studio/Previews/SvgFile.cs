using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Svg.Skia;

namespace Sinew.Studio.Previews;

/// <summary>An SVG drawing, drawn again at every zoom so it stays sharp.</summary>
internal sealed class SvgFile : PreviewFile
{
    private readonly Lock _gate = new();
    private readonly SKSvg _svg = new();
    private readonly SKRect _bounds;
    private bool _disposed;

    public SvgFile(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            _bounds = _svg.Load(stream)?.CullRect ?? SKRect.Empty;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The reader throws many kinds of exceptions for files that are not SVG.
            _svg.Dispose();
            throw new InvalidDataException("it is not an SVG drawing that can be read", ex);
        }

        if (_bounds.Width <= 0 || _bounds.Height <= 0)
        {
            _svg.Dispose();
            throw new InvalidDataException("the SVG drawing is empty");
        }
    }

    public override int PageCount => 1;

    public override Size PageSize(int page) => new(_bounds.Width, _bounds.Height);

    public override string Description => $"{Math.Round(_bounds.Width)} × {Math.Round(_bounds.Height)}";

    public override Bitmap Render(int page, double scale)
    {
        using var pixels = Draw(scale);
        return PictureFile.ToBitmap(pixels);
    }

    /// <summary>An SVG drawing as a PNG at twice its size, as Sinew's own charts are drawn; null when it cannot be read.</summary>
    public static byte[]? ToPng(byte[] svg)
    {
        try
        {
            using var file = new SvgFile(svg);
            using var pixels = file.Draw(2);
            using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private SKBitmap Draw(double scale)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var size = PixelsFor(PageSize(0), scale);
            var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            canvas.Scale(size.Width / _bounds.Width, size.Height / _bounds.Height);
            canvas.Translate(-_bounds.Left, -_bounds.Top);
            canvas.DrawPicture(_svg.Picture);
            return bitmap;
        }
    }

    public override void Dispose()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                _svg.Dispose();
            }
        }
    }
}
