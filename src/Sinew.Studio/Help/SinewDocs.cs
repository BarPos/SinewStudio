using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Sinew.Studio.Lsp;

namespace Sinew.Studio.Help;

/// <summary>A page of the Sinew reference: its name (verbs), title and blocks.</summary>
internal sealed record DocPage(string Name, string Title, IReadOnlyList<DocBlock> Blocks);

/// <summary>A place in the reference that matches a search: a page and, when it is under one, a heading.</summary>
internal sealed record DocHit(DocPage Page, DocHeading? Heading, string Snippet, int Score);

/// <summary>
/// The Sinew reference, read from the sinew program bundled with Studio (through <c>sinew mcp</c>, which carries the
/// pages built in), so it works offline and always matches the engine Studio runs.
/// </summary>
internal sealed class SinewDocs
{
    private SinewDocs(IReadOnlyList<DocPage> pages, string version)
    {
        Pages = pages;
        Version = version;
    }

    /// <summary>The pages, in the order sinew lists them.</summary>
    public IReadOnlyList<DocPage> Pages { get; }

    /// <summary>The pages of the packages the open project has installed.</summary>
    public IReadOnlyList<DocPage> PackagePages { get; set; } = [];

    /// <summary>Every page: the reference, then the packages.</summary>
    public IEnumerable<DocPage> AllPages => Pages.Concat(PackagePages);

    /// <summary>The sinew version the pages came from.</summary>
    public string Version { get; }

    public DocPage? Find(string name) => AllPages.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads every page from sinew; throws when sinew cannot be found or does not answer.</summary>
    public static async Task<SinewDocs> LoadAsync(CancellationToken cancel)
    {
        string sinew = SinewLocator.Find() ?? throw new FileNotFoundException("sinew was not found next to Studio or on the PATH");
        var start = new ProcessStartInfo(sinew)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetTempPath(),
        };
        start.ArgumentList.Add("mcp");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("sinew did not start");
        _ = process.StandardError.ReadToEndAsync(cancel);
        var input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        int id = 0;

        async Task<JsonNode?> CallAsync(string method, JsonObject? parameters)
        {
            int mine = ++id;
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = mine, ["method"] = method };
            if (parameters is not null)
            {
                message["params"] = parameters;
            }

            await input.WriteLineAsync(message.ToJsonString().AsMemory(), cancel);
            while (await process.StandardOutput.ReadLineAsync(cancel) is { } line)
            {
                if (line.Length == 0 || JsonNode.Parse(line) is not JsonObject reply || reply["id"]?.GetValue<int>() != mine)
                {
                    continue;
                }

                if (reply["error"] is { } error)
                {
                    throw new InvalidOperationException(error["message"]?.GetValue<string>() ?? "sinew mcp failed");
                }

                return reply["result"];
            }

            throw new InvalidOperationException("sinew mcp stopped answering");
        }

        async Task<string> DocsAsync(string? page)
        {
            var arguments = new JsonObject();
            if (page is not null)
            {
                arguments["page"] = page;
            }

            var result = await CallAsync("tools/call", new JsonObject { ["name"] = "sinew_docs", ["arguments"] = arguments });
            return result?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        }

        try
        {
            var initialized = await CallAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "sinew-studio-help", ["version"] = StudioInfo.Version },
            });
            string version = initialized?["serverInfo"]?["version"]?.GetValue<string>() ?? "";
            await input.WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }.ToJsonString().AsMemory(), cancel);
            var names = (await DocsAsync(null)).Split('\n').Skip(1).Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
            var pages = new List<DocPage>();
            foreach (string name in Order(names))
            {
                var (title, blocks) = MarkdownDoc.Parse(await DocsAsync(name));
                pages.Add(new DocPage(name, title.Length > 0 ? title : name, blocks));
            }

            return new SinewDocs(pages, version);
        }
        finally
        {
            input.Close();
            try
            {
                if (!process.WaitForExit(2000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }
        }
    }

    /// <summary>The order a reader meets the pages in: the language first, then data, charts and the rest.</summary>
    internal static IEnumerable<string> Order(IEnumerable<string> names)
    {
        string[] first = ["language", "verbs", "functions", "readers", "charts", "marks", "show", "checks", "units", "reports", "notebooks", "live", "arguments", "projects", "packages", "cli", "embedding"];
        var list = names.ToList();
        return list.OrderBy(n => Array.IndexOf(first, n) is int at and >= 0 ? at : first.Length).ThenBy(n => n, StringComparer.Ordinal);
    }

    /// <summary>
    /// Finds <paramref name="query"/> in the reference: headings first (an exact name such as summarize ranks highest),
    /// then code and text. At most <paramref name="limit"/> hits.
    /// </summary>
    public List<DocHit> Search(string query, int limit = 40)
    {
        string q = query.Trim();
        if (q.Length == 0)
        {
            return [];
        }

        var hits = new List<DocHit>();
        foreach (var page in AllPages)
        {
            DocHeading? under = null;
            foreach (var block in page.Blocks)
            {
                switch (block)
                {
                    case DocHeading heading:
                        under = heading;
                        string words = heading.Text;
                        if (string.Equals(words, q, StringComparison.OrdinalIgnoreCase) || words.Split([' ', ',', '(', ')', '`'], StringSplitOptions.RemoveEmptyEntries).Any(w => string.Equals(w, q, StringComparison.OrdinalIgnoreCase)))
                        {
                            hits.Add(new DocHit(page, heading, heading.Text, 100 - heading.Level));
                        }
                        else if (words.Contains(q, StringComparison.OrdinalIgnoreCase))
                        {
                            hits.Add(new DocHit(page, heading, heading.Text, 60 - heading.Level));
                        }

                        break;
                    default:
                        string text = Text(block);
                        int at = text.IndexOf(q, StringComparison.OrdinalIgnoreCase);
                        if (at >= 0)
                        {
                            hits.Add(new DocHit(page, under, Snippet(text, at, q.Length), block is DocCode ? 20 : 10));
                        }

                        break;
                }
            }
        }

        // One hit per heading, the best one; then best first, in reading order.
        return hits
            .GroupBy(h => (h.Page.Name, h.Heading?.Anchor))
            .Select(g => g.OrderByDescending(h => h.Score).First())
            .OrderByDescending(h => h.Score)
            .Take(limit)
            .ToList();
    }

    internal static string Text(DocBlock block) => block switch
    {
        DocHeading h => h.Text,
        DocParagraph p => MarkdownDoc.Plain(p.Text),
        DocCode c => c.Code,
        DocList l => string.Join("\n", l.Items.Select(MarkdownDoc.Plain)),
        DocTable t => string.Join("\n", t.Rows.Prepend(t.Header).Select(r => string.Join(" | ", r.Select(MarkdownDoc.Plain)))),
        DocQuote q => MarkdownDoc.Plain(q.Text),
        _ => "",
    };

    private static string Snippet(string text, int at, int length)
    {
        int start = Math.Max(0, at - 40);
        int end = Math.Min(text.Length, at + length + 60);
        string snippet = text[start..end].Replace('\n', ' ');
        return (start > 0 ? "…" : "") + snippet + (end < text.Length ? "…" : "");
    }
}
