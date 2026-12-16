using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using BarPos.Sinew.Runtime;

namespace Sinew.Studio.Views;

/// <summary>
/// The Environment pane: every name the session has bound, with its type, its unit and a one-line
/// preview, as in RStudio. A table opens in the data viewer with a double click or its View button.
/// </summary>
internal sealed class EnvironmentView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly ListBox _list;
    private readonly TextBlock _hint;

    public EnvironmentView()
    {
        _hint = new TextBlock
        {
            Text = "Names you bind in the console or with Run appear here, with their types and units.",
            Margin = new Avalonia.Thickness(12),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        };
        SetDock(_hint, Avalonia.Controls.Dock.Top);
        Children.Add(_hint);

        _list = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<SinewBinding>((binding, _) => binding is null ? new TextBlock() : Row(binding)),
            Background = Brushes.Transparent,
        };
        _list.DoubleTapped += (_, _) =>
        {
            if (_list.SelectedItem is SinewBinding { Type: "table" } table)
            {
                ViewRequested?.Invoke(table.Name);
            }
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is SinewBinding { Type: "table" } table)
            {
                ViewRequested?.Invoke(table.Name);
                e.Handled = true;
            }
        };
        Children.Add(_list);
    }

    /// <summary>Raised with a table's name when the user asks to see its rows.</summary>
    public event Action<string>? ViewRequested;

    /// <summary>Raised with a name when the user asks where its value came from (explain).</summary>
    public event Action<string>? ExplainRequested;

    /// <summary>The bindings on show.</summary>
    public IReadOnlyList<SinewBinding> Bindings { get; private set; } = [];

    public void Show(IReadOnlyList<SinewBinding> bindings)
    {
        string? selected = (_list.SelectedItem as SinewBinding)?.Name;
        Bindings = bindings;
        _list.ItemsSource = bindings;
        _hint.IsVisible = bindings.Count == 0;
        if (selected is not null && bindings.FirstOrDefault(b => b.Name == selected) is { } again)
        {
            _list.SelectedItem = again;
        }
    }

    private Control Row(SinewBinding binding)
    {
        string type = binding.Unit is { } unit ? $"{binding.Type} ({unit})" : binding.Type;
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            ColumnSpacing = 10,
        };
        grid.Children.Add(new TextBlock { Text = binding.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var typeText = new TextBlock { Text = type, Opacity = 0.6, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(typeText, 1);
        grid.Children.Add(typeText);
        var preview = new TextBlock
        {
            Text = binding.Preview,
            FontFamily = Mono,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(preview, binding.Preview);
        Grid.SetColumn(preview, 2);
        grid.Children.Add(preview);
        if (binding.Type == "table")
        {
            var explain = new Button { Content = "Explain", Padding = new Avalonia.Thickness(8, 1), FontSize = 12 };
            ToolTip.SetTip(explain, $"Where {binding.Name} came from: its files and every step, with row counts (explain {binding.Name})");
            explain.Click += (_, _) => ExplainRequested?.Invoke(binding.Name);
            Grid.SetColumn(explain, 3);
            grid.Children.Add(explain);
            var view = new Button { Content = "View", Padding = new Avalonia.Thickness(8, 1), FontSize = 12 };
            view.Click += (_, _) => ViewRequested?.Invoke(binding.Name);
            Grid.SetColumn(view, 4);
            grid.Children.Add(view);
        }

        return grid;
    }
}
