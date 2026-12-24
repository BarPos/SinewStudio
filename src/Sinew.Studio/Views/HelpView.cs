using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Help;

namespace Sinew.Studio.Views;

/// <summary>
/// The Help pane: the Sinew reference, offline, from the sinew bundled with Studio. A page list, a search box that
/// looks through every page, and the page itself with its code examples, which copy or run in the console.
/// </summary>
internal sealed class HelpView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly ComboBox _pages = new() { MinWidth = 150 };
    private readonly TextBox _search = new() { PlaceholderText = "Search the reference", MinWidth = 120 };
    private readonly StackPanel _content = new() { Spacing = 8, Margin = new Thickness(14, 8, 14, 20) };
    private readonly ScrollViewer _scroller;
    private readonly Button _back;
    private readonly Stack<(string Page, string? Anchor)> _history = new();
    private readonly Dictionary<string, Control> _anchors = new(StringComparer.Ordinal);
    private string? _pendingAnchor;
    private Task<SinewDocs?>? _loading;
    private bool _filling;

    private readonly bool _preview;
    private string? _previewFolder;

    /// <summary>The reference pane, or with <paramref name="preview"/> a Markdown preview: no page list or search, and links to files open them in Studio.</summary>
    public HelpView(bool preview = false)
    {
        _preview = preview;
        _back = Ui.Flat("←", "Back");
        _back.IsEnabled = false;
        _back.Click += (_, _) => GoBack();
        _pages.SelectionChanged += (_, _) =>
        {
            if (!_filling && _pages.SelectedItem is ComboBoxItem { Tag: string name } && name != Page?.Name)
            {
                Navigate(name, null);
            }
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ShowSearch(_search.Text ?? "");
                e.Handled = true;
            }
        };
        var bar = new DockPanel { Margin = new Thickness(6, 6, 6, 4) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _back, _pages } };
        SetDock(left, Avalonia.Controls.Dock.Left);
        bar.Children.Add(left);
        _search.Margin = new Thickness(6, 0, 0, 0);
        bar.Children.Add(_search);
        SetDock(bar, Avalonia.Controls.Dock.Top);
        if (!preview)
        {
            Children.Add(bar);
        }

        _scroller = new ScrollViewer { Content = _content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Children.Add(_scroller);
        _scroller.LayoutUpdated += (_, _) => ApplyPendingScroll();
        if (!preview)
        {
            _content.Children.Add(Ui.EmptyState("Sinew reference", "Opens here when you first show Help (F1 looks up the word at the cursor)."));
        }
    }

    /// <summary>A link in a previewed Markdown file to another file: its full path and the heading after #, if any.</summary>
    public event Action<string, string?>? FileLinkFollowed;

    /// <summary>Shows <paramref name="markdown"/> rendered, keeping the scroll position; links are read from <paramref name="folder"/>.</summary>
    public void ShowMarkdown(string markdown, string? folder)
    {
        _previewFolder = folder;
        var offset = _scroller.Offset;
        var (_, blocks) = MarkdownDoc.Parse(markdown);
        Render(blocks, footer: null);
        _scroller.Offset = offset;
    }

    /// <summary>The blocks the preview shows, for tests.</summary>
    internal int BlockCount => _content.Children.Count;

    /// <summary>The reference, once loaded.</summary>
    public SinewDocs? Docs { get; private set; }

    /// <summary>The page on show, or null.</summary>
    public DocPage? Page { get; private set; }

    /// <summary>The hits on show after a search, or empty.</summary>
    public IReadOnlyList<DocHit> Hits { get; private set; } = [];

    /// <summary>What the pane says when the reference could not be read.</summary>
    public string? Problem { get; private set; }

    /// <summary>Raised with a code example the person asked to run.</summary>
    public event Action<string>? RunRequested;

    /// <summary>Reads the reference from sinew the first time; later calls return the same.</summary>
    public Task<SinewDocs?> LoadAsync() => _loading ??= LoadOnceAsync();

    private async Task<SinewDocs?> LoadOnceAsync()
    {
        _content.Children.Clear();
        _content.Children.Add(new TextBlock { Text = "Reading the reference…", Classes = { "hint" } });
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Docs = await Task.Run(() => SinewDocs.LoadAsync(cancel.Token));
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException or OperationCanceledException or IOException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            Problem = ex is OperationCanceledException ? "sinew did not answer in time" : ex.Message;
            _content.Children.Clear();
            _content.Children.Add(Ui.EmptyState("No reference", $"Studio reads the reference from sinew, and that failed: {Problem}. It is also at barpos.github.io/Sinew."));
            _loading = null;
            return null;
        }

        Docs.PackagePages = _packagePages;
        FillPages(Docs);
        if (Page is null)
        {
            Navigate(Docs.Find("language")?.Name ?? Docs.Pages.FirstOrDefault()?.Name ?? "", null, remember: false);
        }

        return Docs;
    }

    private IReadOnlyList<DocPage> _packagePages = [];

    /// <summary>Lists the pages of the project's packages after the reference, and searches them too.</summary>
    public void SetPackagePages(IReadOnlyList<DocPage> pages)
    {
        _packagePages = pages;
        if (Docs is not { } docs)
        {
            return;
        }

        docs.PackagePages = pages;
        FillPages(docs);
    }

    private void FillPages(SinewDocs docs)
    {
        _filling = true;
        _pages.Items.Clear();
        foreach (var page in docs.AllPages)
        {
            _pages.Items.Add(new ComboBoxItem { Content = page.Title, Tag = page.Name });
        }

        _pages.SelectedItem = _pages.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == Page?.Name);
        _filling = false;
    }

    /// <summary>Shows <paramref name="page"/>, scrolled to the heading <paramref name="anchor"/> when given.</summary>
    public void Navigate(string page, string? anchor, bool remember = true)
    {
        if (Docs?.Find(page) is not { } found)
        {
            return;
        }

        if (remember && Page is not null)
        {
            _history.Push((Page.Name, null));
        }

        _back.IsEnabled = _history.Count > 0;
        Hits = [];
        if (Page != found)
        {
            Page = found;
            Render(found);
            _filling = true;
            _pages.SelectedItem = _pages.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == found.Name);
            _filling = false;
        }

        ScrollTo(anchor);
    }

    /// <summary>
    /// Looks <paramref name="word"/> up: straight to the best heading when one is named after it (such as a verb),
    /// otherwise the search results. Returns false when nothing matches.
    /// </summary>
    public async Task<bool> LookUpAsync(string word)
    {
        if (await LoadAsync() is not { } docs || word.Trim().Length == 0)
        {
            return false;
        }

        var hits = docs.Search(word);
        if (hits.FirstOrDefault() is { Score: >= 90, Heading: { } heading } best)
        {
            Navigate(best.Page.Name, heading.Anchor);
            return true;
        }

        _search.Text = word;
        ShowSearch(word);
        return hits.Count > 0;
    }

    /// <summary>Shows the pages that mention <paramref name="query"/>.</summary>
    public void ShowSearch(string query)
    {
        if (Docs is null)
        {
            return;
        }

        Hits = Docs.Search(query);
        _content.Children.Clear();
        _anchors.Clear();
        _content.Children.Add(new TextBlock { Text = Hits.Count == 0 ? $"Nothing in the reference matches “{query}”." : $"“{query}” in the reference", FontSize = 18, FontWeight = FontWeight.SemiBold });
        foreach (var hit in Hits)
        {
            var title = new TextBlock { Text = hit.Heading is { } h && h.Level > 1 ? $"{hit.Page.Title} › {h.Text}" : hit.Page.Title, FontWeight = FontWeight.SemiBold, Classes = { "link" } };
            var snippet = new TextBlock { Text = hit.Snippet, TextWrapping = TextWrapping.Wrap, Classes = { "hint" } };
            var item = new Button
            {
                Classes = { "flat" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Spacing = 2, Children = { title, snippet } },
            };
            item.Click += (_, _) => Navigate(hit.Page.Name, hit.Heading?.Anchor);
            _content.Children.Add(item);
        }

        _scroller.Offset = default;
        _back.IsEnabled = Page is not null;
        if (Page is not null)
        {
            _history.Push((Page.Name, null));
            Page = null;
        }
    }

    private void GoBack()
    {
        if (_history.TryPop(out var previous))
        {
            Navigate(previous.Page, previous.Anchor, remember: false);
        }

        _back.IsEnabled = _history.Count > 0;
    }

    /// <summary>How far down the page the pane is scrolled; the smoke test checks a look-up scrolls to its heading.</summary>
    public double ScrollOffset => _scroller.Offset.Y;

    private void ScrollTo(string? anchor)
    {
        _pendingAnchor = anchor is not null && _anchors.ContainsKey(anchor) ? anchor : null;
        _scroller.Offset = default;
        ApplyPendingScroll();
    }

    // The pane may not be laid out yet (it was hidden, or the page was just built), so the heading's
    // place is only known after a layout pass: keep trying on each one until it is.
    private void ApplyPendingScroll()
    {
        if (_pendingAnchor is null || !_anchors.TryGetValue(_pendingAnchor, out var target))
        {
            return;
        }

        if (_scroller.Viewport.Height <= 0 || target.TranslatePoint(default, _content) is not { } point)
        {
            return;
        }

        double max = Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height);
        _scroller.Offset = new Vector(0, Math.Clamp(point.Y - 8, 0, max));
        _pendingAnchor = null;
    }

    private void Render(DocPage page)
        => Render(page.Blocks, page.Name.StartsWith(PackagePages.Prefix, StringComparison.Ordinal) ? "From the package's README" : $"From sinew {Docs?.Version}");

    private void Render(IReadOnlyList<DocBlock> blocks, string? footer)
    {
        _content.Children.Clear();
        _anchors.Clear();
        foreach (var block in blocks)
        {
            Control control = block switch
            {
                DocHeading h => Heading(h),
                DocParagraph p => Text(p.Text),
                DocCode c => Code(c),
                DocList l => List(l),
                DocTable t => Table(t),
                DocQuote q => new Border
                {
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    BorderBrush = Brush("StudioAccentBrush"),
                    Padding = new Thickness(10, 2),
                    Child = Text(q.Text),
                },
                _ => new Control(),
            };
            _content.Children.Add(control);
        }

        if (footer is not null)
        {
            _content.Children.Add(new TextBlock { Text = footer, Classes = { "hint" }, FontSize = 11, Margin = new Thickness(0, 12, 0, 0) });
        }
    }

    private Control Heading(DocHeading heading)
    {
        var text = new SelectableTextBlock
        {
            Text = heading.Text,
            FontWeight = FontWeight.SemiBold,
            FontSize = heading.Level switch { 1 => 22, 2 => 17, 3 => 15, _ => 14 },
            Margin = new Thickness(0, heading.Level == 1 ? 0 : 10, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        _anchors.TryAdd(heading.Anchor, text);
        return text;
    }

    private SelectableTextBlock Text(string markdown, double size = 13)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, LineHeight = size * 1.45 };
        foreach (var inline in MarkdownDoc.Inlines(markdown))
        {
            switch (inline.Kind)
            {
                case DocInlineKind.Code:
                    block.Inlines!.Add(new Run(inline.Text) { FontFamily = Mono, FontSize = size - 0.5, Background = Brush("StudioWorkbenchBrush") });
                    break;
                case DocInlineKind.Bold:
                    block.Inlines!.Add(new Run(inline.Text) { FontWeight = FontWeight.SemiBold });
                    break;
                case DocInlineKind.Italic:
                    block.Inlines!.Add(new Run(inline.Text) { FontStyle = FontStyle.Italic });
                    break;
                case DocInlineKind.Link:
                    block.Inlines!.Add(Link(inline.Text, inline.Target!, size));
                    break;
                default:
                    block.Inlines!.Add(new Run(inline.Text));
                    break;
            }
        }

        return block;
    }

    private Inline Link(string text, string target, double size)
    {
        var link = new TextBlock { Text = text, FontSize = size, Foreground = Brush("StudioAccentBrush"), Cursor = new Cursor(StandardCursorType.Hand), TextDecorations = TextDecorations.Underline };
        ToolTip.SetTip(link, target);
        link.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Follow(target);
        };
        return new InlineUIContainer(link) { BaselineAlignment = BaselineAlignment.TextBottom };
    }

    /// <summary>Follows a link: another page of the reference (verbs.md#where), a heading on this page (#where), or the web.</summary>
    internal void Follow(string target)
    {
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(target));
            return;
        }

        string[] parts = target.Split('#', 2);
        if (_preview)
        {
            if (parts[0].Length == 0)
            {
                ScrollTo(parts.Length > 1 ? parts[1] : null);
            }
            else if (_previewFolder is not null && !target.Contains("://", StringComparison.Ordinal))
            {
                FileLinkFollowed?.Invoke(Path.GetFullPath(Path.Combine(_previewFolder, Uri.UnescapeDataString(parts[0]))), parts.Length > 1 ? parts[1] : null);
            }

            return;
        }

        string page = parts[0].Length == 0 ? Page?.Name ?? "" : Path.GetFileNameWithoutExtension(parts[0]);
        string? anchor = parts.Length > 1 ? parts[1] : null;
        if (Docs?.Find(page) is null)
        {
            // A page that is not in the reference, such as the tutorials, is on the docs site.
            string path = parts[0].Replace(".md", "", StringComparison.Ordinal).TrimStart('.', '/');
            TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri($"https://barpos.github.io/Sinew/{path}"));
            return;
        }

        if (page == Page?.Name)
        {
            ScrollTo(anchor);
        }
        else
        {
            Navigate(page, anchor);
        }
    }

    private Control Code(DocCode code)
    {
        var text = new SelectableTextBlock { Text = code.Code, FontFamily = Mono, FontSize = 12.5, TextWrapping = TextWrapping.NoWrap };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        var copy = Ui.Flat("Copy", "Copy the example");
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, code.Code);
            }
        };
        buttons.Children.Add(copy);
        if (code.Language is "sinew" || (code.Language is "" && !_preview))
        {
            var run = Ui.Flat("Run", "Run the example in the console");
            run.Click += (_, _) => RunRequested?.Invoke(code.Code);
            buttons.Children.Add(run);
        }

        return new Border
        {
            Background = Brush("StudioWorkbenchBrush"),
            BorderBrush = Brush("StudioBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Child = new Grid
            {
                Children =
                {
                    new ScrollViewer { Content = text, Padding = new Thickness(0, 0, 0, 8), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 90, 0) },
                    buttons,
                },
            },
        };
    }

    private StackPanel List(DocList list)
    {
        var panel = new StackPanel { Spacing = 3, Margin = new Thickness(4, 0, 0, 0) };
        int number = 1;
        foreach (string item in list.Items)
        {
            var row = new DockPanel();
            var mark = new TextBlock { Text = list.Numbered ? $"{number++}." : "•", Width = 20, VerticalAlignment = VerticalAlignment.Top };
            SetDock(mark, Avalonia.Controls.Dock.Left);
            row.Children.Add(mark);
            row.Children.Add(Text(item));
            panel.Children.Add(row);
        }

        return panel;
    }

    private Control Table(DocTable table)
    {
        int columns = Math.Max(table.Header.Count, table.Rows.Count == 0 ? 0 : table.Rows.Max(r => r.Count));
        var grid = new Grid();
        for (int c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(c == columns - 1 ? GridLength.Star : GridLength.Auto));
        }

        var rows = table.Rows.Prepend(table.Header).ToList();
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < rows[r].Count && c < columns; c++)
            {
                var cell = Text(rows[r][c], 12.5);
                cell.MaxWidth = c == columns - 1 ? double.PositiveInfinity : 260;
                if (r == 0)
                {
                    cell.FontWeight = FontWeight.SemiBold;
                }

                var border = new Border
                {
                    Child = cell,
                    Padding = new Thickness(8, 4),
                    BorderBrush = Brush("StudioBorderBrush"),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Background = r == 0 ? Brush("StudioWorkbenchBrush") : null,
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }

        return new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private static IBrush? Brush(string key)
        => Application.Current?.TryFindResource(key, Application.Current.ActualThemeVariant, out object? found) == true ? found as IBrush : null;
}
