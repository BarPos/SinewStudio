using Sinew.Studio.Editor;
using Sinew.Studio.Help;

namespace Sinew.Studio.Tests;

public sealed class HelpTests
{
    private const string Page = """
        ---
        title: Table verbs
        nav_order: 2
        ---

        # Table verbs
        {: .no_toc }

        1. TOC
        {:toc}

        A pipeline passes a table from verb to verb with `|`. See [missing values](checks.md#missing-values)
        and **bold** words.

        ```sinew
        show sales | where amount > 0
        ```

        ## group by, summarize

        | Verb | What it does |
        | --- | --- |
        | `where` | keeps rows \| filters |
        | `select` | keeps columns |

        - first item
          wrapped on
        - second with `code`
          - nested

        > A note.
        """;

    [Fact]
    public void Reads_a_reference_page()
    {
        var (title, blocks) = MarkdownDoc.Parse(Page);
        Assert.Equal("Table verbs", title);
        Assert.Collection(blocks,
            b => Assert.Equal(new DocHeading(1, "Table verbs", "table-verbs"), b),
            b => Assert.Equal("A pipeline passes a table from verb to verb with `|`. See [missing values](checks.md#missing-values) and **bold** words.", Assert.IsType<DocParagraph>(b).Text),
            b => Assert.Equal(new DocCode("sinew", "show sales | where amount > 0"), b),
            b => Assert.Equal(new DocHeading(2, "group by, summarize", "group-by-summarize"), b),
            b =>
            {
                var table = Assert.IsType<DocTable>(b);
                Assert.Equal(["Verb", "What it does"], table.Header);
                Assert.Equal(2, table.Rows.Count);
                Assert.Equal("keeps rows | filters", table.Rows[0][1]);
            },
            b =>
            {
                var list = Assert.IsType<DocList>(b);
                Assert.False(list.Numbered);
                Assert.Equal(["first item wrapped on", "second with `code`\n· nested"], list.Items);
            },
            b => Assert.Equal(new DocQuote("A note."), b));
    }

    [Fact]
    public void Splits_inline_text()
    {
        var inlines = MarkdownDoc.Inlines("Use `sum(x)`, see [checks](checks.md#expect), **not** *this*; region_id stays and a * b too.");
        Assert.Equal(
            [
                new DocInline("Use ", DocInlineKind.Plain),
                new DocInline("sum(x)", DocInlineKind.Code),
                new DocInline(", see ", DocInlineKind.Plain),
                new DocInline("checks", DocInlineKind.Link, "checks.md#expect"),
                new DocInline(", ", DocInlineKind.Plain),
                new DocInline("not", DocInlineKind.Bold),
                new DocInline(" ", DocInlineKind.Plain),
                new DocInline("this", DocInlineKind.Italic),
                new DocInline("; region_id stays and a * b too.", DocInlineKind.Plain),
            ],
            inlines);
    }

    [Theory]
    [InlineData("CSV files", "csv-files")]
    [InlineData("`read csv`: options", "read-csv-options")]
    [InlineData("Missing values (`na`)", "missing-values-na")]
    public void Makes_anchors_as_the_docs_site_does(string heading, string anchor) => Assert.Equal(anchor, MarkdownDoc.Anchor(heading));

    [Theory]
    [InlineData("x = sales | summarize total = sum(amount)", 16, "summarize")]
    [InlineData("x = sales | summarize total", 21, "summarize")]
    [InlineData("x = sum(amount)", 4, "sum")]
    [InlineData("x = 12", 5, "")]
    [InlineData("a  b", 1, "a")]
    [InlineData("a  b", 2, "")]
    public void Finds_the_word_at_the_cursor(string text, int offset, string word) => Assert.Equal(word, Words.At(text, offset));

    [Fact]
    public void Orders_pages_for_reading() => Assert.Equal(["language", "verbs", "cli", "zzz"], SinewDocs.Order(["zzz", "cli", "verbs", "language"]));
}
