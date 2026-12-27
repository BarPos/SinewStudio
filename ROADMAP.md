# Roadmap

Sinew Studio is built in phases. Each phase ends at a gate, a check that must pass before the next phase starts. The durations are rough estimates.

| Phase | What it delivers | Gate | Status |
| --- | --- | --- | --- |
| M0 Spike (about 2 weeks) | Avalonia 12, AvaloniaEdit with the Sinew grammar, Dock and the web view in one window; Native AOT build and smoke test on all six platforms in CI | The window opens and the smoke test passes on all six platforms | Gate passed ([#1](https://github.com/BarPos/SinewStudio/pull/1)); one hand check left |
| M1 Editor and console (4 to 6 weeks) | Errors, completion, hover and formatting from `sinew lsp`; run line or file; a richer console; Plots pane with history; cancelling a run | Run a line and see a chart in under a second | Done ([#3](https://github.com/BarPos/SinewStudio/pull/3), [#5](https://github.com/BarPos/SinewStudio/pull/5)) |
| M2 Data, reports and notebooks (about 5 weeks) | Environment pane, data grid over Arrow tables, Reports pane, Explain and Why, question dialogs, `.snwnb` notebooks | Preview build for testers | Done (pre-releases from [v2026.12.16.1](https://github.com/BarPos/SinewStudio/releases/tag/v2026.12.16.1.ae634b3) on) |
| M3 AI agents (about 3 weeks) | Agent panel over the Agent Client Protocol (Claude, Codex, Gemini and others, signed in with the user's own account); a Sinew MCP server, also as `sinew mcp` | Claude edits and runs a notebook | Built; gate waits for a hand check with a Claude plan |
| M4 Projects and release (about 4 weeks) | Project tree, tasks, test explorer, settings and keymaps, offline help; installers, auto-updater, release workflow | v1.0 on the GitHub release | Done ([v2026.12.19.6](https://github.com/BarPos/SinewStudio/releases/tag/v2026.12.19.6.b9e7a93)) |
| M5 Version 1.1 (4 to 6 weeks) | Packages, secrets in the OS keychain, Live pane, snapshots and replay, SQL browser, Git, rename and find references | v1.1 | In progress |
| M6 Version 2 (6 weeks or more) | Debugger over the Debug Adapter Protocol; inline AI completions | v2.0 | Not started |

## Decisions

- Studio lives in this repository and bundles the matching `sinew` release.
- Releases are not code-signed for now. Windows shows a SmartScreen warning on first run, and macOS needs the quarantine flag removed; the release notes will say how.
- The VS Code extension in BarPos/Sinew stays. Both editors get language features from `sinew lsp`.
- Every build carries the `sinew` program of the same release next to `sinew-studio` (from M1 on). `SinewRelease` in `Directory.Build.props` sets both it and the engine package.
- On Linux, reports show in the pane through WPE WebKit when it is installed. WebKitGTK cannot be embedded, so without WPE reports open in their own window.
- Studio holds no AI model key. Agents sign in by themselves, so their use counts against the user's own plan.

## M5 checklist

- [x] Rename, find references and go to definition (engine: `sinew lsp`, BarPos/Sinew#37)
- [x] Secrets: project settings (Secrets page, or Project: Secrets… in the palette and the Manage menu) list the secrets the code reads for an `--env` and where each value comes from; Store and Remove keep values in the OS keychain through `sinew secrets` (engine: BarPos/Sinew#38)
- [x] Snapshots: a Snapshots pane lists `.sinew/snapshots` (newest first, with the files and queries each kept), takes a snapshot of the file in front, replays one, compares the file on today's data with a snapshot's, and deletes one (engine: `sinew snapshots`, BarPos/Sinew#39)
- [x] SQL browser: the Databases pane lists the databases under [databases] with their kind and missing secrets, the tables and columns of each, opens a table's first rows in a data view (read sql in the console), inserts a read sql line, and lists and clears the query cache (engine: `sinew sql`, BarPos/Sinew#40)
- [x] Live pane: Go live runs the file in front as `sinew watch` does (engine: `SinewEngine.RunLive`), lists the watched sources and when each last changed, redraws text and charts on a change, shows errors in place, and pauses, resumes, refreshes and stops
- [x] Git: the Git pane lists changed files (staged and not), shows a file's diff, stages and unstages, and commits through the system git, so commit signing works as configured; git init for a new repository
- [x] Packages: the Packages pane lists the project's packages with the version sinew.lock pins and the newest its range allows (`sinew packages`), searches the registry (`sinew search`), adds by name or owner/repo for GitHub, removes, upgrades and installs, and asks before a plugin is installed
- [ ] Gate: v1.1 on the GitHub release

## Plugins checklist

What Studio does with the charts, tables and documents plugins (Sinew 2026.12.22.19 on).

- [x] Previews for PDFs and pictures in tabs that follow the file
- [x] Styled tables with their colours in the console and in notebooks
- [x] The files a run saved, one click from the console
- [x] Notebooks rendered to PDF and Word through the documents plugin
- [x] A new package is usable after a new session that Studio offers, and its README is in Help
- [x] `show` of a styled table or a report puts its page in Reports, and a picture a plugin draws goes to Plots (engine: `SinewOptions.Shown`, BarPos/Sinew#53)
- [x] Completion and hover for the functions of a package, and completion of package names after `use` (engine: `sinew lsp`, BarPos/Sinew#53 and BarPos/Sinew#57)

## M4 checklist

- [x] Files pane and Open folder; Settings window
- [x] Installers: a disk image per Mac (`Sinew Studio.app`, macOS 14 or later) and an MSI per Windows architecture (Program Files, Start menu, `.snw` and `.snwnb` file types, upgrades in place), in every release; CI installs from each, runs the smoke test from the installed app and uninstalls the MSI
- [x] App icon on every platform; started from Finder or the Start menu, Studio works in the home folder and (on macOS) finds `npx` on the login shell's `PATH`
- [x] Auto-updater: a popup when a new version is out, with Update, Ignore (skip that version) and Disable automatic checks; Settings (Updates) and Help: Check for updates; the download is checked against the release's `SHA256SUMS`; the MSI or the Mac app is replaced and Studio starts again; a zip install opens the release page
- [x] Project tree and tasks from `sinew.toml`: the Files pane, and a Tasks pane that runs the project, `sinew check` and each task, with Stop
- [x] Test explorer for `sinew test`: run all or one, pass or fail per test with the reason, update a golden file
- [x] Keymaps: Studio's own, RStudio's or VS Code's keys, and your own for any command, in Settings (Keyboard); comment lines, insert a pipe, clear the console and focus the editor got commands
- [x] Offline help: the Help pane shows the Sinew reference that the bundled `sinew` carries (no network), with search, links between pages, Copy and Run on examples, and F1 on a word opens its section
- [x] Gate: v1.0 on the GitHub release ([v2026.12.19.6.b9e7a93](https://github.com/BarPos/SinewStudio/releases/tag/v2026.12.19.6.b9e7a93))

## M3 checklist

- [x] Agent pane: a chat with an agent over the Agent Client Protocol (version 1), with its replies, thoughts and tool calls as they stream in, Stop, and the agent's permission questions answered in the pane
- [x] Claude by default, through the `claude-agent-acp` adapter (`npx`), with the user's own Claude sign-in; any other ACP agent by its command, set in Settings (AI agent), where the pane sends you when no agent is set up or it fails to start
- [x] The agent reads and edits the open file through Studio: its edits land in the editor, unsaved, after it asks
- [x] Every agent session also gets the Sinew MCP server (`sinew mcp`, BarPos/Sinew#34), for the language reference and a scratch session
- [x] Smoke test drives the pane against a scripted agent built into `sinew-studio` (`--fake-agent`) on every platform
- [ ] Gate: Claude edits and runs a notebook (checked by hand with a Claude plan)
- [x] The agent's changes to files on disk (Claude edits files itself) appear in the editor as it makes them; the agent may only touch the project folder, or the open file when no folder is open
- [x] The agent gets the open file as the person sees it with each message (unsaved changes, or a file never saved), reads and changes it in the editor with `studio_read_file`, `studio_edit_file` and `studio_write_file`, and sees the console, the file's problems, the project and the chart on show with `studio_state`
- [x] AI completion in the editor (planned for M6, brought forward): a grey suggestion after the cursor, Tab to accept; from the Claude API with the person's key, an OpenAI-compatible server, or the person's Claude plan through the agent, chosen in Settings
- [x] The agent runs code in Studio's own console session (`studio_run`, `studio_check`, `studio_names`, `studio_table`), through an MCP server inside Studio that agents reach with `sinew-studio --mcp-bridge` on a loopback port with a secret token; its results show in the console, Plots and Environment panes

## M2 checklist

- [x] Environment pane: every binding with its type, unit and a one-line preview (engine support in BarPos/Sinew#32)
- [x] Data viewer: a table's rows in a grid, with column types, opened from the Environment pane
- [x] Reports pane fed by reports; a report brings the pane to the front
- [x] Explain (Environment pane) and Why this row (data viewer)
- [x] Question dialogs for `ask`, `confirm` and `choose`; cancelling one stops the run
- [x] `.snwnb` notebooks: text and code cells, run a cell (Shift+Enter) or all, outputs under each cell, Render to HTML (engine support in BarPos/Sinew#33)
- [x] Notebook cells get errors as you type from `sinew lsp`: the whole notebook goes to the server, which checks its code cells as one program, and each problem is underlined in its cell and listed under it
- [x] Gate: a preview build for testers (pre-releases on GitHub)
- [x] Environment pane as in RStudio: values grouped as Data, Values and Functions; filter by name; open any value (a table in the data viewer, a chart in Plots, anything else as text in a tab); remove the selected values (Delete) or all of them (Clear all, after asking); Import… reads a CSV, Excel, JSON, Parquet or Arrow file into a table by running its `read` line in the console (engine support in BarPos/Sinew, `Remove`, `ClearBindings` and `GetText`)
- [x] Charts from `show` lines go to Plots (and under notebook cells), not only a run's last value
- [x] Themes (Light, Paper, Dark, Midnight, Plum, Ember, High contrast, or following the system), chosen in Settings
- [x] Command palette (Ctrl+Shift+P) and Go to file (Ctrl+P); on macOS the commands are also in the menu bar

## M1 checklist

- [x] Language features from `sinew lsp`: errors and warnings underlined as you type, completion (as you type and Ctrl+Space), hover, Format (Shift+Alt+F)
- [x] Open, Save and Save as (Ctrl+O, Ctrl+S, Ctrl+Shift+S); Save formats the file first
- [x] Status bar with the number of errors and warnings
- [x] The matching `sinew` bundled in every published build, checked against the release's SHA256SUMS
- [x] Plots history: back and forward through the last 50 charts, Save PNG
- [x] Linux reports: WPE in the pane, else a separate window
- [x] Smoke test checks the language server, format on save and errors as you type
- [x] Cancelling a run with Esc or the Stop button (engine support in BarPos/Sinew#31)
- [x] Console output shown while a run is going
- [x] Gate: run a line and see a chart in under a second. The smoke test times it on every platform. Repeat runs take 35 to 165 ms everywhere; a first run takes under a second everywhere except the Intel Mac CI runner (1.8 s)

## M0 checklist

- [x] Solution, CI and repository rules
- [x] Window with Dock panes: Project, editor, Console, Environment, Plots, Reports
- [x] Editor with the Sinew TextMate grammar
- [x] Console session on the Sinew engine; Ctrl+Enter and Ctrl+Shift+Enter
- [x] Charts in Plots; HTML in Reports through the system web view
- [x] `--smoke-test` with a screenshot, run in CI on all six platforms with Native AOT
- [x] Smoke test green on all six platforms with Native AOT ([#1](https://github.com/BarPos/SinewStudio/pull/1))
- [x] The smoke test brings the Reports pane to the front, so it reports whether each platform's web view starts
- [ ] The Claude ACP adapter picks up a Claude plan sign-in (checked by hand)

### Findings

- Native AOT works for the whole UI stack. The only trim warnings come from Dock's `ItemsSource` generator, which Studio does not use.
- The program is about 48 MB on Linux x64 before compression, plus 14 MB of native libraries (Skia, HarfBuzz, Oniguruma).
- On Linux with WebKitGTK the web view reports `SupportedScenarios = NativeDialog`: it can open in its own window but not inside a pane. Embedding needs WPE WebKit. Decided for M1: WPE in the pane when installed, else a separate window.
