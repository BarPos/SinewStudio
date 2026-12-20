using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace Sinew.Studio.Views;

/// <summary>
/// The plots pane: the charts runs returned, drawn by Sinew's own renderer, with back and forward
/// through the history (as in RStudio) and Save as PNG.
/// </summary>
internal sealed class PlotsView : DockPanel
{
    /// <summary>How many charts the pane keeps; older ones drop off the start.</summary>
    public const int HistoryLimit = 50;

    private readonly List<byte[]> _history = [];
    private readonly Image _image;
    private readonly Control _hint;
    private readonly Button _back;
    private readonly Button _forward;
    private readonly Button _save;
    private readonly TextBlock _position;
    private int _index = -1;

    public PlotsView()
    {
        _back = Ui.Small("‹");
        _forward = Ui.Small("›");
        _save = Ui.Flat("Save PNG", "Save the chart on show as a PNG file");
        ToolTip.SetTip(_back, "Previous chart");
        ToolTip.SetTip(_forward, "Next chart");
        _position = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Classes = { "muted" }, Margin = new Avalonia.Thickness(4, 0) };
        _back.Click += (_, _) => GoTo(_index - 1);
        _forward.Click += (_, _) => GoTo(_index + 1);
        _save.Click += async (_, _) => await SaveAsync();
        var bar = new Border
        {
            Classes = { "pane-bar" },
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { _back, _forward, _position, _save },
            },
        };
        SetDock(bar, Avalonia.Controls.Dock.Top);
        Children.Add(bar);

        _image = new Image { Stretch = Stretch.Uniform, IsVisible = false, Margin = new Avalonia.Thickness(12) };
        _hint = Ui.EmptyState("No charts yet", "Charts from show and from lines that end in a chart appear here, such as\nshow chart(sales, x: month, y: total) + line()");
        Children.Add(new Panel { Children = { _hint, _image } });
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            if (_index < 0)
            {
                e.Cancel = true;
                return;
            }

            Ui.Fill(menu,
                Ui.Item("Previous chart", () => GoTo(_index - 1), enabled: _index > 0),
                Ui.Item("Next chart", () => GoTo(_index + 1), enabled: _index < _history.Count - 1),
                null,
                Ui.Item("Save as PNG…", () => _ = SaveAsync()),
                null,
                Ui.Item("Remove this chart", RemoveCurrent),
                Ui.Item("Remove all charts", Clear));
        };
        _image.ContextMenu = menu;
        UpdateButtons();
    }

    /// <summary>Takes the chart on show out of the history; the one before it (or after) shows instead.</summary>
    public void RemoveCurrent()
    {
        if (_index < 0)
        {
            return;
        }

        _history.RemoveAt(_index);
        if (_history.Count == 0)
        {
            Clear();
            return;
        }

        GoTo(Math.Min(_index, _history.Count - 1));
    }

    /// <summary>Empties the history.</summary>
    public void Clear()
    {
        _history.Clear();
        _index = -1;
        _image.Source = null;
        _image.IsVisible = false;
        _hint.IsVisible = true;
        Current?.Dispose();
        Current = null;
        UpdateButtons();
    }

    /// <summary>The chart on show, or null before the first one.</summary>
    public Bitmap? Current { get; private set; }

    /// <summary>The PNG of the chart on show, or null before the first one.</summary>
    public byte[]? CurrentPng => _index >= 0 && _index < _history.Count ? _history[_index] : null;

    /// <summary>How many charts the history holds.</summary>
    public int Count => _history.Count;

    /// <summary>Which chart is on show, counted from 0.</summary>
    public int Index => _index;

    /// <summary>Adds a chart to the end of the history and shows it.</summary>
    public void Show(byte[] png)
    {
        _history.Add(png);
        if (_history.Count > HistoryLimit)
        {
            _history.RemoveAt(0);
        }

        GoTo(_history.Count - 1);
    }

    public void GoTo(int index)
    {
        if (index < 0 || index >= _history.Count)
        {
            return;
        }

        _index = index;
        using var stream = new MemoryStream(_history[index]);
        var bitmap = new Bitmap(stream);
        Bitmap? old = Current;
        Current = bitmap;
        _image.Source = bitmap;
        _image.IsVisible = true;
        _hint.IsVisible = false;
        old?.Dispose();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _back.IsEnabled = _index > 0;
        _forward.IsEnabled = _index < _history.Count - 1;
        _save.IsEnabled = _index >= 0;
        _position.Text = _history.Count == 0 ? "" : $"{_index + 1} of {_history.Count}";
    }

    private async Task SaveAsync()
    {
        if (_index < 0 || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the chart",
            SuggestedFileName = "chart.png",
            DefaultExtension = "png",
            FileTypeChoices = [FilePickerFileTypes.ImagePng],
            ShowOverwritePrompt = true,
        });
        if (file is null)
        {
            return;
        }

        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(_history[_index]);
    }
}
