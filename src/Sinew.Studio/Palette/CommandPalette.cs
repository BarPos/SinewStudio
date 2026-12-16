using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sinew.Studio.Palette;

/// <summary>
/// A VS Code style quick pick over the window. In file mode (Ctrl+P) it lists the project's files; typing &gt; switches
/// to commands (Ctrl+Shift+P), where every Studio command is listed with its shortcut. Type to filter, arrows to move,
/// Enter to choose, Esc to close.
/// </summary>
internal sealed class CommandPalette : Border
{
    private const int MaxItems = 200;

    private readonly TextBox _query;
    private readonly ListBox _list;
    private readonly TextBlock _empty;
    private IReadOnlyList<StudioCommand> _commands = [];
    private IReadOnlyList<string> _files = [];
    private bool _filling;

    public CommandPalette()
    {
        Classes.Add("palette");
        Bind(BackgroundProperty, this.GetResourceObservable("StudioPanelBrush"));
        Bind(BorderBrushProperty, this.GetResourceObservable("StudioBorderBrush"));
        Width = 620;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 48, 0, 0);
        IsVisible = false;

        _query = new TextBox { Classes = { "palette-query" } };
        _query.TextChanged += (_, _) =>
        {
            if (!_filling)
            {
                Fill();
            }
        };
        _query.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
        _list = new ListBox
        {
            MaxHeight = 380,
            ItemTemplate = new FuncDataTemplate<PaletteItem>((item, _) => item is null ? new TextBlock() : Row(item)),
            Classes = { "palette-list" },
        };
        _list.DoubleTapped += async (_, _) => await ChooseAsync();
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await ChooseAsync();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        _empty = new TextBlock { Text = "No matches", Classes = { "hint" }, Margin = new Thickness(14, 8), IsVisible = false };
        Child = new StackPanel { Spacing = 6, Children = { _query, _empty, _list } };
    }

    /// <summary>Raised when the palette closes, chosen or not, so focus can go back to the editor.</summary>
    public event Action? Closed;

    /// <summary>Raised with the full path of a file chosen in file mode.</summary>
    public event Func<string, Task>? FileChosen;

    /// <summary>The folder file mode lists.</summary>
    public string? Root { get; private set; }

    /// <summary>The items on show, for tests.</summary>
    public IReadOnlyList<PaletteItem> Items => _list.ItemsSource as IReadOnlyList<PaletteItem> ?? [];

    public bool IsCommandMode => (_query.Text ?? "").StartsWith('>');

    /// <summary>Opens the palette on the commands.</summary>
    public void ShowCommands(IReadOnlyList<StudioCommand> commands) => Open(commands, null, ">");

    /// <summary>Opens the palette on the files under <paramref name="root"/>.</summary>
    public void ShowFiles(IReadOnlyList<StudioCommand> commands, string root) => Open(commands, root, "");

    /// <summary>Sets the query, as typing it would.</summary>
    public void Type(string text)
    {
        _filling = true;
        _query.Text = text;
        _filling = false;
        Fill();
    }

    private void Open(IReadOnlyList<StudioCommand> commands, string? root, string query)
    {
        _commands = commands;
        Root = root;
        _files = root is null ? [] : ProjectFiles.List(root);
        _filling = true;
        _query.Text = query;
        _filling = false;
        _query.CaretIndex = query.Length;
        Fill();
        IsVisible = true;
        _query.Focus();
    }

    public void Close()
    {
        if (IsVisible)
        {
            IsVisible = false;
            Closed?.Invoke();
        }
    }

    private void Fill()
    {
        string text = _query.Text ?? "";
        IReadOnlyList<PaletteItem> items;
        if (text.StartsWith('>'))
        {
            _query.PlaceholderText = "Type a command";
            items = Fuzzy.Filter(_commands, text[1..], c => c.Label)
                .Select(c => new PaletteItem(c.Title, c.Category, c.Shortcut?.ToString(), c, null))
                .ToList();
        }
        else
        {
            _query.PlaceholderText = Root is null ? "Open a folder to list its files; type > for commands" : "Go to file by name; type > for commands";
            items = Fuzzy.Filter(_files, text, path => path)
                .Take(MaxItems)
                .Select(path => new PaletteItem(Path.GetFileName(path), Path.GetDirectoryName(path)?.Replace('\\', '/') is { Length: > 0 } folder ? folder : "", null, null, path))
                .ToList();
        }

        _list.ItemsSource = items;
        _list.SelectedIndex = items.Count > 0 ? 0 : -1;
        _empty.IsVisible = items.Count == 0;
        _list.IsVisible = items.Count > 0;
    }

    private static Control Row(PaletteItem item)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        grid.Children.Add(new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center, FontWeight = item.Path is not null && ProjectFiles.IsSinew(item.Path) ? FontWeight.Medium : FontWeight.Normal });
        var detail = new TextBlock { Text = item.Detail, Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);
        if (item.Shortcut is { } shortcut)
        {
            var keys = new Border
            {
                Classes = { "keycap" },
                Child = new TextBlock { Text = shortcut, FontSize = 11 },
            };
            Grid.SetColumn(keys, 2);
            grid.Children.Add(keys);
        }

        return grid;
    }

    private async void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        int count = Items.Count;
        switch (e.Key)
        {
            case Key.Down when count > 0:
                _list.SelectedIndex = (_list.SelectedIndex + 1) % count;
                _list.ScrollIntoView(_list.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Up when count > 0:
                _list.SelectedIndex = (_list.SelectedIndex - 1 + count) % count;
                _list.ScrollIntoView(_list.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                await ChooseAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    /// <summary>Runs the selected command, or opens the selected file.</summary>
    public async Task ChooseAsync()
    {
        if (_list.SelectedItem is not PaletteItem item)
        {
            return;
        }

        Close();
        if (item.Command is { } command)
        {
            await command.Run();
        }
        else if (item.Path is { } path && Root is { } root && FileChosen is { } chosen)
        {
            await chosen(Path.Combine(root, path));
        }
    }
}

/// <summary>One row of the palette: a command or a file.</summary>
internal sealed record PaletteItem(string Title, string Detail, string? Shortcut, StudioCommand? Command, string? Path);
