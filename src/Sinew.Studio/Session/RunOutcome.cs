namespace Sinew.Studio.Session;

/// <summary>What one run in the console session produced.</summary>
/// <param name="Code">The code that ran.</param>
/// <param name="Output">What the code printed with print and show, without colours.</param>
/// <param name="Display">The value as text, as the REPL shows it, without colours; null when the code produced no value.</param>
/// <param name="Error">The formatted error when the run failed.</param>
/// <param name="Png">The value drawn as a PNG, for charts.</param>
/// <param name="Html">The value as a self-contained HTML page, for charts, reports and values of plugins.</param>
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

    /// <summary><see cref="Output"/> with the colour codes it was printed with; see <see cref="StyledText"/>.</summary>
    public string StyledOutput { get => field ?? Output; init; }

    /// <summary><see cref="Display"/> with its colour codes.</summary>
    public string? StyledDisplay { get => field ?? Display; init; }

    /// <summary>
    /// Whether the value belongs to a plugin, such as a styled table: its text goes in the console and its page in
    /// Reports, while a report only shows as a page.
    /// </summary>
    public bool IsPluginValue { get; init; }

    /// <summary>The page of the last report or plugin value, such as a styled table, that show drew during the run; null when there was none.</summary>
    public string? ShownPage { get; init; }

    /// <summary>The files the run saved, as full paths.</summary>
    public IReadOnlyList<string> Saved { get; init; } = [];

    /// <summary>Whether the run was cancelled before it finished.</summary>
    public bool Cancelled { get; init; }
}
