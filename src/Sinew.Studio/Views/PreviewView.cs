using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Sinew.Studio.Previews;

namespace Sinew.Studio.Views;

/// <summary>
/// A tab with a PDF or a picture: its pages under each other, with zoom, and play and pause for an animated GIF.
/// It follows the file: when a run saves it again, the new version shows at the same place and zoom.
/// </summary>
internal sealed class PreviewView : DockPanel, IDisposable
{
    private const double MinZoom = 0.1;
    private const double MaxZoom = 8;
    private const double PageGap = 12;

    private readonly StackPanel _pages = new() { Spacing = PageGap, Margin = new Thickness(PageGap), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _message = new() { Classes = { "empty-text" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly TextBlock _place = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Classes = { "muted" }, Margin = new Thickness(4, 0) };
    private readonly TextBlock _zoomText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Classes = { "muted" }, MinWidth = 38, TextAlignment = TextAlignment.Center };
    private readonly Button _back = Ui.Small("‹", "Previous page");
    private readonly Button _forward = Ui.Small("›", "Next page");
    private readonly Button _play = Ui.Flat("Pause", "Stop or go on with the animation");
    private readonly DispatcherTimer _follow;
    private readonly DispatcherTimer _animation;
    private PreviewFile? _file;
    private (DateTime Written, long Length) _version;
    private bool _fit = true;
    private double _zoom = 1;
    private bool _paused;
    private int _frame;
    private int _generation;

    public PreviewView(string path)
    {
        FilePath = path;
        var zoomOut = Ui.Small("−", "Zoom out");
        var zoomIn = Ui.Small("+", "Zoom in");
        var fit = Ui.Flat("Fit", "Fit the width of the tab");
        var actual = Ui.Flat("100%", "Show at its own size");
        var elsewhere = Ui.Flat("Open in its app", "Open the file in the program this computer uses for it");
        var text = Ui.Flat("Open as text", "Show the drawing's source in the editor");
        text.IsVisible = PreviewFile.IsSvg(path);
        _play.IsVisible = false;
        _back.Click += (_, _) => GoTo(Page - 1);
        _forward.Click += (_, _) => GoTo(Page + 1);
        zoomOut.Click += (_, _) => Zoom /= 1.25;
        zoomIn.Click += (_, _) => Zoom *= 1.25;
        actual.Click += (_, _) => Zoom = 1;
        fit.Click += (_, _) => Fit();
        _play.Click += (_, _) => Paused = !Paused;
        elsewhere.Click += (_, _) => OpenElsewhereRequested?.Invoke(FilePath);
        text.Click += (_, _) => OpenAsTextRequested?.Invoke(FilePath);
        var bar = new Border
        {
            Classes = { "pane-bar" },
            Child = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemSpacing = 4,
                Children = { _back, _forward, _place, zoomOut, _zoomText, zoomIn, fit, actual, _play, text, elsewhere },
            },
        };
        SetDock(bar, Avalonia.Controls.Dock.Top);
        Children.Add(bar);

        _scroller = new ScrollViewer { Content = _pages, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        Children.Add(new Panel { Children = { _scroller, _message } });
        _scroller.ScrollChanged += (_, _) => DrawVisible();
        _scroller.SizeChanged += (_, _) => Arrange();
        _scroller.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);

        // Asks for the file's time now and then: it works the same for files replaced, on network drives and in any folder.
        _follow = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Reload());
        _animation = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => NextFrame());
        _follow.Stop();
        _animation.Stop();
        Reload();
    }

    /// <summary>Raised with the path when the person asks to open the file in its own program.</summary>
    public event Action<string>? OpenElsewhereRequested;

    /// <summary>Raised with the path when the person asks for an SVG drawing's source.</summary>
    public event Action<string>? OpenAsTextRequested;

    /// <summary>The file on show.</summary>
    public string FilePath { get; }

    /// <summary>Why the file cannot be shown, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>How many pages the file has, or 0 when it cannot be shown.</summary>
    public int PageCount => _file?.PageCount ?? 0;

    /// <summary>How many times the file was read, for the smoke test.</summary>
    public int Loads { get; private set; }

    /// <summary>The pages drawn so far (those near the visible part), for the smoke test.</summary>
    public int DrawnPages => Sheets.Count(s => s.Picture is not null);

    /// <summary>The page at the top of the visible part, from 0.</summary>
    public int Page
    {
        get
        {
            double top = _scroller.Offset.Y + (_scroller.Viewport.Height / 3);
            int page = 0;
            foreach (var sheet in Sheets)
            {
                if (sheet.Bounds.Top + PageGap <= top)
                {
                    page = sheet.Index;
                }
            }

            return page;
        }
    }

    /// <summary>The zoom, where 1 is the file's own size. Setting it stops fitting the width.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            _fit = false;
            SetZoom(value);
        }
    }

    /// <summary>Whether an animated picture stands still.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            _play.Content = value ? "Play" : "Pause";
            Animate();
        }
    }

    private IEnumerable<Sheet> Sheets => _pages.Children.OfType<Sheet>();

    private double Density => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>Fits pages to the width of the tab, and follows it; a small picture stays at its own size.</summary>
    public void Fit()
    {
        _fit = true;
        Arrange();
    }

    /// <summary>Scrolls to a page, from 0.</summary>
    public void GoTo(int page)
    {
        if (Sheets.ElementAtOrDefault(page) is { } sheet)
        {
            _scroller.Offset = new Vector(_scroller.Offset.X, sheet.Bounds.Top);
        }
    }

    /// <summary>Reads the file again when it changed on disk since it was last read.</summary>
    public void Reload()
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists)
        {
            // It may be about to be written again; what was read stays on show until then.
            if (_file is null)
            {
                Fail("The file is not there any more.");
            }

            return;
        }

        var version = (info.LastWriteTimeUtc, info.Length);
        if (version == _version)
        {
            return;
        }

        PreviewFile file;
        try
        {
            file = PreviewFile.Open(FilePath);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Often a file still being written: the next change brings the rest. Keep the last good version meanwhile.
            if (ex is InvalidDataException)
            {
                _version = version;
            }

            if (_file is null)
            {
                Fail($"Studio cannot show {Path.GetFileName(FilePath)}: {ex.Message}.");
            }

            return;
        }
        catch (DllNotFoundException)
        {
            _version = version;
            Fail("This build of Studio has no PDF library, so it cannot show PDFs.");
            return;
        }

        _version = version;
        Show(file);
    }

    private void Fail(string problem)
    {
        Problem = problem;
        _message.Text = problem;
        _message.IsVisible = true;
    }

    private void Show(PreviewFile file)
    {
        var offset = _scroller.Offset;
        _generation++;
        Clear();
        _file = file;
        _frame = 0;
        Loads++;
        Problem = null;
        _message.IsVisible = false;
        for (int i = 0; i < file.PageCount; i++)
        {
            _pages.Children.Add(new Sheet(i, file.PageSize(i)));
        }

        bool paged = file.PageCount > 1;
        _back.IsVisible = paged;
        _forward.IsVisible = paged;
        _play.IsVisible = file is PictureFile { FrameCount: > 1 };
        Arrange();
        _scroller.UpdateLayout();
        _scroller.Offset = offset;
        DrawVisible();
        Animate();
    }

    private void Arrange()
    {
        if (_file is null)
        {
            return;
        }

        if (_fit && _scroller.Viewport.Width > 0 && PageCount > 0)
        {
            double widest = Sheets.Max(s => s.PageSize.Width);
            double fitted = (_scroller.Viewport.Width - (2 * PageGap)) / widest;
            SetZoom(_file is PdfFile ? Math.Min(fitted, 2) : Math.Min(fitted, 1));
        }
        else
        {
            SetZoom(_zoom);
        }
    }

    private void SetZoom(double zoom)
    {
        double before = _zoom;
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _zoomText.Text = $"{Math.Round(_zoom * 100)}%";
        foreach (var sheet in Sheets)
        {
            sheet.Width = sheet.PageSize.Width * _zoom;
            sheet.Height = sheet.PageSize.Height * _zoom;
        }

        if (Math.Abs(before - _zoom) > 0.0001 && _scroller.Offset != default)
        {
            // Keep the same part of the page in view.
            var offset = _scroller.Offset * (_zoom / before);
            _scroller.UpdateLayout();
            _scroller.Offset = offset;
        }

        Dispatcher.UIThread.Post(DrawVisible, DispatcherPriority.Background);
    }

    /// <summary>Draws the pages in view and the next one, and lets go of those far away.</summary>
    private void DrawVisible()
    {
        if (_file is not { } file)
        {
            return;
        }

        int page = Page;
        _back.IsEnabled = page > 0;
        _forward.IsEnabled = page < PageCount - 1;
        _place.Text = PageCount > 1 ? $"{page + 1} of {PageCount}" : file.Description;
        double height = Math.Max(_scroller.Viewport.Height, 1);
        double top = _scroller.Offset.Y;
        // A picture made of pixels is drawn once, at its own size.
        double scale = file is PictureFile ? 1 : _zoom * Density;
        foreach (var sheet in Sheets)
        {
            bool near = sheet.Bounds.Bottom > top - height && sheet.Bounds.Top < top + (2 * height);
            if (!near)
            {
                sheet.Release();
            }
            else if (_scroller.Viewport.Height > 0 && Math.Abs(sheet.Scale - scale) > 0.001)
            {
                sheet.Scale = scale;
                _ = DrawAsync(file, sheet, scale, _generation);
            }
        }
    }

    private async Task DrawAsync(PreviewFile file, Sheet sheet, double scale, int generation)
    {
        Bitmap picture;
        try
        {
            picture = await Task.Run(() =>
                // Zoomed on or scrolled past while it waited: nothing to draw any more.
                Volatile.Read(ref _generation) == generation && sheet.Scale == scale ? file.Render(sheet.Index, scale) : null!);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        catch (InvalidDataException ex)
        {
            if (generation == _generation)
            {
                Fail($"Studio cannot show {Path.GetFileName(FilePath)}: {ex.Message}.");
            }

            return;
        }

        if (picture is null)
        {
            return;
        }

        if (generation == _generation && sheet.Scale == scale)
        {
            sheet.Picture = picture;
        }
        else
        {
            picture.Dispose();
        }
    }

    private void Animate()
    {
        if (!_paused && IsAttachedToVisualTree && _file is PictureFile { FrameCount: > 1 } picture)
        {
            _animation.Interval = picture.FrameTime(_frame);
            _animation.Start();
        }
        else
        {
            _animation.Stop();
        }
    }

    private bool IsAttachedToVisualTree { get; set; }

    private void NextFrame()
    {
        if (_file is not PictureFile picture || Sheets.FirstOrDefault() is not { } sheet)
        {
            _animation.Stop();
            return;
        }

        _frame = (_frame + 1) % picture.FrameCount;
        try
        {
            sheet.Picture = picture.RenderFrame(_frame);
        }
        catch (InvalidDataException)
        {
            Paused = true;
            return;
        }

        _animation.Interval = picture.FrameTime(_frame);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            Zoom *= Math.Pow(1.1, e.Delta.Y);
            e.Handled = true;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        IsAttachedToVisualTree = true;
        Reload();
        _follow.Start();
        Animate();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        // A tab behind another one rests; it looks at the file again when it comes to the front.
        IsAttachedToVisualTree = false;
        _follow.Stop();
        _animation.Stop();
    }

    private void Clear()
    {
        foreach (var sheet in Sheets)
        {
            sheet.Release();
        }

        _pages.Children.Clear();
        _file?.Dispose();
        _file = null;
    }

    public void Dispose()
    {
        _generation++;
        _follow.Stop();
        _animation.Stop();
        Clear();
    }

    /// <summary>One page: a white sheet of the right size, with its picture once it is drawn.</summary>
    private sealed class Sheet : Border
    {
        private readonly Image _image = new() { Stretch = Stretch.Fill };

        public Sheet(int index, Size size)
        {
            Index = index;
            PageSize = size;
            Background = Brushes.White;
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 6, OffsetY = 1, Color = Color.FromArgb(60, 0, 0, 0) });
            Child = _image;
            RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        }

        public int Index { get; }

        public Size PageSize { get; }

        /// <summary>The scale the picture is (being) drawn at; 0 when there is none.</summary>
        public double Scale { get; set; }

        public Bitmap? Picture
        {
            get => _image.Source as Bitmap;
            set
            {
                var old = _image.Source as Bitmap;
                _image.Source = value;
                old?.Dispose();
            }
        }

        public void Release()
        {
            Scale = 0;
            Picture = null;
        }
    }
}
