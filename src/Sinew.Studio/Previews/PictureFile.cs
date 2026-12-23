using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Sinew.Studio.Previews;

/// <summary>A picture made of pixels (PNG, JPEG, GIF, WebP, BMP or ICO), with the frames of an animated one.</summary>
internal sealed class PictureFile : PreviewFile
{
    private readonly Lock _gate = new();
    private readonly SKData _data;
    private readonly SKCodec _codec;
    private readonly SKCodecFrameInfo[] _frames;
    private readonly SKBitmap _canvas;
    private int _drawn = -1;
    private bool _disposed;

    public PictureFile(byte[] bytes)
    {
        _data = SKData.CreateCopy(bytes);
        if (SKCodec.Create(_data) is not { } codec)
        {
            _data.Dispose();
            throw new InvalidDataException("it is not a picture that can be read");
        }

        _codec = codec;
        _frames = codec.FrameInfo;
        if ((double)codec.Info.Width * codec.Info.Height > MaxPixels * 4)
        {
            _codec.Dispose();
            _data.Dispose();
            throw new InvalidDataException("the picture is too large to show");
        }

        _canvas = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    public override int PageCount => 1;

    public override Size PageSize(int page) => new(_canvas.Width, _canvas.Height);

    public override string Description => FrameCount > 1 ? $"{_canvas.Width} × {_canvas.Height}, {FrameCount} frames" : $"{_canvas.Width} × {_canvas.Height}";

    /// <summary>How many frames an animated picture has; 1 for one that stands still.</summary>
    public int FrameCount => Math.Max(1, _frames.Length);

    /// <summary>How long a frame stays, as browsers show it: a tenth of a second when the file says next to nothing.</summary>
    public TimeSpan FrameTime(int frame)
        => TimeSpan.FromMilliseconds(frame < _frames.Length && _frames[frame].Duration > 10 ? _frames[frame].Duration : 100);

    /// <summary>The picture at its own size; the view stretches it.</summary>
    public override Bitmap Render(int page, double scale) => RenderFrame(0);

    /// <summary>Draws a frame of an animated picture.</summary>
    public Bitmap RenderFrame(int frame)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (frame != _drawn)
            {
                // A frame often holds only what changed since the one before, which is still on the canvas.
                int needs = frame < _frames.Length ? _frames[frame].RequiredFrame : -1;
                bool onCanvas = needs >= 0 && needs == _drawn;
                if (!onCanvas)
                {
                    _canvas.Erase(SKColors.Transparent);
                }

                var options = _frames.Length <= 1 ? SKCodecOptions.Default : onCanvas ? new SKCodecOptions(frame, needs) : new SKCodecOptions(frame);
                var result = _codec.GetPixels(_canvas.Info, _canvas.GetPixels(), _canvas.RowBytes, options);
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput or SKCodecResult.ErrorInInput))
                {
                    _drawn = -1;
                    throw new InvalidDataException($"the picture cannot be read ({result})");
                }

                _drawn = frame;
            }

            return ToBitmap(_canvas);
        }
    }

    /// <summary>An Avalonia bitmap with a copy of <paramref name="source"/>'s pixels.</summary>
    internal static Bitmap ToBitmap(SKBitmap source)
        => new(PixelFormat.Bgra8888, AlphaFormat.Premul, source.GetPixels(), new PixelSize(source.Width, source.Height), new Vector(96, 96), source.RowBytes);

    public override void Dispose()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                _canvas.Dispose();
                _codec.Dispose();
                _data.Dispose();
            }
        }
    }
}
