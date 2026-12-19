using Sinew.Studio.Session;

namespace Sinew.Studio.Tests;

public sealed class ImportCodeTests
{
    [Theory]
    [InlineData("sales.csv", "csv")]
    [InlineData("SALES.TSV", "csv")]
    [InlineData("book.xlsx", "xlsx")]
    [InlineData("orders.json", "json")]
    [InlineData("log.jsonl", "ndjson")]
    [InlineData("t.parquet", "parquet")]
    [InlineData("t.feather", "arrow")]
    [InlineData("notes.docx", null)]
    public void Picks_the_reader_by_extension(string file, string? reader)
        => Assert.Equal(reader, ImportCode.ReaderFor(file));

    [Theory]
    [InlineData("Sales 2024.csv", "sales_2024")]
    [InlineData("2024-sales.csv", "data_2024_sales")]
    [InlineData("---.csv", "data")]
    [InlineData("Zamówienia.csv", "zam_wienia")]
    public void Names_the_table_after_the_file(string file, string name)
    {
        Assert.Equal(name, ImportCode.NameFor(file));
        Assert.True(ImportCode.IsName(name));
    }

    [Fact]
    public void Uses_a_relative_path_inside_the_folder_and_escapes_the_text()
    {
        string folder = Path.Combine(Path.GetTempPath(), "proj");
        Assert.Equal("sales = read csv \"data/sales.csv\"", ImportCode.For("sales", Path.Combine(folder, "data", "sales.csv"), folder));

        string outside = Path.Combine(Path.GetTempPath(), "other", "a{b}.parquet");
        string code = ImportCode.For("t", outside, folder);
        Assert.StartsWith("t = read parquet \"", code, StringComparison.Ordinal);
        Assert.Contains("a\\{b\\}.parquet\"", code, StringComparison.Ordinal);
        Assert.DoesNotContain("..", code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sales", true)]
    [InlineData("s_1", true)]
    [InlineData("1s", false)]
    [InlineData("my table", false)]
    [InlineData("", false)]
    public void Knows_a_name(string name, bool ok) => Assert.Equal(ok, ImportCode.IsName(name));
}
