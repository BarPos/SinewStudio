using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Views;

/// <summary>
/// The Databases pane: the databases the project names under [databases] in sinew.toml, their tables and columns
/// (<c>sinew sql</c>), and the queries <c>read sql … cache</c> keeps. A table's rows open in the console with read
/// sql, and a read sql line for it can go into the file in front.
/// </summary>
internal sealed class DatabasesView : DockPanel
{
    private readonly TreeView _tree = new() { Margin = new Thickness(2, 0) };
    private readonly ListBox _cache = new() { Margin = new Thickness(2, 0), MaxHeight = 180 };
    private readonly TextBlock _cacheTitle = new() { Classes = { "hint" }, Margin = new Thickness(8, 6, 8, 2), FontWeight = FontWeight.SemiBold };
    private readonly Button _clearCache;
    private readonly TextBlock _summary = new() { Classes = { "hint" }, Margin = new Thickness(8, 2), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly StackPanel _empty;
    private readonly Grid _body;
    private readonly Dictionary<string, IReadOnlyList<DatabaseTableEntry>> _tables = new(StringComparer.Ordinal);
    private string? _folder;

    public DatabasesView()
    {
        var refresh = Ui.Flat("↻", "List the databases and cached queries again");
        refresh.Click += async (_, _) => await RefreshAsync();
        _clearCache = Ui.Flat("Clear cache", "Delete the rows read sql … cache keeps, so the next run asks the databases again");
        _clearCache.Click += async (_, _) => await ClearCacheAsync();
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(6, 6, 4, 4), Children = { refresh, _clearCache } };
        SetDock(toolbar, Avalonia.Controls.Dock.Top);
        Children.Add(toolbar);
        SetDock(_summary, Avalonia.Controls.Dock.Bottom);
        Children.Add(_summary);

        _tree.DoubleTapped += async (_, e) =>
        {
            if (SelectedTable is { } selected)
            {
                e.Handled = true;
                await ShowRowsAsync(selected.Database, selected.Table);
            }
        };
        _tree.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && SelectedTable is { } selected)
            {
                e.Handled = true;
                await ShowRowsAsync(selected.Database, selected.Table);
            }
        };
        _body = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        Grid.SetRow(_cacheTitle, 1);
        Grid.SetRow(_cache, 2);
        _body.Children.Add(_tree);
        _body.Children.Add(_cacheTitle);
        _body.Children.Add(_cache);
        _empty = Ui.EmptyState("No databases", "Name a database in sinew.toml under [databases], such as shop = \"data/shop.db\" or clinic = \"${CLINIC_DB}\", and it shows here with its tables.");
        Children.Add(new Panel { Children = { _empty, _body } });
        Show(null);
    }

    /// <summary>Runs code in the console; the window sets it.</summary>
    public Func<string, Task<bool>>? RunCode { get; set; }

    /// <summary>Opens a table bound in the console in a data view; the window sets it.</summary>
    public Func<string, Task>? ViewTable { get; set; }

    /// <summary>Puts a line of code into the file in front; the window sets it.</summary>
    public Action<string>? InsertCode { get; set; }

    /// <summary>The databases listed.</summary>
    public IReadOnlyList<DatabaseEntry> Databases { get; private set; } = [];

    /// <summary>The cached queries listed, newest first.</summary>
    public IReadOnlyList<CachedQueryEntry> CachedQueries { get; private set; } = [];

    /// <summary>The line under the tree.</summary>
    public string Summary => _summary.Text ?? "";

    /// <summary>The table selected in the tree, with its database, or null.</summary>
    public (string Database, DatabaseTableEntry Table)? SelectedTable
        => (_tree.SelectedItem as TreeViewItem)?.Tag is TableTag tag ? (tag.Database, tag.Table) : null;

    /// <summary>Shows the databases of the project in <paramref name="folder"/> (null for none).</summary>
    public void Show(string? folder)
    {
        if (folder == _folder && folder is not null)
        {
            return;
        }

        _folder = folder;
        Databases = [];
        CachedQueries = [];
        _tables.Clear();
        _summary.Text = "";
        Fill();
        _ = RefreshAsync();
    }

    /// <summary>Lists the databases and the cached queries again; the tables of a database load when it opens.</summary>
    public async Task RefreshAsync()
    {
        string? folder = _folder;
        if (folder is null)
        {
            Databases = [];
            CachedQueries = [];
            Fill();
            return;
        }

        try
        {
            var databases = await ProjectDatabases.ListAsync(folder);
            var cached = await ProjectDatabases.CacheAsync(folder);
            if (folder != _folder)
            {
                return;
            }

            Databases = databases;
            CachedQueries = cached;
            _tables.Clear();
            Fill();
            _summary.Text = databases.Count == 0 ? "" : $"{Count(databases.Count, "database")}, {Count(cached.Count, "cached query", "cached queries")}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Databases = [];
            CachedQueries = [];
            Fill();
            _summary.Text = ex.Message;
        }
    }

    /// <summary>The tables of <paramref name="database"/>, listed by sinew sql tables (and kept until the next refresh).</summary>
    public async Task<IReadOnlyList<DatabaseTableEntry>> TablesAsync(string database)
    {
        if (_tables.TryGetValue(database, out var known))
        {
            return known;
        }

        if (_folder is not { } folder)
        {
            return [];
        }

        var tables = await ProjectDatabases.TablesAsync(folder, database);
        _tables[database] = tables;
        return tables;
    }

    /// <summary>
    /// Reads the first rows of a table into the console under the table's name (with read sql) and opens them in a
    /// data view. Returns the name, or null when the read failed.
    /// </summary>
    public async Task<string?> ShowRowsAsync(string database, DatabaseTableEntry table)
    {
        if (RunCode is not { } run)
        {
            return null;
        }

        string name = SafeName(table.Name);
        _summary.Text = $"Reading {table.Shown} from {database}…";
        if (!await run(name + " = " + ProjectDatabases.ReadCode(database, table)))
        {
            _summary.Text = $"Could not read {table.Shown}; the console says why";
            return null;
        }

        if (ViewTable is { } view)
        {
            await view(name);
        }

        _summary.Text = $"Showed the first rows of {table.Shown} as {name}";
        return name;
    }

    /// <summary>Deletes the cached queries; returns sinew's message.</summary>
    public async Task<string> ClearCacheAsync()
    {
        if (_folder is not { } folder)
        {
            return "";
        }

        string message = await ProjectDatabases.ClearCacheAsync(folder);
        await RefreshAsync();
        _summary.Text = message;
        return message;
    }

    /// <summary>Opens the database <paramref name="name"/> in the tree, which lists its tables.</summary>
    public void Expand(string name)
    {
        if (_tree.Items.OfType<TreeViewItem>().FirstOrDefault(i => (i.Tag as DatabaseTag)?.Database.Name == name) is { } item)
        {
            item.IsExpanded = true;
        }
    }

    private sealed record DatabaseTag(DatabaseEntry Database);

    private sealed record TableTag(string Database, DatabaseTableEntry Table);

    private void Fill()
    {
        _tree.Items.Clear();
        foreach (var database in Databases)
        {
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = database.Name, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = database.Kind, Classes = { "hint" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                },
            };
            var item = new TreeViewItem { Header = header, Tag = new DatabaseTag(database) };
            ToolTip.SetTip(item, database.Error is { } error ? database.Connection + "\n" + error : database.Connection);
            if (database.Error is { } problem)
            {
                header.Children.Add(new TextBlock { Text = problem, Classes = { "hint" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            }
            else
            {
                item.Items.Add(new TreeViewItem { Header = "Loading…", IsEnabled = false });
                bool loaded = false;
                item.GetObservable(TreeViewItem.IsExpandedProperty).Subscribe(new Observer<bool>(async expanded =>
                {
                    if (expanded && !loaded)
                    {
                        loaded = true;
                        await LoadTablesAsync(item, database.Name);
                    }
                }));
            }

            item.ContextMenu = Ui.Menu(
                Ui.Item("List the tables again", () => { _tables.Remove(database.Name); item.IsExpanded = false; Fill(); }),
                Ui.Item("Copy the name", () => Copy(database.Name)));
            _tree.Items.Add(item);
        }

        _cache.Items.Clear();
        foreach (var query in CachedQueries)
        {
            string oneLine = string.Join(' ', query.Query.Split((char[])['\n', '\r', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
            var entry = new ListBoxItem
            {
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock { Text = oneLine.Length > 0 ? oneLine : Path.GetFileName(query.File), TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock
                        {
                            Text = $"{(query.Database.Length > 0 ? query.Database : "?")} · {(query.Rows >= 0 ? Count(query.Rows, "row") : "rows")} · {query.CachedAt.ToLocalTime():yyyy-MM-dd HH:mm} · {ProjectSnapshots.Size(query.Bytes)}",
                            Classes = { "hint" },
                            FontSize = 11,
                        },
                    },
                },
            };
            ToolTip.SetTip(entry, query.Query.Length > 0 ? query.Query : query.File);
            _cache.Items.Add(entry);
        }

        _cacheTitle.Text = CachedQueries.Count == 0 ? "No cached queries" : $"Cached queries ({CachedQueries.Count})";
        _cache.IsVisible = CachedQueries.Count > 0;
        _clearCache.IsEnabled = CachedQueries.Count > 0;
        _empty.IsVisible = Databases.Count == 0 && CachedQueries.Count == 0;
        _body.IsVisible = !_empty.IsVisible;
    }

    private async Task LoadTablesAsync(TreeViewItem item, string database)
    {
        IReadOnlyList<DatabaseTableEntry> tables;
        try
        {
            tables = await TablesAsync(database);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            item.Items.Clear();
            item.Items.Add(new TreeViewItem { Header = new TextBlock { Text = ex.Message, Classes = { "hint" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 }, IsEnabled = false });
            _summary.Text = ex.Message;
            return;
        }

        item.Items.Clear();
        if (tables.Count == 0)
        {
            item.Items.Add(new TreeViewItem { Header = "No tables", IsEnabled = false });
        }

        foreach (var table in tables)
        {
            var row = new TreeViewItem
            {
                Tag = new TableTag(database, table),
                Header = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = table.Shown },
                        new TextBlock { Text = table.Kind == "view" ? "view" : Count(table.Columns.Count, "column"), Classes = { "hint" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            foreach (var column in table.Columns)
            {
                row.Items.Add(new TreeViewItem
                {
                    Header = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children =
                        {
                            new TextBlock { Text = column.Name },
                            new TextBlock { Text = column.Type, Classes = { "hint" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                        },
                    },
                });
            }

            row.ContextMenu = Ui.Menu(
                Ui.Item("Show the first rows", () => _ = ShowRowsAsync(database, table)),
                Ui.Item("Insert a read sql line", () => InsertCode?.Invoke(SafeName(table.Name) + " = " + ProjectDatabases.ReadCode(database, table))),
                Ui.Item("Copy the name", () => Copy(table.Shown)));
            item.Items.Add(row);
        }

        _summary.Text = $"{database}: {Count(tables.Count, "table")}";
    }

    private void Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
        }
    }

    /// <summary>A Sinew name for a table's rows: letters, digits and _, starting with a letter.</summary>
    internal static string SafeName(string table)
    {
        var sb = new System.Text.StringBuilder(table.Length);
        foreach (char c in table.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != '_')
            {
                sb.Append('_');
            }
        }

        string name = sb.ToString().Trim('_');
        return name.Length == 0 ? "rows" : char.IsAsciiLetter(name[0]) ? name : "t_" + name;
    }

    private static string Count(long n, string word, string? plural = null) => n == 1 ? $"1 {word}" : $"{n} {plural ?? word + "s"}";

    private sealed class Observer<T>(Action<T> next) : IObserver<T>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(T value) => next(value);
    }
}
