using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using BarPos.Sinew.Runtime;

namespace Sinew.Studio.Views;

/// <summary>
/// The Environment pane: every name the session has bound, with its type, its unit and a one-line
/// preview, as in RStudio. Tables come first (Data), then other values, then functions. A double click
/// opens a value: a table in the data viewer, a chart in Plots, anything else as text. Values can be
/// removed one by one (Delete), all at once (Clear), filtered by name, and a data file can be imported.
/// </summary>
internal sealed partial class EnvironmentView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly ListBox _list;
    private readonly TextBox _filter;
    private readonly Button _remove;
    private readonly Button _clear;
    private readonly Control _hint;
    private readonly TextBlock _noMatch;

    public EnvironmentView()
    {
        _filter = new TextBox { PlaceholderText = "Filter by name", MinWidth = 120, Width = 160, Classes = { "filter" } };
        _filter.TextChanged += (_, _) => Fill();
        var import = Ui.Flat("Import…", "Read a data file (CSV, Excel, JSON, Parquet or Arrow) into a new table");
        import.Click += (_, _) => ImportRequested?.Invoke();
        _remove = Ui.Flat("Remove", "Remove the selected values from the session (Delete)");
        _remove.Click += (_, _) => RemoveSelected();
        _clear = Ui.Flat("Clear all", "Remove every value from the session");
        _clear.Click += (_, _) => ClearRequested?.Invoke();
        var barPanel = new DockPanel();
        SetDock(_filter, Avalonia.Controls.Dock.Right);
        barPanel.Children.Add(_filter);
        barPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { import, _remove, _clear } });
        var bar = new Border { Classes = { "pane-bar" }, Child = barPanel };
        SetDock(bar, Avalonia.Controls.Dock.Top);
        Children.Add(bar);

        _list = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<object>((item, _) => item switch
            {
                SinewBinding binding => Row(binding),
                string group => new TextBlock { Text = group, FontSize = 11, FontWeight = FontWeight.SemiBold, Classes = { "muted" }, Margin = new Avalonia.Thickness(0, 4, 0, 0) },
                _ => new TextBlock(),
            }),
            SelectionMode = SelectionMode.Multiple,
            Background = Brushes.Transparent,
        };
        _list.ContainerPrepared += (_, e) =>
        {
            // Group headers are not values: they cannot be selected.
            if (e.Container is ListBoxItem item)
            {
                item.IsEnabled = e.Container.DataContext is not string;
            }
        };
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += (_, _) =>
        {
            if (_list.SelectedItem is SinewBinding binding)
            {
                Open(binding);
            }
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is SinewBinding binding)
            {
                Open(binding);
                e.Handled = true;
            }
            else if (e.Key is Key.Delete or Key.Back && Selected.Count > 0)
            {
                RemoveSelected();
                e.Handled = true;
            }
        };
        _hint = Ui.EmptyState("Nothing bound yet", "Names you bind in the console or with Run appear here, with their types, units and a preview.\nImport… reads a data file into a table.");
        _noMatch = new TextBlock { Text = "No names match the filter.", Classes = { "muted" }, Margin = new Avalonia.Thickness(12), IsVisible = false };
        Children.Add(new Panel { Children = { _list, _hint, _noMatch } });
        UpdateButtons();
    }

    /// <summary>Raised with a table's name when the user asks to see its rows.</summary>
    public event Action<string>? ViewRequested;

    /// <summary>Raised with a chart's or picture's name when the user asks to see it in Plots.</summary>
    public event Action<string>? ShowRequested;

    /// <summary>Raised with the name of a report or a plugin's value, such as a styled table, that shows as a page in Reports.</summary>
    public event Action<string>? PageRequested;

    [System.Text.RegularExpressions.GeneratedRegex(@"^<[^<>]+ from [^<>\s]+>$")]
    private static partial System.Text.RegularExpressions.Regex PluginValue();

    /// <summary>Raised with a name when the user asks to see its whole value as text.</summary>
    public event Action<string>? TextRequested;

    /// <summary>Raised with a name when the user asks where its value came from (explain).</summary>
    public event Action<string>? ExplainRequested;

    /// <summary>Raised with the names the user asks to remove.</summary>
    public event Action<IReadOnlyList<string>>? RemoveRequested;

    /// <summary>Raised when the user asks to remove every value.</summary>
    public event Action? ClearRequested;

    /// <summary>Raised when the user asks to read a data file into a table.</summary>
    public event Action? ImportRequested;

    /// <summary>The bindings in the session, filtered or not.</summary>
    public IReadOnlyList<SinewBinding> Bindings { get; private set; } = [];

    /// <summary>The bindings the filter lets through, in the order shown.</summary>
    public IReadOnlyList<SinewBinding> Shown { get; private set; } = [];

    /// <summary>The selected bindings.</summary>
    public IReadOnlyList<SinewBinding> Selected => [.. (_list.SelectedItems?.OfType<SinewBinding>() ?? [])];

    /// <summary>The text in the filter box.</summary>
    public string Filter
    {
        get => _filter.Text ?? "";
        set
        {
            _filter.Text = value;
            Fill();
        }
    }

    public void Show(IReadOnlyList<SinewBinding> bindings)
    {
        Bindings = bindings;
        Fill();
    }

    /// <summary>Selects the named bindings, as a click would.</summary>
    public void Select(params string[] names)
    {
        _list.SelectedItems?.Clear();
        foreach (var binding in Shown.Where(b => names.Contains(b.Name)))
        {
            _list.SelectedItems?.Add(binding);
        }
    }

    /// <summary>Asks to remove the selected bindings, as Delete does.</summary>
    public void RemoveSelected()
    {
        var names = Selected.Select(b => b.Name).ToList();
        if (names.Count > 0)
        {
            RemoveRequested?.Invoke(names);
        }
    }

    /// <summary>Opens a value the way a double click does: a table in the data viewer, a chart in Plots, else as text.</summary>
    public void Open(SinewBinding binding)
    {
        switch (binding.Type)
        {
            case "table":
                ViewRequested?.Invoke(binding.Name);
                break;
            case "chart":
                ShowRequested?.Invoke(binding.Name);
                break;
            case "report" or "picture":
                PageRequested?.Invoke(binding.Name);
                break;
            case not ("text" or "list" or "record") when PluginValue().IsMatch(binding.Preview):
                PageRequested?.Invoke(binding.Name);
                break;
            default:
                TextRequested?.Invoke(binding.Name);
                break;
        }
    }

    /// <summary>Data first, then values, then functions, as RStudio groups them.</summary>
    internal static string Group(SinewBinding binding) => binding.Type switch
    {
        "table" => "Data",
        "function" => "Functions",
        _ => "Values",
    };

    private void Fill()
    {
        var selected = Selected.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        string filter = Filter.Trim();
        Shown = [.. Bindings
            .Where(b => filter.Length == 0 || b.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => Group(b) switch { "Data" => 0, "Values" => 1, _ => 2 })
            .ThenBy(b => b.Name, StringComparer.Ordinal)];
        var items = new List<object>();
        string? group = null;
        foreach (var binding in Shown)
        {
            string g = Group(binding);
            if (g != group)
            {
                items.Add(g);
                group = g;
            }

            items.Add(binding);
        }

        _list.ItemsSource = items;
        foreach (var binding in Shown.Where(b => selected.Contains(b.Name)))
        {
            _list.SelectedItems?.Add(binding);
        }

        _hint.IsVisible = Bindings.Count == 0;
        _noMatch.IsVisible = Bindings.Count > 0 && Shown.Count == 0;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _remove.IsEnabled = Selected.Count > 0;
        _clear.IsEnabled = Bindings.Count > 0;
    }

    private Control Row(SinewBinding binding)
    {
        string type = binding.Unit is { } unit ? $"{binding.Type} ({unit})" : binding.Type;
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            ColumnSpacing = 10,
            Background = Brushes.Transparent,
        };
        grid.Children.Add(new TextBlock { Text = binding.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var typeText = new TextBlock { Text = type, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
        Grid.SetColumn(typeText, 1);
        grid.Children.Add(typeText);
        var preview = new TextBlock
        {
            Text = binding.Preview,
            FontFamily = Mono,
            FontSize = 12,
            Classes = { "muted" },
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(preview, binding.Preview);
        Grid.SetColumn(preview, 2);
        grid.Children.Add(preview);
        var menu = new ContextMenu();
        void Item(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        switch (binding.Type)
        {
            case "table":
                var explain = Ui.Flat("Explain", $"Where {binding.Name} came from: its files and every step, with row counts (explain {binding.Name})");
                explain.Click += (_, _) => ExplainRequested?.Invoke(binding.Name);
                Grid.SetColumn(explain, 3);
                grid.Children.Add(explain);
                var view = Ui.Small("View", $"See the rows of {binding.Name}");
                view.Click += (_, _) => ViewRequested?.Invoke(binding.Name);
                Grid.SetColumn(view, 4);
                grid.Children.Add(view);
                Item("View the rows", () => ViewRequested?.Invoke(binding.Name));
                Item("Explain where it came from", () => ExplainRequested?.Invoke(binding.Name));
                Item("Show as text", () => TextRequested?.Invoke(binding.Name));
                break;
            case "chart" or "picture":
                var show = Ui.Small("Show", $"Show {binding.Name} in Plots");
                show.Click += (_, _) => ShowRequested?.Invoke(binding.Name);
                Grid.SetColumn(show, 4);
                grid.Children.Add(show);
                Item("Show in Plots", () => ShowRequested?.Invoke(binding.Name));
                break;
            default:
                var open = Ui.Flat("Open", $"See the whole value of {binding.Name}");
                open.Click += (_, _) => TextRequested?.Invoke(binding.Name);
                Grid.SetColumn(open, 4);
                grid.Children.Add(open);
                Item("Open the whole value", () => TextRequested?.Invoke(binding.Name));
                break;
        }

        Item("Copy the name", () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(binding.Name));
        menu.Items.Add(new Separator());
        Item("Remove", () =>
        {
            var names = Selected.Any(b => b.Name == binding.Name) ? Selected.Select(b => b.Name).ToList() : [binding.Name];
            RemoveRequested?.Invoke(names);
        });
        grid.ContextMenu = menu;
        return grid;
    }
}
