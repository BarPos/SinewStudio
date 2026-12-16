using System.Globalization;
using Apache.Arrow;

namespace Sinew.Studio.Data;

/// <summary>Turns the cells of an Arrow table into the text the data grid shows.</summary>
internal static class ArrowText
{
    /// <summary>The text of one cell; an empty cell (null) shows as the empty string.</summary>
    public static string Cell(IArrowArray column, int row)
    {
        if (column.IsNull(row))
        {
            return "";
        }

        return column switch
        {
            StringArray s => s.GetString(row) ?? "",
            BooleanArray b => b.GetValue(row) is true ? "true" : "false",
            Decimal128Array d => Format(d.GetValue(row)),
            Decimal256Array d => Format(d.GetValue(row)),
            DoubleArray d => Format(d.GetValue(row)),
            FloatArray f => Format(f.GetValue(row)),
            Int64Array i => Format(i.GetValue(row)),
            Int32Array i => Format(i.GetValue(row)),
            Int16Array i => Format(i.GetValue(row)),
            Int8Array i => Format(i.GetValue(row)),
            UInt64Array i => Format(i.GetValue(row)),
            UInt32Array i => Format(i.GetValue(row)),
            Date32Array d => d.GetDateOnly(row)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            Date64Array d => d.GetDateOnly(row)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            TimestampArray t => t.GetTimestamp(row)?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "",
            _ => "…",
        };
    }

    /// <summary>Whether a column holds numbers, which the grid aligns to the right.</summary>
    public static bool IsNumeric(IArrowArray column) => column is Decimal128Array or Decimal256Array or DoubleArray or FloatArray
        or Int64Array or Int32Array or Int16Array or Int8Array or UInt64Array or UInt32Array;

    /// <summary>Every cell of <paramref name="batch"/> as text, row by row, up to <paramref name="limit"/> rows.</summary>
    public static string[][] Rows(RecordBatch batch, int limit)
    {
        int count = Math.Min(batch.Length, limit);
        var rows = new string[count][];
        for (int r = 0; r < count; r++)
        {
            var row = new string[batch.ColumnCount];
            for (int c = 0; c < batch.ColumnCount; c++)
            {
                row[c] = Cell(batch.Column(c), r);
            }

            rows[r] = row;
        }

        return rows;
    }

    private static string Format<T>(T? value)
        where T : struct, IFormattable
        => value is { } v ? v.ToString(null, CultureInfo.InvariantCulture) : "";
}
