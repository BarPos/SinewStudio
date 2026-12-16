namespace Sinew.Studio.Session;

/// <summary>What one run in the console session produced.</summary>
/// <param name="Code">The code that ran.</param>
/// <param name="Output">What the code printed with print and show.</param>
/// <param name="Display">The value as text, as the REPL shows it; null when the code produced no value.</param>
/// <param name="Error">The formatted error when the run failed.</param>
/// <param name="Png">The value drawn as a PNG, for charts.</param>
/// <param name="Html">The value as a self-contained HTML page, for charts.</param>
/// <param name="Rows">The number of rows when the value is a table.</param>
/// <param name="Columns">The number of columns when the value is a table.</param>
internal sealed record RunOutcome(
    string Code,
    string Output,
    string? Display,
    string? Error,
    byte[]? Png,
    string? Html,
    int? Rows,
    int? Columns)
{
    public bool Success => Error is null;

    /// <summary>The charts that show drew during the run, as PNGs, in order. The value's own chart is in <see cref="Png"/>.</summary>
    public IReadOnlyList<byte[]> Pictures { get; init; } = [];

    /// <summary>Whether the run was cancelled before it finished.</summary>
    public bool Cancelled { get; init; }
}
