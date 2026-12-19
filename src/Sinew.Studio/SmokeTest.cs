using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Sinew.Studio.Editor;
using Sinew.Studio.Lsp;
using Sinew.Studio.Session;
using Sinew.Studio.Views;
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
            RunOutcome shown = await window.RunAsync($"shown = read csv \"{csv}\"\nshow chart(shown, x: a, y: b) + line()\nshow chart(shown, x: a, y: b) + bars()");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Check("show draws charts into Plots", shown.Success && shown.Pictures.Count == 2 && window.PlotsPane.Count == 4 && window.ConsolePane.Transcript.Contains(SessionHost.ChartLine, StringComparison.Ordinal), shown.Error ?? $"{shown.Pictures.Count} pictures, {window.PlotsPane.Count} in Plots");
            await window.RunAsync($"points = read csv \"{csv}\"");
            Check("environment pane", window.EnvironmentPane.Bindings.Any(b => b.Name == "points" && b.Type == "table"), string.Join(", ", window.EnvironmentPane.Bindings.Select(b => b.Name)));
            var grid = await window.ViewTableAsync("points");
            Check("data viewer", grid is { RowCount: 4 } && grid.ColumnNames.SequenceEqual(["a", "b"]), $"{grid?.RowCount} rows");
            RunOutcome explained = await window.RunAsync("explain points");
            RunOutcome why = await window.RunAsync("why points[2]");
            Check("explain and why", explained.Success && why.Success && explained.Output.Contains("points.csv", StringComparison.Ordinal), explained.Error ?? why.Error ?? "");
            var asking = window.RunAsync("who = ask(\"Your name?\")\n\"Hello, {who}\"");
            QuestionDialog? question = null;
            for (int i = 0; i < 100 && question is null; i++)
            {
                await Task.Delay(50);
                question = window.OwnedWindows.OfType<QuestionDialog>().FirstOrDefault();
            }

            question?.Answer("Ada");
            RunOutcome asked = await asking;
            Check("question dialog", question?.Prompt == "Your name?" && asked.Display?.Contains("Hello, Ada", StringComparison.Ordinal) == true, asked.Error ?? asked.Display ?? "no dialog");
            RunOutcome report = await window.RunAsync("report \"Smoke\" do\n  text \"Made in Studio.\"\nend");
            Check("report HTML", report.Png is null && report.Html?.Contains("Made in Studio.", StringComparison.Ordinal) == true, report.Error ?? $"{report.Html?.Length ?? 0} characters");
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

            // Notebooks: open one, run its cells in the session, edit, save and render it to HTML.
            string notebookFile = Path.Combine(folder, "points.snwnb");
            await File.WriteAllTextAsync(notebookFile, $"---\ntitle: Points\n---\n# Points\n\n```sinew load\nnb = read csv \"{csv}\"\nnb | count\n```\n\n```sinew\nchart(nb, x: a, y: b) + line()\n```\n");
            await window.OpenFileAsync(notebookFile);
            var notebook = window.NotebookPane;
            Check("notebook opens", window.IsNotebookOpen && notebook.Cells.Count == 3 && notebook.CodeCells.Count() == 2 && notebook.NotebookTitle == "Points", $"{notebook.Cells.Count} cells");
            clock.Restart();
            await window.RunAllCellsAsync();
            var cells = notebook.CodeCells.ToList();
            Check("notebook cells run", cells[0].Outcome?.Display?.Trim() == "4" && cells[1].Outcome?.Png is { Length: > 8 }, cells[0].Outcome?.Error ?? cells[1].Outcome?.Error ?? cells[0].Outcome?.Display ?? "");
            Console.WriteLine($"info  notebook run all: {clock.ElapsedMilliseconds} ms");
            var added = notebook.AddCell(new Notebooks.NotebookCellText(true, ""), focus: false);
            added.SetSource("nb | where b > 3 | count");
            await window.RunCellAsync(added);
            Check("notebook new cell", added.Outcome?.Display?.Trim() == "2", added.Outcome?.Error ?? added.Outcome?.Display ?? "");
            if (window.Language.IsConnected)
            {
                // The whole notebook goes to sinew lsp; its problems come back in file lines and land in the right cell.
                var broken = notebook.AddCell(new Notebooks.NotebookCellText(true, ""), focus: false);
                broken.SetSource("total = nb_missing + 1");
                for (int i = 0; i < 100 && !broken.Problems.Any(d => d.IsError); i++)
                {
                    await Task.Delay(100);
                }

                var problem = broken.Problems.FirstOrDefault(d => d.IsError);
                bool onName = problem is not null && broken.Source.Substring(problem.Start, Math.Min(problem.Length, broken.Source.Length - problem.Start)).Contains("nb_missing", StringComparison.Ordinal);
                Check("notebook cells get errors as you type", onName && cells.All(c => c.Problems.Count == 0), problem?.Message ?? "none");
                notebook.Remove(broken);
            }

            await window.SaveFileAsync(notebookFile);
            string savedNotebook = await File.ReadAllTextAsync(notebookFile);
            Check("notebook saved", savedNotebook.StartsWith("---\ntitle: Points\n---\n", StringComparison.Ordinal) && savedNotebook.Contains("```sinew load\n", StringComparison.Ordinal) && savedNotebook.Contains("nb | where b > 3 | count\n```", StringComparison.Ordinal), savedNotebook.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string? page = await window.RenderNotebookAsync();
            string pageText = page is null ? "" : await File.ReadAllTextAsync(page);
            Check("notebook rendered", pageText.Contains("<svg", StringComparison.Ordinal) && pageText.Contains("nb | where b &gt; 3 | count", StringComparison.Ordinal), page ?? "no page");

            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } notebookShot)
            {
                SaveScreenshot(window, Path.ChangeExtension(notebookShot, null) + "-notebook.png");
            }

            // The agent pane, against the scripted agent built into sinew-studio: a reply, a tool call, a file
            // read, a permission question and an edit of the open notebook.
            window.ShowAgentPane();
            var agent = window.AgentPane;
            if (!Agents.AgentSettings.IsConfigured)
            {
                Check("agent pane points to settings", agent.ShowsSetup, agent.StatusText);
            }

            bool connected = await agent.ConnectAsync($"\"{Environment.ProcessPath}\" {Agents.FakeAgent.Option}");
            Check("agent connects", connected && agent.Session?.AgentName == "fake-agent 1.0", agent.StatusText);
            if (connected)
            {
                var turn = agent.SendAsync("hello");
                for (int i = 0; i < 100 && agent.PendingPermission is null && !turn.IsCompleted; i++)
                {
                    await Task.Delay(100);
                }

                Check("agent asks permission", agent.PendingPermission?.Title == "Edit points.snwnb", agent.PendingPermission?.Title ?? "no question");
                agent.AnswerPermission("allow");
                string? reason = await turn.WaitAsync(TimeSpan.FromSeconds(20));
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                string transcript = agent.Transcript;
                Check("agent reply and tool call", reason == "end_turn" && transcript.Contains("You said: hello", StringComparison.Ordinal) && transcript.Contains("✓ Read the open file", StringComparison.Ordinal) && transcript.Contains("I added a comment.", StringComparison.Ordinal), reason + ": " + transcript.Replace('\n', ' '));
                Check("agent edits the open file", window.NotebookPane.Text.Contains("# reviewed by the fake agent", StringComparison.Ordinal));
                Check("agent runs in the console session", transcript.Contains("✓ studio_run", StringComparison.Ordinal) && transcript.Contains("42", StringComparison.Ordinal) && window.ConsolePane.Transcript.Contains("> agent_answer = 6 * 7", StringComparison.Ordinal) && window.EnvironmentPane.Bindings.Any(b => b.Name == "agent_answer"), window.EnvironmentPane.Bindings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await agent.DisconnectAsync();
            }

            // A project folder: the Files pane lists it, the agent may use files in it and the open file only,
            // and the editor follows changes made on disk (by the agent or another program).
            string live = Path.Combine(folder, "live.snw");
            await File.WriteAllTextAsync(live, "a = 1\n");
            await window.OpenFileAsync(live);
            window.OpenFolder(folder);
            Check("files pane", window.FilesPane.Paths.Any(p => p.EndsWith("live.snw", StringComparison.Ordinal)) && window.FilesPane.Paths.Any(p => p.EndsWith("points.csv", StringComparison.Ordinal)), string.Join(", ", window.FilesPane.Paths.Select(Path.GetFileName)));
            string outside = Path.Combine(Path.GetTempPath(), $"sinew-studio-outside-{Environment.ProcessId}.snw");
            Check("agent kept to the project", window.MayUse(Path.Combine(folder, "new.csv")) && window.MayUse(live) && !window.MayUse(outside));
            await File.WriteAllTextAsync(live, "a = 2\nb = a * 3\n");
            for (int i = 0; i < 100 && window.Editor.Text != "a = 2\nb = a * 3\n"; i++)
            {
                await Task.Delay(100);
            }

            Check("editor follows changes on disk", window.Editor.Text == "a = 2\nb = a * 3\n", window.Editor.Text.Replace('\n', ' '));

            // Ctrl+Enter (Cmd+Enter on macOS) in the script editor runs the line, through the window's shortcuts.
            window.Editor.Focus();
            window.Editor.CaretOffset = 0;
            var key = OperatingSystem.IsMacOS() ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control;
            int beforeKey = window.ConsolePane.Transcript.Length;
            window.Editor.TextArea.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter, KeyModifiers = key });
            for (int i = 0; i < 50 && !window.ConsolePane.Transcript[beforeKey..].Contains("> a = 2", StringComparison.Ordinal); i++)
            {
                await Task.Delay(100);
            }

            Check("Ctrl+Enter runs the line", window.ConsolePane.Transcript[beforeKey..].Contains("> a = 2", StringComparison.Ordinal), window.ConsolePane.Transcript[beforeKey..].Trim());

            // The file chooser (Ctrl+P) and the command palette (Ctrl+Shift+P).
            window.ShowFileChooser();
            window.Palette.Type("live");
            Check("file chooser", window.Palette.IsVisible && window.Palette.Items.FirstOrDefault()?.Path == "live.snw", string.Join(", ", window.Palette.Items.Select(i => i.Path)));
            window.Palette.Close();
            window.ShowCommandPalette();
            window.Palette.Type(">theme light");
            Check("command palette", window.Palette.IsCommandMode && window.Palette.Items.FirstOrDefault()?.Title == "Theme: Light", string.Join(", ", window.Palette.Items.Select(i => i.Title)));
            window.Palette.Close();

            // Settings: the AI agent section, as the Agent pane's button opens it.
            var settingsWindow = window.OpenSettings(Views.SettingsWindow.Agent);
            Check("settings window", settingsWindow.IsVisible && settingsWindow.Section == Views.SettingsWindow.Agent && settingsWindow.Command.Length > 0, settingsWindow.Section);
            settingsWindow.Close();

            // CI keeps a picture of the window from every platform, with a script and its charts on show.
            string demo = Path.Combine(folder, "sales.snw");
            await File.WriteAllTextAsync(demo, $"sales = read csv \"{csv}\"\nshow sales\nshow chart(sales, x: a, y: b) + line()\ntotal = sales | summarize total = sum(b)\n");
            await window.OpenFileAsync(demo);
            await window.RunAsync(window.Editor.Text);

            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } screenshot)
            {
                SaveScreenshot(window, screenshot);
                Console.WriteLine($"info  screenshot: {screenshot}");
            }
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // Windows may still hold the watched folder open; it is a temporary folder.
            }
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
