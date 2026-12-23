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
            // Started from Finder, Studio takes the login shell's PATH (for npx); elsewhere this finishes at once.
            await StartupEnvironment.ShellPath.WaitAsync(TimeSpan.FromSeconds(20));
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            Check("startup environment", path.Length > 0 && Directory.Exists(Environment.CurrentDirectory), $"{path.Split(Path.PathSeparator).Length} PATH folders, in {Environment.CurrentDirectory}");

            // A pane dragged out floats in its own window; closing that window, or Reset layout, brings it back.
            window.FloatTool("Environment");
            await Task.Delay(300);
            bool floated = window.IsToolPlaced("Environment", out bool isFloating) && isFloating && window.FloatingWindows.Count == 1;
            foreach (var floatingWindow in window.FloatingWindows)
            {
                window.CloseFloatingWindow(floatingWindow);
            }

            await Task.Delay(300);
            bool back = window.IsToolPlaced("Environment", out isFloating) && !isFloating;
            window.FloatTool("Plots");
            await Task.Delay(300);
            window.ResetLayout();
            // Closing the floating window and rebuilding the layout are posted to the UI thread and can take
            // a while on a slow runner, so wait for each part instead of a fixed delay.
            bool windowsGone = await WaitUntilAsync(() => window.FloatingWindows.Count == 0);
            bool plotsDocked = await WaitUntilAsync(() => window.IsToolPlaced("Plots", out bool f) && !f);
            window.ShowTool("Plots");
            bool plotsShown = await WaitUntilAsync(() => Avalonia.Controls.TopLevel.GetTopLevel(window.PlotsPane) == window);
            bool reset = windowsGone && plotsDocked && plotsShown;
            Check("panes float and come back", floated && back && reset,
                $"floated {floated}, back after closing {back}, reset {reset} (windows closed {windowsGone}, Plots docked {plotsDocked}, Plots shown {plotsShown})");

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

            // RStudio-style environment management: open a value as text, import a file, remove values, filter.
            await window.RunAsync("xs = [1, 2, 3]\nperson = {name: \"Ada\", age: 36}");
            var valueTab = await window.ViewValueAsync("person");
            await window.ImportDataAsync(csv, "imported");
            bool imported = window.EnvironmentPane.Bindings.Any(b => b.Name == "imported" && b.Type == "table") && window.ConsolePane.Transcript.Contains("> imported = read csv", StringComparison.Ordinal);
            window.EnvironmentPane.Show(window.EnvironmentPane.Bindings);
            window.EnvironmentPane.Select("xs", "imported");
            var removing = new TaskCompletionSource();
            window.EnvironmentPane.RemoveRequested += Done;
            void Done(IReadOnlyList<string> names) => removing.TrySetResult();
            window.EnvironmentPane.RemoveSelected();
            await removing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            window.EnvironmentPane.RemoveRequested -= Done;
            await WaitUntilAsync(() => !window.EnvironmentPane.Bindings.Any(b => b.Name is "xs" or "imported"));
            bool removed = !window.EnvironmentPane.Bindings.Any(b => b.Name is "xs" or "imported") && window.EnvironmentPane.Bindings.Any(b => b.Name == "points");
            bool unbound = (await window.RunAsync("xs")).Success == false;
            window.EnvironmentPane.Filter = "pers";
            bool filtered = window.EnvironmentPane.Shown.Select(b => b.Name).SequenceEqual(["person"]);
            window.EnvironmentPane.Filter = "";
            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } environmentShot)
            {
                window.ShowTool("Environment");
                window.EnvironmentPane.Select("points");
                await Task.Delay(300);
                SaveScreenshot(window, Path.ChangeExtension(environmentShot, null) + "-environment.png");
            }

            Check("environment: open, import, remove, filter",
                valueTab?.Text.Contains("Ada", StringComparison.Ordinal) == true && imported && removed && unbound && filtered,
                $"value {valueTab?.Text.Length ?? 0} chars, imported {imported}, removed {removed}, unbound after removal {unbound}, filtered {filtered}");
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

                if (window.Language.CanRename)
                {
                    // Names the file binds: the places of the one under the cursor are marked, listed, and renamed together.
                    window.Editor.Text = "rate = 2\nprint(rate * 3)\nrate = rate + 1\n";
                    window.Editor.CaretOffset = window.Editor.Text.IndexOf("rate * 3", StringComparison.Ordinal) + 1;
                    var places = await window.FindReferencesAsync(showMenu: false);
                    bool marked = await WaitUntilAsync(() => window.Language.Highlighted.Count == 4);
                    Check("find references", places.Count == 4 && places.Count(p => p.IsBinding) == 2 && marked, $"{places.Count} places, {window.Language.Highlighted.Count} marked");
                    int renamedPlaces = await window.RenameSymbolAsync("price");
                    Check("rename a name", renamedPlaces == 4 && window.Editor.Text == "price = 2\nprint(price * 3)\nprice = price + 1\n", window.Editor.Text.ReplaceLineEndings(" | "));
                    window.Editor.CaretOffset = window.Editor.Text.LastIndexOf("price", StringComparison.Ordinal);
                    await window.Language.GoToDefinitionAsync();
                    Check("go to definition", window.Editor.CaretOffset == window.Editor.Text.IndexOf("price = price", StringComparison.Ordinal), $"caret at {window.Editor.CaretOffset}");
                }
                else
                {
                    Console.WriteLine("info  rename and references: this sinew is too old");
                }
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

            // The project's tasks (sinew.toml) and its tests, run by the sinew next to Studio.
            await File.WriteAllTextAsync(Path.Combine(folder, "sinew.toml"), "[project]\nname = \"smoke\"\nentry = \"greet.snw\"\n\n[tasks]\nhello = \"run greet.snw\"\n");
            await File.WriteAllTextAsync(Path.Combine(folder, "greet.snw"), "print(\"hello from a task\")\n");
            string tests = Path.Combine(folder, "tests");
            Directory.CreateDirectory(tests);
            await File.WriteAllTextAsync(Path.Combine(tests, "adds.snw"), "print(1 + 1)\n");
            await File.WriteAllTextAsync(Path.Combine(tests, "adds.out"), "2\n");
            await File.WriteAllTextAsync(Path.Combine(tests, "wrong.snw"), "print(2 + 2)\n");
            await File.WriteAllTextAsync(Path.Combine(tests, "wrong.out"), "5\n");
            window.OpenFolder(folder);
            Check("tasks pane lists the project's tasks", window.TasksPane.Project is { Name: "smoke", Entry: "greet.snw", Tasks: [{ Name: "hello" }] }, window.TasksPane.Project?.Name ?? "no project");
            Check("tests pane lists the tests", window.TestsPane.Tests.Count == 2, string.Join(", ", window.TestsPane.Tests.Select(Path.GetFileName)));
            if (Lsp.SinewLocator.Find() is null)
            {
                Console.WriteLine("info  tasks and tests: sinew was not found next to Studio or on the PATH");
            }
            else
            {
                int taskCode = await window.TasksPane.RunTaskAsync("hello");
                Check("a task runs", taskCode == 0 && window.TasksPane.Output.Contains("hello from a task", StringComparison.Ordinal), window.TasksPane.Output.Replace('\n', ' '));
                int testCode = await window.TestsPane.RunAsync();
                var results = window.TestsPane.Results;
                bool outcomes = results.TryGetValue(Path.Combine(tests, "adds.snw"), out var adds) && adds.Outcome == Projects.TestOutcome.Passed
                    && results.TryGetValue(Path.Combine(tests, "wrong.snw"), out var wrong) && wrong.Outcome == Projects.TestOutcome.Failed && wrong.Details.Length > 0;
                Check("test explorer runs the tests", testCode == 1 && outcomes, window.TestsPane.Summary);
                await window.TestsPane.RunAsync(Path.Combine(tests, "wrong.snw"), update: true);
                testCode = await window.TestsPane.RunAsync(Path.Combine(tests, "wrong.snw"));
                Check("test explorer updates a golden file", testCode == 0 && File.ReadAllText(Path.Combine(tests, "wrong.out")).Trim() == "4", window.TestsPane.Summary);
                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } testsShot)
                {
                    await window.TestsPane.RunAsync();
                    window.ShowTool("Tests");
                    await Task.Delay(300);
                    SaveScreenshot(window, Path.ChangeExtension(testsShot, null) + "-tests.png");
                    window.ShowTool("Tasks");
                    await Task.Delay(300);
                    SaveScreenshot(window, Path.ChangeExtension(testsShot, null) + "-tasks.png");
                    window.ShowTool("Project");
                }
            }

            // The file chooser (Ctrl+P) and the command palette (Ctrl+Shift+P).
            window.ShowFileChooser();
            window.Palette.Type("live");
            Check("file chooser", window.Palette.IsVisible && window.Palette.Items.FirstOrDefault()?.Path == "live.snw", string.Join(", ", window.Palette.Items.Select(i => i.Path)));
            window.Palette.Close();
            window.ShowCommandPalette();
            window.Palette.Type(">theme light");
            Check("command palette", window.Palette.IsCommandMode && window.Palette.Items.FirstOrDefault()?.Title == "Theme: Light", string.Join(", ", window.Palette.Items.Select(i => i.Title)));
            window.Palette.Close();

            // Keyboard: a key set in Settings runs its command at once, and the RStudio keymap changes keys without
            // undoing the person's own. The settings are put back afterwards.
            string? savedKeymap = StudioSettings.Load("keymap"), savedKeys = StudioSettings.Load("keys");
            try
            {
                Keymaps.Keymap.SavePreset(Keymaps.Keymap.Studio);
                Keymaps.Keymap.SaveOwn(new Dictionary<string, string>());
                window.ReloadKeys();
                var keyboard = window.OpenSettings(Views.SettingsWindow.Keyboard);
                Check("keyboard settings list the commands", keyboard.Section == Views.SettingsWindow.Keyboard && keyboard.KeyBoxes.ContainsKey("Edit: Insert a pipe ( | )"), $"{keyboard.KeyBoxes.Count} commands");
                keyboard.SetKey("Edit: Insert a pipe ( | )", "Ctrl+Shift+K");
                string before = window.Editor.Text;
                window.Editor.Focus();
                window.Editor.CaretOffset = 1;
                window.Editor.TextArea.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.K, KeyModifiers = key | Avalonia.Input.KeyModifiers.Shift });
                await Task.Delay(100);
                string after = window.Editor.Text;
                Check("a key set in Settings runs its command", after == before.Insert(1, " | "), after.Split('\n')[0]);
                window.Editor.Document.UndoStack.Undo();
                Keymaps.Keymap.SavePreset(Keymaps.Keymap.RStudio);
                window.ReloadKeys();
                string? Key(string label) => window.Commands.FirstOrDefault(c => c.Label == label)?.Shortcut?.Text;
                Check("RStudio keymap", Key("Edit: Format the file") == "Ctrl+Shift+A" && Key("Console: Clear the console") == "Ctrl+L" && Key("Edit: Insert a pipe ( | )") == "Ctrl+Shift+K",
                    $"format {Key("Edit: Format the file")}, clear {Key("Console: Clear the console")}, pipe {Key("Edit: Insert a pipe ( | )")}");
                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } keyboardShot)
                {
                    keyboard.ShowSection(Views.SettingsWindow.Keyboard);
                    await Task.Delay(300);
                    SaveScreenshot(keyboard, Path.ChangeExtension(keyboardShot, null) + "-keyboard.png");
                }

                keyboard.Close();
            }
            finally
            {
                StudioSettings.Save("keymap", savedKeymap ?? "");
                StudioSettings.Save("keys", savedKeys ?? "");
                window.ReloadKeys();
            }

            // Offline help: the reference comes from the bundled sinew, and looking a verb up opens its section.
            if (Lsp.SinewLocator.Find() is null)
            {
                Console.WriteLine("info  help: sinew was not found next to Studio or on the PATH");
            }
            else
            {
                var docs = await window.HelpPane.LoadAsync();
                Check("help reads the Sinew reference", docs is { Pages.Count: >= 10 } && docs.Find("verbs") is not null && docs.Find("language") is not null,
                    docs is null ? window.HelpPane.Problem ?? "" : $"{docs.Pages.Count} pages from sinew {docs.Version}");
                bool found = await window.HelpPane.LookUpAsync("summarize");
                Check("help looks up a verb", found && window.HelpPane.Page?.Name == "verbs", window.HelpPane.Page?.Name ?? "no page");
                window.HelpPane.ShowSearch("read csv");
                Check("help search", window.HelpPane.Hits.Count > 0 && window.HelpPane.Hits.Any(h => h.Page.Name == "readers"), string.Join(", ", window.HelpPane.Hits.Take(5).Select(h => h.Page.Name)));
                window.HelpPane.Follow("readers.md#csv-files");
                Check("help follows a link to another page", window.HelpPane.Page?.Name == "readers", window.HelpPane.Page?.Name ?? "no page");
                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } helpShot)
                {
                    window.ShowTool("Help");
                    await window.HelpPane.LookUpAsync("summarize");
                    await Task.Delay(400);
                    Check("help scrolls to the looked-up heading", window.HelpPane.ScrollOffset > 100, $"offset {window.HelpPane.ScrollOffset:0}");
                    SaveScreenshot(window, Path.ChangeExtension(helpShot, null) + "-help.png");
                }

                window.ShowTool("Plots");
            }

            // Settings: the AI agent section, as the Agent pane's button opens it.
            var settingsWindow = window.OpenSettings(Views.SettingsWindow.Agent);
            Check("settings window", settingsWindow.IsVisible && settingsWindow.Section == Views.SettingsWindow.Agent && settingsWindow.Command.Length > 0, settingsWindow.Section);
            settingsWindow.Close();

            // The agent's own tools read and change the open file in the editor, saved or not, and see the console.
            await using (var studioTools = new Agents.StudioMcpServer(window))
            {
                await window.NewScriptAsync("price = 2\n", force: true);
                async Task<System.Text.Json.Nodes.JsonNode?> Call(string tool, System.Text.Json.Nodes.JsonObject arguments)
                    => (await studioTools.AnswerAsync(new System.Text.Json.Nodes.JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = 1,
                        ["method"] = "tools/call",
                        ["params"] = new System.Text.Json.Nodes.JsonObject { ["name"] = tool, ["arguments"] = arguments },
                    }))?["result"];
                string read = (await Call("studio_read_file", []))?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
                await Call("studio_edit_file", new System.Text.Json.Nodes.JsonObject { ["old_text"] = "price = 2", ["new_text"] = "price = 3" });
                string state = (await Call("studio_state", []))?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
                Check("agent tools see the unsaved file and the console", read.Contains("never saved", StringComparison.Ordinal) && window.Editor.Text == "price = 3\n" && state.Contains("> agent_answer = 6 * 7", StringComparison.Ordinal), window.Editor.Text.Trim());

                // AI completion: a suggestion shows after the cursor and Tab puts it in.
                await window.NewScriptAsync("total = ", force: true);
                window.Editor.CaretOffset = window.Editor.Document.TextLength;
                window.InlineCompletion.Show("1 + 1", window.Editor.CaretOffset);
                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } ghostShot)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                    SaveScreenshot(window, Path.ChangeExtension(ghostShot, null) + "-suggestion.png");
                    var completionSettings = window.OpenSettings(Views.SettingsWindow.Completion);
                    await Task.Delay(300);
                    SaveScreenshot(completionSettings, Path.ChangeExtension(ghostShot, null) + "-completion-settings.png");
                    completionSettings.Close();
                }

                window.Editor.TextArea.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Tab });
                Check("AI suggestion accepted with Tab", window.Editor.Text == "total = 1 + 1" && window.InlineCompletion.Suggestion is null, window.Editor.Text);
            }

            // The Claude API source, against a stand-in server on this computer: the request and the reply go through
            // Studio's HTTP client as they would to the real API, so a Native AOT build shows that the JSON works in it.
            var (claudeSuggestion, claudeRequest) = await ClaudeRoundTripAsync();
            var sentToClaude = claudeRequest.Length > 0 ? System.Text.Json.Nodes.JsonNode.Parse(claudeRequest) : null;
            Check("Claude completion request", claudeSuggestion == "sum(b)" && sentToClaude?["model"]?.GetValue<string>() == "claude-opus-5-5" && (sentToClaude["messages"]?[0]?["content"]?.GetValue<string>() ?? "").Contains("<CURSOR>", StringComparison.Ordinal), claudeSuggestion);

            // Several files stay open in tabs, each with its own text and unsaved changes; Markdown has a preview,
            // other text files (CSV) open as text, and files that are not text are refused.
            {
                string first = Path.Combine(folder, "first.snw");
                string second = Path.Combine(folder, "second.snw");
                string notes = Path.Combine(folder, "notes.md");
                string data = Path.Combine(folder, "data.csv");
                string picture = Path.Combine(folder, "picture.png");
                await File.WriteAllTextAsync(first, "x = 1\n");
                await File.WriteAllTextAsync(second, "y = 2\n");
                await File.WriteAllTextAsync(notes, "# Notes\n\nSee [the data](data.csv).\n\n```sinew\n1 + 1\n```\n");
                await File.WriteAllTextAsync(data, "region,amount\nnorth,12\n");
                await File.WriteAllBytesAsync(picture, [0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0]);

                await window.OpenFileAsync(first);
                await window.OpenFileAsync(second);
                OpenFile? firstTab = window.OpenFiles.FirstOrDefault(f => f.Path == first);
                OpenFile? secondTab = window.OpenFiles.FirstOrDefault(f => f.Path == second);
                window.Editor.Document.Insert(0, "# edited\n");
                if (firstTab is not null)
                {
                    await window.ActivateAsync(firstTab);
                }

                string firstText = window.Editor.Text;
                if (secondTab is not null)
                {
                    await window.ActivateAsync(secondTab);
                }

                string secondText = window.Editor.Text;
                Check("several files open in tabs", firstTab is not null && secondTab is not null && firstText == "x = 1\n" && secondText == "# edited\ny = 2\n" && window.Title?.Contains('•', StringComparison.Ordinal) == true,
                    $"{window.OpenFiles.Count} tabs: {firstText.Trim()} | {secondText.Replace('\n', ' ').Trim()}");

                await window.OpenFileAsync(notes);
                bool previewShown = window.ActiveFile.Kind == FileKind.Markdown && window.MarkdownPreview.BlockCount >= 3;
                window.Editor.Document.Insert(window.Editor.Document.TextLength, "\nMore text.\n");
                await WaitUntilAsync(() => window.MarkdownPreview.BlockCount >= 4);
                Check("Markdown preview", previewShown && window.MarkdownPreview.BlockCount >= 4, $"{window.MarkdownPreview.BlockCount} blocks");
                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } markdownShot)
                {
                    await Task.Delay(300);
                    SaveScreenshot(window, Path.ChangeExtension(markdownShot, null) + "-markdown.png");
                }

                await window.OpenFileAsync(data);
                Check("CSV opens as text", window.ActiveFile.Kind == FileKind.Text && window.Editor.Text == "region,amount\nnorth,12\n", window.Editor.Text.Replace('\n', ' '));
                int tabs = window.OpenFiles.Count;
                string binary = Path.Combine(folder, "data.bin");
                await File.WriteAllBytesAsync(binary, [1, 0, 2, 0]);
                await window.OpenFileAsync(binary);
                Check("files that are not text are refused", window.OpenFiles.Count == tabs && window.ActiveFile.Path == data);
                await window.OpenFileAsync(picture);
                Check("a broken picture says so", window.Previews is [{ Problem: not null }], window.Previews.FirstOrDefault()?.Problem ?? "no problem");
                await CheckPreviewsAsync(window, folder, Check);
                await window.ActivateAsync(window.OpenFiles.First(f => f.Path == data));

                if (secondTab is not null)
                {
                    window.CloseTab(secondTab);
                    await WaitUntilAsync(() => Views.Dialogs.Pending is not null);
                    bool closePrompt = Views.Dialogs.Pending is not null;
                    Views.Dialogs.Pending?.Close("Don't save");
                    await WaitUntilAsync(() => !window.OpenFiles.Contains(secondTab));
                    Check("closing a changed tab asks first", closePrompt && !window.OpenFiles.Contains(secondTab) && File.ReadAllText(second) == "y = 2\n", $"{window.OpenFiles.Count} tabs");
                }
            }

            {
                // Menus must open with their items laid out, not as an empty sliver.
                window.ShowTool("Tasks");
                await Task.Delay(300);
                var flyout = window.TasksPane.ManageFlyout;
                window.TasksPane.ManageButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                var first = flyout.Items.OfType<Avalonia.Controls.MenuItem>().FirstOrDefault();
                await WaitUntilAsync(() => first is not null && first.Bounds.Width > 50);
                Check("the Manage menu opens with its items", flyout.IsOpen && first is not null && first.Bounds.Width > 50, $"{flyout.Items.Count} items, {first?.Bounds.Width} wide");
                flyout.Hide();

                var editorMenu = window.Editor.TextArea.ContextMenu!;
                window.Editor.TextArea.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs());
                await WaitUntilAsync(() => editorMenu.Bounds.Width > 50);
                Check("right-click menus open with their items", editorMenu.IsOpen && editorMenu.Bounds.Width > 50, $"{editorMenu.Items.Count} items, {editorMenu.Bounds.Width} wide");
                editorMenu.Close();
            }

            {
                // Comforts: find, go to line, line and column, zoom, save all.
                string comfortFile = Path.Combine(folder, "comfort.snw");
                File.WriteAllText(comfortFile, "a = 1\nb = 2\nfind_me = 3\n");
                await window.OpenFileAsync(comfortFile);
                window.Editor.Select(window.Editor.Text.IndexOf("find_me", StringComparison.Ordinal), "find_me".Length);
                window.OpenSearch(replace: false);
                bool found = window.Search is { IsClosed: false, SearchPattern: "find_me" };
                window.Search?.Close();
                await window.GoToLineAsync("2:3");
                await Task.Delay(100);
                bool moved = window.Editor.TextArea.Caret.Line == 2 && window.Editor.TextArea.Caret.Column == 3 && window.CaretPosition.Text?.StartsWith("Ln 2, Col 3", StringComparison.Ordinal) == true;
                double size = window.Editor.FontSize;
                window.Zoom(+1);
                bool zoomed = window.Editor.FontSize == size + 1;
                window.Zoom(0);
                window.Editor.Document.Insert(0, "# changed\n");
                bool unsaved = window.UnsavedFiles().Any(f => f.Path == comfortFile);
                bool savedAll = await window.SaveAllAsync([comfortFile]) && File.ReadAllText(comfortFile).StartsWith("# changed", StringComparison.Ordinal) && !window.UnsavedFiles().Any(f => f.Path == comfortFile);
                Check("find, go to line, zoom and save all", found && moved && zoomed && unsaved && savedAll,
                    $"found {found}, moved {moved} ({window.CaretPosition.Text}), zoomed {zoomed}, unsaved {unsaved}, saved {savedAll}");
            }

            // Clear all asks first; answering Remove all empties the session.
            var clearing = window.ClearEnvironmentAsync(confirm: true);
            await WaitUntilAsync(() => Views.Dialogs.Pending is not null);
            Views.Dialogs.Pending?.Close("Remove all");
            await clearing.WaitAsync(TimeSpan.FromSeconds(10));
            Check("environment: clear all", window.EnvironmentPane.Bindings.Count == 0, string.Join(", ", window.EnvironmentPane.Bindings.Select(b => b.Name)));

            // Relative file names are read from the folder of the file in front, and a project folder gives the
            // session its project: project_dir() returns it.
            {
                string project = Path.Combine(folder, "places");
                string scripts = Path.Combine(project, "scripts");
                Directory.CreateDirectory(scripts);
                await File.WriteAllTextAsync(Path.Combine(project, "sinew.toml"), "[project]\nname = \"places\"\n");
                await File.WriteAllTextAsync(Path.Combine(scripts, "nearby.csv"), "a\n1\n2\n3\n");
                string script = Path.Combine(scripts, "count.snw");
                await File.WriteAllTextAsync(script, "read csv \"nearby.csv\" | count\n");
                window.OpenFolder(project);
                await window.ProjectSwitch.WaitAsync(TimeSpan.FromSeconds(30));
                await window.OpenFileAsync(script);
                RunOutcome nearby = await window.RunAsync(window.Editor.Text);
                Check("relative paths read from the file's folder", nearby.Success && nearby.Display?.Trim() == "3", nearby.Error ?? nearby.Display ?? "");
                RunOutcome place = await window.RunAsync("project_dir()");
                Check("project_dir() is the open project", place.Success && place.Display?.Contains("places", StringComparison.Ordinal) == true && window.Session.ProjectDirectory == project,
                    place.Error ?? place.Display ?? "");

                // Right-click menus: the editor's fits the file in front; the Files pane's makes, renames and
                // deletes files, and open tabs follow.
                string[] Headers(IEnumerable<Avalonia.Controls.MenuItem?> items) => [.. items.OfType<Avalonia.Controls.MenuItem>().Where(i => i.IsEnabled).Select(i => i.Header as string ?? "")];
                string[] scriptMenu = Headers(window.EditorMenuItems());
                string made = await window.NewFileInAsync(project, "made.csv") ?? "";
                string[] csvMenu = Headers(window.EditorMenuItems());
                Check("editor menu fits the file", scriptMenu.Contains("Run line") && scriptMenu.Contains("Format the file") && scriptMenu.Contains("Paste") && !csvMenu.Contains("Run line") && csvMenu.Contains("Copy path"),
                    string.Join(", ", scriptMenu));
                string renamed = await window.RenameAsync(made, "renamed.csv") ?? "";
                bool followed = window.ActiveFile.Path == renamed && File.Exists(renamed) && !File.Exists(made);
                int filesBefore = window.OpenFiles.Count;
                bool deleted = await window.DeleteAsync(renamed, confirm: false);
                await WaitUntilAsync(() => window.OpenFiles.Count == filesBefore - 1);
                Check("files menu: new, rename, delete", made.Length > 0 && followed && deleted && !File.Exists(renamed) && window.OpenFiles.Count == filesBefore - 1 && window.FilesPane.MenuFor(script, folder: false).Items.Count > 5,
                    $"{Path.GetFileName(made)} → {Path.GetFileName(renamed)}, followed {followed}, deleted {deleted}, {window.OpenFiles.Count} of {filesBefore} tabs");
                // The agent's edits show in the editor as it makes them, with its own cursor: in the open file, and in
                // a file it writes that was not open, which opens in a tab.
                await window.OpenFileAsync(script);
                string before = window.Editor.Text;
                string? edited = window.SetEditorText(before + "# checked by the agent\n", "The agent");
                bool cursorShown = window.AgentEdits.IsShowing && window.AgentEdits.CursorOffset >= before.Length;
                string written = Path.Combine(scripts, "agent-notes.md");
                bool handled = await window.WriteForAgentAsync(written, "# Notes from the agent\n");
                Check("agent edits show live with its cursor", edited is null && cursorShown && handled && File.Exists(written) && window.ActiveFile.Path == written && window.AgentEdits.IsShowing,
                    $"cursor {window.AgentEdits.CursorOffset}, in front {Path.GetFileName(window.ActiveFile.Path)}");
                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } agentShot)
                {
                    await Task.Delay(400);
                    SaveScreenshot(window, Path.ChangeExtension(agentShot, null) + "-agent-edit.png");
                }

                int charts = window.PlotsPane.Count;
                window.PlotsPane.RemoveCurrent();
                Check("plots menu removes a chart", charts == 0 || window.PlotsPane.Count == charts - 1, $"{window.PlotsPane.Count} of {charts}");

                // Projects and solutions: a new solution, a project made in it (added to its members), taken out and
                // put back, all through sinew new and the solution's sinew.toml.
                if (SinewLocator.Find() is not null)
                {
                    string? shop = await window.NewSolutionAsync(folder, "shop");
                    string? sales = shop is null ? null : await window.NewProjectAsync(null, "sales");
                    var members = window.OpenProject?.Members ?? [];
                    bool entryOpen = sales is not null && window.ActiveFile.Path == Path.Combine(sales, "src", "main.snw");
                    bool memberOut = sales is not null && await window.SetMemberAsync(sales, member: false) && window.OpenProject?.Members.Count == 0;
                    bool memberBack = sales is not null && await window.SetMemberAsync(sales, member: true) && window.OpenProject?.Members.Count == 1;
                    Check("new solution and project, members kept", shop is not null && members is ["sales"] && entryOpen && memberOut && memberBack && window.TasksPane.Project?.IsSolution == true,
                        $"{shop} {sales} members: {string.Join(", ", members)}, entry open {entryOpen}, removed {memberOut}, added {memberBack}");

                    if (shop is not null && sales is not null)
                    {
                        // The solution's settings form lists its members.
                        var solutionForm = window.OpenProjectSettings();
                        Check("solution settings show the members", solutionForm?.Values is { IsSolution: true, Members: ["sales"] }, string.Join(", ", solutionForm?.Values.Members ?? []));
                        solutionForm?.Close();

                        // In the project: a task and a test added from Studio, and a setting changed in the form.
                        window.OpenFolder(sales);
                        await window.ProjectSwitch;
                        bool taskAdded = await window.AddTaskAsync("report", "run src/main.snw");
                        bool taskShown = window.TasksPane.Project?.Tasks.Any(t => t.Name == "report") == true;
                        int reportCode = taskShown ? await window.TasksPane.RunTaskAsync("report") : -1;
                        Check("adds a task and runs it", taskAdded && taskShown && reportCode == 0, $"added {taskAdded}, shown {taskShown}, exit {reportCode}");

                        string? test = await window.NewTestAsync("totals");
                        int newTestCode = test is null ? -1 : await window.TestsPane.RunAsync(test);
                        Check("makes a new test that passes", test is not null && window.ActiveFile.Path == test && newTestCode == 0, $"{test} exit {newTestCode}: {window.TestsPane.Summary}");

                        var form = window.OpenProjectSettings(Views.ProjectSettingsWindow.SettingsPage);
                        bool saved = false;
                        if (form is not null)
                        {
                            await Task.Delay(500);
                            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } formShot)
                            {
                                SaveScreenshot(form, Path.ChangeExtension(formShot, null) + "-project-settings.png");
                                form.ShowPage(Views.ProjectSettingsWindow.TasksPage);
                                await Task.Delay(300);
                                SaveScreenshot(form, Path.ChangeExtension(formShot, null) + "-project-tasks.png");
                            }

                            form.Values.Values[Projects.SettingField.All.Single(f => f.Table == "settings" && f.Key == "locale")] = "pl-PL";
                            form.Values.Tables[Projects.ProjectSettings.Tasks].RemoveAll(t => t.Key == "report");
                            saved = await form.SaveAsync(close: true);
                        }

                        string toml = File.ReadAllText(Path.Combine(sales, "sinew.toml"));
                        Check("project settings form saves sinew.toml", saved && toml.Contains("locale = \"pl-PL\"", StringComparison.Ordinal) && !toml.Contains("report", StringComparison.Ordinal) && window.TasksPane.Project?.Tasks.Count == 0,
                            toml.ReplaceLineEndings(" | "));

                        // Secrets: the page lists what secret() the code reads and where each value comes from. The
                        // keychain is left alone here; a value in .env shows as found.
                        File.WriteAllText(Path.Combine(sales, "src", "secrets.snw"), "token = secret(\"SMOKE_SECRET\")\n");
                        var secretsForm = window.OpenProjectSettings(Views.ProjectSettingsWindow.SecretsPage);
                        if (secretsForm is not null)
                        {
                            await secretsForm.SecretsLoaded;
                            if (secretsForm.Secrets is null)
                            {
                                Console.WriteLine("  (secrets page skipped: the sinew in use is too old for sinew secrets check --json)");
                            }
                            else
                            {
                                bool missing = secretsForm.Secrets.Secrets.Any(x => x.Name == "SMOKE_SECRET" && !x.IsSet);
                                File.WriteAllText(Path.Combine(sales, ".env"), "SMOKE_SECRET=from-dot-env\n");
                                secretsForm.ShowPage(Views.ProjectSettingsWindow.SecretsPage);
                                await secretsForm.SecretsLoaded;
                                var found = secretsForm.Secrets.Secrets.FirstOrDefault(x => x.Name == "SMOKE_SECRET");
                                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } secretsShot)
                                {
                                    await Task.Delay(300);
                                    SaveScreenshot(secretsForm, Path.ChangeExtension(secretsShot, null) + "-project-secrets.png");
                                }

                                Check("secrets page lists secret() and finds .env", missing && found is { Source: ".env" }, $"missing first {missing}, then {found?.Source ?? "none"}");
                            }

                            secretsForm.Close();
                        }

                        // Solution settings reach the member: the form shows the solution's values under the ones the
                        // project leaves empty, and the console follows the project of the file it runs from the editor.
                        {
                            var memberForm = window.OpenProjectSettings(Views.ProjectSettingsWindow.SettingsPage);
                            var timezone = Projects.SettingField.All.Single(f => f.Table == "settings" && f.Key == "timezone");
                            bool inherits = memberForm?.Values is { Solution.Name: "shop" } values && values.Inherited.GetValueOrDefault(timezone) == "UTC" && values.Values[timezone] == "";
                            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } inheritShot && memberForm is not null)
                            {
                                await Task.Delay(400);
                                SaveScreenshot(memberForm, Path.ChangeExtension(inheritShot, null) + "-inherited-settings.png");
                            }

                            memberForm?.Close();
                            Check("project settings show the solution's values", inherits, memberForm is null ? "no form" : string.Join(", ", memberForm.Values.Inherited.Select(p => $"{p.Key.Key}={p.Value}")));

                            File.WriteAllText(Path.Combine(shop, "sinew.toml"), File.ReadAllText(Path.Combine(shop, "sinew.toml")).Replace("timezone = \"UTC\"", "timezone = \"Asia/Tokyo\"", StringComparison.Ordinal));
                            window.OpenFolder(shop);
                            await window.ProjectSwitch.WaitAsync(TimeSpan.FromSeconds(30));
                            string zoneScript = Path.Combine(sales, "src", "zone.snw");
                            File.WriteAllText(zoneScript, "project_dir()\n");
                            await window.OpenFileAsync(zoneScript);
                            var zoneRun = await window.RunFromEditorAsync(window.Editor.Text);
                            string? label = window.ProjectButtonLabel;
                            Check("the console follows the member project of the file", zoneRun.Success && window.Session.ProjectDirectory == sales && window.Session.SolutionDirectory == shop && label == "shop › sales",
                                $"{zoneRun.Error ?? zoneRun.Display} session {window.Session.ProjectDirectory}, button '{label}'");

                            window.ProjectButtonClick();
                            var projectMenu = window.ProjectFlyout!;
                            var firstItem = projectMenu.Items.OfType<Avalonia.Controls.MenuItem>().FirstOrDefault();
                            await WaitUntilAsync(() => firstItem is not null && firstItem.Bounds.Width > 50);
                            bool memberItem = projectMenu.Items.OfType<Avalonia.Controls.MenuItem>().Any(i => i.Header as string == "Project sales" && i.Items.Count >= 3);
                            Check("the Project menu lists the solution's projects", projectMenu.IsOpen && memberItem && firstItem!.Bounds.Width > 50,
                                string.Join(", ", projectMenu.Items.OfType<Avalonia.Controls.MenuItem>().Select(i => i.Header)));
                            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } menuShot)
                            {
                                await Task.Delay(300);
                                SaveScreenshot(window, Path.ChangeExtension(menuShot, null) + "-project-menu.png");
                            }

                            projectMenu.Hide();
                            File.Delete(zoneScript);
                            window.OpenFolder(sales);
                            await window.ProjectSwitch.WaitAsync(TimeSpan.FromSeconds(30));
                        }

                        // Snapshots: a snapshot of a report, a replay on the kept data after the file changed, and a
                        // comparison of the report on today's data with the snapshot's.
                        File.WriteAllText(Path.Combine(sales, "data.csv"), "id,amount\n1,10\n2,20\n");
                        string reportFile = Path.Combine(sales, "src", "report.snw");
                        File.WriteAllText(reportFile, "rows = read csv \"data.csv\"\nprint(sum(rows.amount))\n");
                        await window.OpenFileAsync(reportFile);
                        var snapshots = window.SnapshotsPane;
                        await snapshots.RefreshAsync();
                        if (snapshots.Summary.Contains("cannot list snapshots", StringComparison.Ordinal))
                        {
                            Console.WriteLine("  (snapshots skipped: the sinew in use is too old for sinew snapshots)");
                        }
                        else
                        {
                            var taken = await snapshots.TakeAsync();
                            File.WriteAllText(Path.Combine(sales, "data.csv"), "id,amount\n1,10\n2,25\n3,5\n");
                            int replayCode = await snapshots.ReplayAsync(taken);
                            bool replayOld = snapshots.Output.Contains("30", StringComparison.Ordinal);
                            int changed = await snapshots.CompareAsync(taken);
                            bool compared = snapshots.LastComparison.Any(l => l is { Kind: '-', Text: "30" }) && snapshots.LastComparison.Any(l => l is { Kind: '+', Text: "40" });
                            Check("snapshot, replay and compare", taken is { Files: ["data.csv"] } && replayCode == 0 && replayOld && changed > 0 && compared,
                                $"taken {taken?.Name} ({taken?.Inputs}), replay {replayCode} '{snapshots.Output.ReplaceLineEndings(" | ")}', changed {changed}: {snapshots.Summary}");
                            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } snapShot)
                            {
                                window.ShowTool("Snapshots");
                                await Task.Delay(400);
                                SaveScreenshot(window, Path.ChangeExtension(snapShot, null) + "-snapshots.png");
                            }

                            snapshots.ConfirmRemove = _ => Task.FromResult(true);
                            bool snapshotRemoved = taken is not null && await snapshots.RemoveAsync(taken) && snapshots.Snapshots.Count == 0;
                            Check("deletes a snapshot", snapshotRemoved, snapshots.Summary);
                        }

                        // Databases: a SQLite database named in sinew.toml, its tables and columns, its rows in the
                        // console (the session learns the new database), a read sql line in the file, and the cache.
                        string shopDb = Path.Combine(sales, "shop.db").Replace('\\', '/');
                        var shopMade = await window.RunAsync($"read csv \"{Path.Combine(sales, "data.csv").Replace('\\', '/')}\" | write sql \"sqlite:{shopDb}\" \"orders\"");
                        File.AppendAllText(Path.Combine(sales, "sinew.toml"), "\n[databases]\nshop = \"shop.db\"\n");
                        var databases = window.DatabasesPane;
                        await databases.RefreshAsync();
                        if (databases.Summary.Contains("cannot list databases", StringComparison.Ordinal))
                        {
                            Console.WriteLine("  (databases skipped: the sinew in use is too old for sinew sql)");
                        }
                        else
                        {
                            var shopTables = await databases.TablesAsync("shop");
                            var orders = shopTables.FirstOrDefault(t => t.Name == "orders");
                            Check("databases pane lists tables and columns", shopMade.Success && databases.Databases is [{ Name: "shop", Kind: "sqlite" }] && orders?.Columns.Select(c => c.Name).SequenceEqual(["id", "amount"]) == true,
                                $"{shopMade.Error} {string.Join(", ", databases.Databases.Select(d => d.Name + " " + d.Kind))}; {string.Join(", ", shopTables.Select(t => t.Name))}: {databases.Summary}");
                            if (orders is not null)
                            {
                                string? rowsName = await databases.ShowRowsAsync("shop", orders);
                                var rowsView = rowsName is null ? null : await window.ViewTableAsync(rowsName);
                                bool rowsShown = rowsName == "orders" && rowsView?.RowCount == 3;
                                var cachedRun = await window.RunAsync("cached = read sql shop \"select * from orders\" cache 1 h");
                                await databases.RefreshAsync();
                                var cachedBefore = databases.CachedQueries;
                                // the console's engine is the BarPos.Sinew.Runtime package, which names the query only from 2026.12.20.16 on
                                bool cacheListed = cachedBefore is [{ Database: "shop", Rows: 3 } or { Database: "", Rows: -1 }];
                                await databases.ClearCacheAsync();
                                Check("shows a table's rows and the query cache", rowsShown && cachedRun.Success && cacheListed && databases.CachedQueries.Count == 0,
                                    $"rows {rowsShown} ({databases.Summary}), cached {cachedRun.Error} {cacheListed}: {string.Join("; ", cachedBefore.Select(q => $"{q.Database} {q.Rows} {q.Query}"))}");
                                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } dbShot)
                                {
                                    window.ShowTool("Databases");
                                    databases.Expand("shop");
                                    await Task.Delay(600);
                                    SaveScreenshot(window, Path.ChangeExtension(dbShot, null) + "-databases.png");
                                }
                            }
                        }

                        // Live: the file in front runs the way sinew watch does; a change to the file it watches
                        // redraws the pane (text and chart), Pause holds changes back and Stop ends the run.
                        string feed = Path.Combine(sales, "feed.csv");
                        File.WriteAllText(feed, "region,amount\nnorth,10\nsouth,5\n");
                        string liveFile = Path.Combine(sales, "src", "live.snw");
                        File.WriteAllText(liveFile, "watch \"../feed.csv\" as feed\nlive n = len(feed)\nprint(\"rows now: {n}\")\nshow feed as bars\n");
                        await window.OpenFileAsync(liveFile);
                        var livePane = window.LivePane;
                        bool liveStarted = await livePane.StartAsync();
                        bool liveFirst = liveStarted && livePane.Output.Contains("rows now: 2", StringComparison.Ordinal) && livePane.State?.Sources is [{ Name: "feed" }];
                        File.WriteAllText(feed, "region,amount\nnorth,10\nsouth,5\neast,7\n");
                        File.SetLastWriteTimeUtc(feed, DateTime.UtcNow.AddMinutes(1));
                        var liveWatch = System.Diagnostics.Stopwatch.StartNew();
                        while (!livePane.Output.Contains("rows now: 3", StringComparison.Ordinal) && liveWatch.Elapsed < TimeSpan.FromSeconds(10))
                        {
                            await Task.Delay(100);
                        }

                        bool liveRedrawn = livePane.Output.Contains("rows now: 3", StringComparison.Ordinal) && livePane.Header.Contains("feed changed", StringComparison.Ordinal);
                        Check("live pane runs a file and redraws when its data changes", liveFirst && liveRedrawn && livePane.PictureCount == 1,
                            $"started {liveStarted}, first {liveFirst}, redrawn {liveRedrawn}, charts {livePane.PictureCount}: {livePane.Header} | {livePane.Output.ReplaceLineEndings(" | ")}");
                        if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } liveShot)
                        {
                            window.ShowTool("Live");
                            await Task.Delay(500);
                            SaveScreenshot(window, Path.ChangeExtension(liveShot, null) + "-live.png");
                        }

                        livePane.TogglePause();
                        File.WriteAllText(feed, "region,amount\nnorth,10\n");
                        File.SetLastWriteTimeUtc(feed, DateTime.UtcNow.AddMinutes(2));
                        await Task.Delay(1800);
                        bool heldBack = livePane.Output.Contains("rows now: 3", StringComparison.Ordinal) && livePane.Header.Contains("paused", StringComparison.Ordinal);
                        livePane.TogglePause();
                        liveWatch.Restart();
                        while (!livePane.Output.Contains("rows now: 1", StringComparison.Ordinal) && liveWatch.Elapsed < TimeSpan.FromSeconds(10))
                        {
                            await Task.Delay(100);
                        }

                        bool resumed = livePane.Output.Contains("rows now: 1", StringComparison.Ordinal);
                        livePane.Stop();
                        Check("live pane pauses, resumes and stops", heldBack && resumed && livePane.Host is null && livePane.Header.Contains("stopped", StringComparison.Ordinal),
                            $"held {heldBack}, resumed {resumed}: {livePane.Header}");

                        // Packages: a registry on this computer with one package in two versions; search it, add the
                        // package, see that a newer version is there, upgrade to it, and remove it again.
                        var packagesPane = window.PackagesPane;
                        await packagesPane.RefreshAsync();
                        if (packagesPane.Summary.Contains("cannot list packages", StringComparison.Ordinal))
                        {
                            Console.WriteLine("  (packages skipped: the sinew in use is too old for sinew packages)");
                        }
                        else
                        {
                            string pkgRegistry = Path.Combine(Path.GetTempPath(), "studio-pkgRegistry-" + Guid.NewGuid().ToString("N"));
                            Directory.CreateDirectory(pkgRegistry);
                            string? previousRegistry = Environment.GetEnvironmentVariable("SINEW_REGISTRY");
                            Environment.SetEnvironmentVariable("SINEW_REGISTRY", pkgRegistry);
                            try
                            {
                                bool packed1 = await PackAsync(pkgRegistry, "smoke-tools", "1.0.0");
                                await packagesPane.SearchAsync("smoke");
                                bool found = packagesPane.Found is [{ Name: "smoke-tools", Latest: "1.0.0" }];
                                bool pkgAdded = await packagesPane.AddAsync("smoke-tools");
                                bool listed = packagesPane.Packages is [{ Name: "smoke-tools", Locked: "1.0.0" }];
                                Check("packages pane searches the registry and adds a package", packed1 && found && pkgAdded && listed,
                                    $"packed {packed1}, found {found}, added {pkgAdded}, listed {listed}: {packagesPane.Summary}");

                                bool packed2 = await PackAsync(pkgRegistry, "smoke-tools", "1.1.0");
                                await packagesPane.RefreshAsync();
                                bool seesUpgrade = packagesPane.Packages is [{ CanUpgrade: true, Newest: "1.1.0" }];
                                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } packagesShot)
                                {
                                    window.ShowTool("Packages");
                                    await Task.Delay(400);
                                    SaveScreenshot(window, Path.ChangeExtension(packagesShot, null) + "-packages.png");
                                }

                                bool upgraded = await packagesPane.UpgradeAsync([]) && packagesPane.Packages is [{ Locked: "1.1.0", CanUpgrade: false }];
                                bool pkgRemoved = await packagesPane.RemoveAsync("smoke-tools") && packagesPane.Packages.Count == 0;
                                Check("packages pane upgrades and removes a package", packed2 && seesUpgrade && upgraded && pkgRemoved,
                                    $"packed {packed2}, sees upgrade {seesUpgrade}, upgraded {upgraded}, removed {pkgRemoved}: {packagesPane.Summary}");
                            }
                            finally
                            {
                                Environment.SetEnvironmentVariable("SINEW_REGISTRY", previousRegistry);
                                try
                                {
                                    Directory.Delete(pkgRegistry, recursive: true);
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                {
                                    // A temporary folder.
                                }
                            }
                        }

                        // Git: a repository in the project folder, its new files, stage all, a commit through the
                        // system git, then a change to one file with its diff. Skipped where git is not installed.
                        var gitPane = window.GitPane;
                        string? gitFolder = window.ProjectFolder;
                        Projects.GitResult? gitInit = null;
                        try
                        {
                            if (gitFolder is not null)
                            {
                                gitInit = await Projects.GitRepo.InitAsync(gitFolder);
                            }
                        }
                        catch (FileNotFoundException)
                        {
                        }

                        if (gitInit is not { Success: true } || gitFolder is null)
                        {
                            Console.WriteLine("  (git skipped: git is not installed)");
                        }
                        else
                        {
                            await Projects.GitRepo.RunAsync(gitFolder, ["config", "user.name", "Studio Smoke"]);
                            await Projects.GitRepo.RunAsync(gitFolder, ["config", "user.email", "smoke@example.invalid"]);
                            await Projects.GitRepo.RunAsync(gitFolder, ["config", "commit.gpgsign", "false"]);
                            await gitPane.RefreshAsync();
                            int newFiles = gitPane.Status?.Changes.Count(c => c.Untracked) ?? 0;
                            bool stagedAll = await gitPane.StageAllAsync();
                            gitPane.CommitMessage = "First commit from the smoke test";
                            bool committed = await gitPane.CommitAsync();
                            Check("git pane lists new files and commits them", newFiles > 3 && stagedAll && committed && gitPane.Status is { Changes.Count: 0, NoCommits: false },
                                $"new {newFiles}, staged {stagedAll}, committed {committed}: {gitPane.Summary} | {gitPane.BranchLine}");

                            File.AppendAllText(liveFile, "print(\"one more line\")\n");
                            await gitPane.RefreshAsync();
                            var changedFile = gitPane.Status?.Changes.FirstOrDefault(c => c.Path.EndsWith("live.snw", StringComparison.Ordinal));
                            bool selected = changedFile is not null && gitPane.Select(changedFile.Path, staged: false);
                            await gitPane.ShowDiffAsync(gitPane.Selected);
                            bool diffShown = gitPane.DiffText.Contains("+print(\"one more line\")", StringComparison.Ordinal);
                            bool stagedOne = changedFile is not null && await gitPane.StageAsync(changedFile) && gitPane.Status?.Staged.Count() == 1;
                            Check("git pane shows a file's diff and stages it", selected && diffShown && stagedOne,
                                $"selected {selected}, diff {diffShown}, staged {stagedOne}: {gitPane.Summary} | {gitPane.DiffText.ReplaceLineEndings(" | ")}");
                            if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } gitShot)
                            {
                                window.ShowTool("Git");
                                gitPane.Select(changedFile!.Path, staged: true);
                                await gitPane.ShowDiffAsync(gitPane.Selected);
                                await Task.Delay(500);
                                SaveScreenshot(window, Path.ChangeExtension(gitShot, null) + "-git.png");
                            }
                        }
                    }
                }
            }

            // Updates: a newer release on a stand-in GitHub on this computer; Update downloads the installer and checks
            // it against SHA256SUMS. Nothing is installed: the installer is replaced.
            {
                byte[] installer = System.Text.Encoding.UTF8.GetBytes("pretend installer " + Guid.NewGuid());
                string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(installer));
                using var feed = new FileServer();
                string name = "sinew-studio-2099.1.2.3.abcdef0-win-x64.msi";
                feed.Files["/sums"] = System.Text.Encoding.UTF8.GetBytes($"{hash}  {name}\n");
                feed.Files["/" + name] = installer;
                string releases =
                    $$"""
                    [{"tag_name":"v2099.1.2.3.abcdef0","html_url":"https://github.com/BarPos/SinewStudio/releases/tag/v2099.1.2.3.abcdef0","draft":false,"prerelease":true,
                      "assets":[{"name":"{{name}}","browser_download_url":"{{feed.Url}}/{{name}}","size":{{installer.Length}}},{"name":"SHA256SUMS","browser_download_url":"{{feed.Url}}/sums","size":80}]},
                     {"tag_name":"v2000.1.1.1.aaaaaaa","html_url":"https://github.com/BarPos/SinewStudio/releases/tag/v2000.1.1.1.aaaaaaa","draft":false,"prerelease":false,"assets":[]}]
                    """;
                feed.Files["/releases"] = System.Text.Encoding.UTF8.GetBytes(releases);
                window.Updater = new Updates.Updater(Updates.Updater.MakeClient(), new Uri(feed.Url + "/releases"));
                window.UpdateInstallation = new Updates.Installation(Updates.InstallKind.WindowsInstaller, folder, "x64");
                string? installed = null;
                window.InstallerOverride = path => installed = path;
                var found = await window.CheckForUpdatesAsync(automatic: false, current: new Version(2026, 12, 1, 1));
                var popup = window.UpdatePopup;
                await Task.Delay(300);
                if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } updateShot && popup is not null)
                {
                    SaveScreenshot(popup, Path.ChangeExtension(updateShot, null) + "-update.png");
                }

                if (popup is not null)
                {
                    await popup.UpdateAsync();
                }

                bool checkedFile = installed is not null && File.Exists(installed) && (await File.ReadAllBytesAsync(installed)).SequenceEqual(installer);
                popup?.Close();
                Check("update popup downloads and checks the new version",
                    found?.Number == "2099.1.2.3" && popup is not null && checkedFile,
                    $"found {found?.Number ?? "nothing"}, popup {popup is not null}, downloaded {installed ?? "nothing"}, {popup?.Status}");
                window.Updater = Updates.Updater.Default;
                window.InstallerOverride = null;
                window.UpdateInstallation = Updates.Installation.Current;
            }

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
                // Git writes its objects read-only, and Windows refuses to delete read-only files.
                foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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

    private static async Task<(string Suggestion, string Request)> ClaudeRoundTripAsync()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        string request = "";
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            int length = 0;
            while (await reader.ReadLineAsync() is { Length: > 0 } header)
            {
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    length = int.Parse(header[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            var buffer = new char[length];
            int read = 0;
            while (read < length && await reader.ReadAsync(buffer.AsMemory(read)) is > 0 and var n)
            {
                read += n;
            }

            request = new string(buffer, 0, read);
            const string answer = """{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"text","text":"sum(b)"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":3}}""";
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {System.Text.Encoding.UTF8.GetByteCount(answer)}\r\nConnection: close\r\n\r\n{answer}");
            await stream.WriteAsync(bytes);
        });

        try
        {
            var provider = new Completion.ClaudeCompletionProvider("test-key", Completion.CompletionSettings.DefaultClaudeModel, $"http://127.0.0.1:{port}");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string suggestion = await provider.CompleteAsync(new Completion.CompletionRequest("a.snw", "total = sales | summarize total = ", "", ""), cancel.Token);
            await serving.WaitAsync(TimeSpan.FromSeconds(5));
            return (suggestion, request);
        }
        catch (Exception ex)
        {
            return ("failed: " + ex.GetType().Name + ": " + ex.Message, request);
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// Packs a small package <paramref name="name"/> <paramref name="version"/> with sinew pack into the registry
    /// folder <paramref name="registry"/>, with its archive in the registry's archives folder.
    /// </summary>
    private static async Task<bool> PackAsync(string registry, string name, string version)
    {
        string folder = Path.Combine(registry, "src", name + "-" + version);
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        await File.WriteAllTextAsync(Path.Combine(folder, "sinew.toml"), $"[package]\nname = \"{name}\"\nversion = \"{version}\"\ndescription = \"Smoke test helpers\"\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "lib.snw"), "fn twice(x) = x * 2\n");
        string archives = Path.Combine(registry, "archives");
        Directory.CreateDirectory(archives);
        string url = Path.Combine(archives, "{name}-{version}.zip");
        var output = new List<string>();
        int code = await Projects.SinewRunner.RunAsync(["pack", "--url", url, "--registry", registry], folder, line => { lock (output) { output.Add(line); } }, CancellationToken.None);
        string? archive = output.Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("archive ", StringComparison.Ordinal))?["archive ".Length..].Trim();
        if (code != 0 || archive is null)
        {
            Console.WriteLine("  sinew pack: " + string.Join(" | ", output));
            return false;
        }

        File.Copy(Path.Combine(folder, archive), Path.Combine(archives, $"{name}-{version}.zip"), overwrite: true);
        return true;
    }

    private static void SaveScreenshot(Avalonia.Controls.Window window, string path)
    {
        var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
        using var bitmap = new RenderTargetBitmap(size);
        bitmap.Render(window);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }

    /// <summary>Checks a condition every 50 ms, letting the UI thread run, until it holds or 5 seconds pass.</summary>
    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > TimeSpan.FromSeconds(5))
            {
                return false;
            }

            await Task.Delay(50);
        }

        return true;
    }

    /// <summary>PDFs and pictures open as pages in tabs and follow the file; what a run saved is offered in the console.</summary>
    private static async Task CheckPreviewsAsync(MainWindow window, string folder, Action<string, bool, string> check)
    {
        string pdf = Path.Combine(folder, "report.pdf");
        await File.WriteAllBytesAsync(pdf, Previews.SamplePdf.Make("Page one", "Page two", "Page three", "Page four", "Page five", "Page six"));
        await window.OpenFileAsync(pdf);
        var preview = window.Previews.First(p => p.FilePath == pdf);
        bool drawn = await WaitUntilAsync(() => preview.DrawnPages > 0);
        check("PDF preview", drawn && preview.PageCount == 6 && preview.DrawnPages < 6, preview.Problem ?? $"{preview.PageCount} pages, {preview.DrawnPages} drawn, zoom {preview.Zoom:0.00}");
        preview.GoTo(4);
        bool moved = await WaitUntilAsync(() => preview.Page == 4);
        preview.Zoom = 1.5;
        bool zoomed = await WaitUntilAsync(() => preview.Page == 4 && preview.DrawnPages > 0);
        if (Environment.GetEnvironmentVariable("SINEW_STUDIO_SCREENSHOT") is { Length: > 0 } shot)
        {
            await Task.Delay(400);
            SaveScreenshot(window, Path.ChangeExtension(shot, null) + "-pdf.png");
        }

        check("PDF pages and zoom", moved && zoomed && Math.Abs(preview.Zoom - 1.5) < 0.01, $"page {preview.Page + 1}, zoom {preview.Zoom:0.00}");
        await File.WriteAllBytesAsync(pdf, Previews.SamplePdf.Make("Page one again", "Page two again"));
        bool followed = await WaitUntilAsync(() => preview.PageCount == 2 && preview.DrawnPages > 0);
        check("a preview follows its file", followed && window.Previews.Count(p => p.FilePath == pdf) == 1, $"{preview.PageCount} pages after the change, read {preview.Loads} times");

        // A chart saved by a run: offered in the console, shown as a drawing, and as text when asked.
        string script = $"t = read csv \"{Path.Combine(folder, "points.csv").Replace('\\', '/')}\"\nchart(t, x: a, y: b) + line() | save \"{Path.Combine(folder, "saved.svg").Replace('\\', '/')}\"";
        var run = await window.RunAsync(script);
        string? saved = window.ConsolePane.Saved.FirstOrDefault();
        if (saved is not null)
        {
            await window.OpenSavedAsync(saved);
        }

        var drawing = window.Previews.FirstOrDefault(p => p.FilePath == saved);
        bool shown = drawing is not null && await WaitUntilAsync(() => drawing.DrawnPages == 1);
        check("a saved chart opens from the console", shown, run.Error ?? drawing?.Problem ?? $"{window.ConsolePane.Saved.Count} saved");
        if (saved is not null)
        {
            await window.OpenFileAsync(saved, asText: true);
            check("an SVG opens as text when asked", window.Editor.Text.Contains("<svg", StringComparison.Ordinal), "");
        }

        check("third-party licences open", window.ShowLicences().Text.Contains("PDFium Authors", StringComparison.Ordinal), "");

        // Colours a run prints are drawn, and are not in the text.
        window.ConsolePane.WriteOutput("\u001b[1;48;2;200;230;200mcoloured\u001b[0m cell\n");
        check("console colours", window.ConsolePane.Transcript.EndsWith("coloured cell\n", StringComparison.Ordinal), "");
    }

    /// <summary>A tiny HTTP server on this computer that serves fixed files, for checks that must not reach the internet.</summary>
    private sealed class FileServer : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public FileServer()
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}";
            _ = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or System.Net.Sockets.SocketException or ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        var stream = client.GetStream();
                        var reader = new StreamReader(stream, System.Text.Encoding.ASCII);
                        string requestLine = await reader.ReadLineAsync() ?? "";
                        while (await reader.ReadLineAsync() is { Length: > 0 })
                        {
                        }

                        string path = requestLine.Split(' ') is [_, var p, ..] ? p : "/";
                        byte[] body = Files.TryGetValue(path, out var found) ? found : [];
                        string status = found is null ? "404 Not Found" : "200 OK";
                        byte[] head = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(head);
                        await stream.WriteAsync(body);
                    }
                });
            }
        }
    }
}
