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
