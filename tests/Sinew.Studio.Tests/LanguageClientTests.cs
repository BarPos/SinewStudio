using Sinew.Studio.Lsp;

namespace Sinew.Studio.Tests;

/// <summary>Runs against a real <c>sinew lsp</c>; skipped when sinew is not bundled, on the PATH or in SINEW_STUDIO_SINEW.</summary>
public sealed class LanguageClientTests
{
    private const string Uri = "untitled:test.snw";

    [Fact]
    public async Task Reports_problems_as_the_text_changes()
    {
        await using var client = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        var published = new TaskCompletionSource<IReadOnlyList<LspDiagnostic>>();
        client.DiagnosticsPublished += (uri, diagnostics) =>
        {
            if (uri == Uri && diagnostics.Count > 0)
            {
                published.TrySetResult(diagnostics);
            }
        };

        await client.OpenAsync(Uri, "price = 2\n");
        await client.ChangeAsync(Uri, "price = 2\ntotal = nope + price\n");

        var diagnostics = await published.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
        Assert.Contains(diagnostics, d => d.Severity == LspSeverity.Error && d.Range.Start.Line == 1);
    }

    [Fact]
    public async Task Completes_formats_and_reports_its_version()
    {
        await using var client = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        Assert.False(string.IsNullOrEmpty(client.ServerVersion));

        string text = "price=2\npri";
        await client.OpenAsync(Uri, text);
        var items = await client.CompleteAsync(Uri, TextPositions.PositionOf(text, text.Length), ct);
        Assert.Contains(items, i => i.Label == "price");

        var edits = await client.FormatAsync(Uri, ct);
        Assert.NotEmpty(edits);
    }

    [Fact]
    public async Task Completes_the_names_of_a_projects_package()
    {
        string folder = Directory.CreateTempSubdirectory("sinew-studio-tests-").FullName;
        try
        {
            var ct = TestContext.Current.CancellationToken;
            Directory.CreateDirectory(Path.Combine(folder, "rates", "src"));
            await File.WriteAllTextAsync(Path.Combine(folder, "rates", "sinew.toml"), "[package]\nname = \"rates\"\nversion = \"0.1.0\"\n", ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "rates", "src", "lib.snw"), "fn gross(x) = x * 2\n", ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "sinew.toml"), "[project]\nname = \"p\"\n\n[dependencies]\nrates = { path = \"rates\" }\n", ct);
            await using var client = await StartAsync();
            string uri = new Uri(Path.Combine(folder, "a.snw")).AbsoluteUri;

            const string text = "use rates\nrates.";
            await client.OpenAsync(uri, text);
            var items = await client.CompleteAsync(uri, TextPositions.PositionOf(text, text.Length), ct);

            Assert.Contains(items, i => i.Label == "gross");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<LanguageClient> StartAsync()
    {
        string? sinew = SinewLocator.Find();
        if (sinew is null)
        {
            Assert.Skip("sinew was not found");
        }

        return await LanguageClient.StartAsync(sinew, Path.GetTempPath(), TestContext.Current.CancellationToken);
    }
}
