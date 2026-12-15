using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Sinew.Studio.Editor;
using Sinew.Studio.Lsp;
using Sinew.Studio.Session;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace Sinew.Studio;

/// <summary>
/// sinew-studio --smoke-test: the M0 gate. It opens the real window and checks, on the platform it runs on,
/// that the parts of the UI stack work together: the dock layout, the editor with the Sinew grammar,
/// the engine in the console session, Sinew's chart renderer, and the system web view.
/// Prints one line per check and exits with 0 when all required checks pass.
/// </summary>
internal static class SmokeTest
{
    public static async Task<int> RunAsync(MainWindow window)
    {
        var failures = new List<string>();
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {name}{(detail.Length > 0 ? ": " + detail : "")}");
            if (!ok)
            {
                failures.Add(name);
            }
        }

        try
        {
            Console.WriteLine($"Sinew Studio {StudioInfo.Version}, Sinew engine {StudioInfo.EngineVersion}, {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}");
            Check("window opened", window.IsVisible);
            Check("dock layout", window.Layout.VisibleDockables?.Count > 0);

            var registry = new Registry(new SinewRegistryOptions(ThemeName.LightPlus));
            var grammar = registry.LoadGrammar(SinewRegistryOptions.ScopeName);
            var tokens = grammar?.TokenizeLine("total = sum(amount)  # paid only", null, TimeSpan.FromSeconds(5));
            Check("Sinew grammar", tokens is not null && tokens.Tokens.Length > 3, $"{tokens?.Tokens.Length ?? 0} tokens");
            Check("editor", window.Editor.Document.LineCount > 1);

            RunOutcome gate = await window.RunAsync("0.1 + 0.2 == 0.3");
            Check("engine", gate.Success && gate.Display?.Trim() == "true", gate.Error ?? gate.Display ?? "");

            string folder = Path.Combine(Path.GetTempPath(), $"sinew-studio-smoke-{Environment.ProcessId}");
            Directory.CreateDirectory(folder);
            string csv = Path.Combine(folder, "points.csv").Replace('\\', '/');
            await File.WriteAllTextAsync(csv, "a,b\n1,2\n2,4\n3,3\n4,5\n");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RunOutcome chart = await window.RunAsync($"chart(read csv \"{csv}\", x: a, y: b) + line()");
            long firstChart = clock.ElapsedMilliseconds;
            clock.Restart();
            await window.RunAsync($"chart(read csv \"{csv}\", x: a, y: b) + line()");
            Console.WriteLine($"info  run a line to a chart in Plots: first {firstChart} ms, next {clock.ElapsedMilliseconds} ms (M1 gate: under 1000 ms)");
            bool isPng = chart.Png is { Length: > 8 } png && png[1] == (byte)'P' && png[2] == (byte)'N' && png[3] == (byte)'G';
            Check("chart rendered to PNG", isPng, chart.Error ?? $"{chart.Png?.Length ?? 0} bytes");
            Check("plots pane shows it", window.PlotsPane.Current is not null && window.PlotsPane.Count == 2);
            Check("console transcript", window.ConsolePane.Transcript.Contains("> 0.1 + 0.2 == 0.3", StringComparison.Ordinal));

            // The bundled sinew runs the language server. A build without it (BundleSinew=false) only reports it.
            await window.LanguageServerStarted;
            bool bundled = File.Exists(Path.Combine(AppContext.BaseDirectory, SinewLocator.ExecutableName));
            if (bundled || window.Language.IsConnected)
            {
                Check("language server", window.Language.IsConnected, window.Language.Status);
                string saved = Path.Combine(folder, "saved.snw");
                window.Editor.Text = "x=1+2\n";
                await window.SaveFileAsync(saved);
                string written = await File.ReadAllTextAsync(saved);
                Check("format on save", written == "x = 1 + 2\n", written.Trim());

                window.Editor.Text = "price = 2\ntotal = nope + price\n";
                for (int i = 0; i < 100 && !window.Language.Diagnostics.Any(d => d.IsError); i++)
                {
                    await Task.Delay(100);
                }

                Check("errors as you type", window.Language.Diagnostics.Any(d => d.IsError), window.Language.Diagnostics.FirstOrDefault(d => d.IsError)?.Message ?? "none");
            }
            else
            {
                Console.WriteLine($"info  language server: {window.Language.Status}");
            }

            // The web view is reported, not required: the spike measures where it works. The platform
            // creates it only once the pane is on screen, so the Reports tab comes to the front first.
            window.ShowReportsPane();
            if (chart.Html is not null)
            {
                window.ReportsPane.Show(chart.Html);
            }

            for (int i = 0; i < 100 && !window.ReportsPane.WebViewCreated && !window.ReportsPane.WebViewStatus.StartsWith("unavailable", StringComparison.Ordinal); i++)
            {
                await Task.Delay(200);
            }

            Console.WriteLine($"info  web view: {window.ReportsPane.WebViewStatus}");

            // Windows and macOS always have a system web view, so failing to set it up there is a bug in Studio.
            if (!OperatingSystem.IsLinux())
            {
                Check("web view set up", !window.ReportsPane.WebViewStatus.StartsWith("unavailable", StringComparison.Ordinal), window.ReportsPane.WebViewStatus);
            }

            // CI keeps a picture of the window from every platform.
            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } screenshot)
            {
                SaveScreenshot(window, screenshot);
                Console.WriteLine($"info  screenshot: {screenshot}");
            }
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL  unexpected error: {ex}");
            failures.Add("unexpected error");
        }

        await Dispatcher.UIThread.InvokeAsync(() => { });
        Console.WriteLine(failures.Count == 0 ? "smoke test passed" : $"smoke test failed: {string.Join(", ", failures)}");
        return failures.Count == 0 ? 0 : 1;
    }

    private static void SaveScreenshot(MainWindow window, string path)
    {
        var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
        using var bitmap = new RenderTargetBitmap(size);
        bitmap.Render(window);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }
}
