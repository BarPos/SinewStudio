using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Sinew.Studio.Views;

/// <summary>The plots pane: the last chart a run returned, drawn by Sinew's own renderer.</summary>
internal sealed class PlotsView : Border
{
    private readonly Image _image;
    private readonly TextBlock _hint;

    public PlotsView()
    {
        _image = new Image { Stretch = Stretch.Uniform, IsVisible = false };
        _hint = new TextBlock
        {
            Text = "Charts appear here. Try a line that ends in a chart, such as\nchart(read csv \"sales.csv\", x: month, y: total) + line()",
            Margin = new Avalonia.Thickness(12),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        };
        Child = new Panel { Children = { _hint, _image } };
        Padding = new Avalonia.Thickness(8);
    }

    /// <summary>The chart on show, or null before the first one.</summary>
    public Bitmap? Current { get; private set; }

    public void Show(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var bitmap = new Bitmap(stream);
        Bitmap? old = Current;
        Current = bitmap;
        _image.Source = bitmap;
        _image.IsVisible = true;
        _hint.IsVisible = false;
        old?.Dispose();
    }
}
