using Apache.Arrow;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using BarPos.Sinew.Runtime;
using Sinew.Studio.Data;

namespace Sinew.Studio.Views;

/// <summary>
/// The data viewer: a table's rows in a grid, opened from the Environment pane as a tab next to the
/// editor, like View() in RStudio. Columns show their Sinew type under the name.
/// </summary>
internal sealed class DataView : DockPanel
{
    /// <summary>How many rows the grid shows at most; the header says when a table has more.</summary>
    public const int RowLimit = 100_000;

    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly TextBlock _summary;
    private readonly DataGrid _grid;
    private readonly Button _why;
    private string _name = "";

    public DataView()
    {
        _summary = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
        _why = Ui.Small("Why this row");
        _why.IsEnabled = false;
        ToolTip.SetTip(_why, "Trace the selected row back to the input rows that made it (why)");
        _why.Click += (_, _) =>
        {
            if (_grid!.SelectedIndex >= 0)
            {
                WhyRequested?.Invoke(_name, _grid.SelectedIndex + 1);
            }
        };
        var bar = new Border
        {
            Classes = { "pane-bar" },
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { _summary, _why },
            },
        };
        SetDock(bar, Avalonia.Controls.Dock.Top);
        Children.Add(bar);
        _grid = new DataGrid
        {
            IsReadOnly = true,
            AutoGenerateColumns = false,
            CanUserSortColumns = false,
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HeadersVisibility = DataGridHeadersVisibility.Column,
        };
        _grid.SelectionChanged += (_, _) => _why.IsEnabled = _grid.SelectedIndex >= 0;
        Children.Add(_grid);
    }

    /// <summary>Raised with the table's name and the selected row, counted from 1 as Sinew counts.</summary>
    public event Action<string, int>? WhyRequested;

    /// <summary>The number of rows the grid holds.</summary>
    public int RowCount { get; private set; }

    /// <summary>The column names, in order.</summary>
    public IReadOnlyList<string> ColumnNames { get; private set; } = [];

    /// <summary>The text of the grid's cells, for tests.</summary>
    internal string[][] Cells { get; private set; } = [];

    public void Show(string name, RecordBatch batch, SinewBinding? binding)
    {
        _name = name;
        string[][] rows = ArrowText.Rows(batch, RowLimit);
        _grid.Columns.Clear();
        var names = new List<string>();
        for (int c = 0; c < batch.ColumnCount; c++)
        {
            int index = c;
            string column = batch.Schema.GetFieldByIndex(c).Name;
            names.Add(column);
            string type = binding?.Columns?.FirstOrDefault(x => x.Name == column)?.Type ?? "";
            bool right = ArrowText.IsNumeric(batch.Column(c));
            _grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = type.Length > 0 ? $"{column}\n{type}" : column,
                CellTemplate = new FuncDataTemplate<string[]>((row, _) => new TextBlock
                {
                    Text = row?[index] ?? "",
                    FontFamily = Mono,
                    FontSize = 12,
                    Margin = new Avalonia.Thickness(6, 2),
                    HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                }),
            });
        }

        _grid.ItemsSource = rows;
        Cells = rows;
        RowCount = rows.Length;
        ColumnNames = names;
        string more = batch.Length > rows.Length ? $", showing the first {rows.Length:N0}" : "";
        _summary.Text = $"{name}: {batch.Length:N0} rows, {batch.ColumnCount} columns{more}";
    }
}
