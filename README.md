# Sinew Studio

Sinew Studio is a desktop IDE for [Sinew](https://github.com/BarPos/Sinew), the data language. It sits between RStudio and Visual Studio: an editor, a live console and panes for tables, charts and reports in one window, with projects, tests and packages around them.

It runs on the six platforms Sinew ships for: Windows x64 and Arm64, macOS on Apple silicon and Intel, and Linux x64 and Arm64. Each is one native program built with .NET 10 Native AOT.

> **Status:** before v1.0. M0 (the spike), M1 (editor and console) and M2 (data, reports and notebooks) are done, M3 (AI agents) is built, and M4 (projects and the v1.0 release) is under way. See [ROADMAP.md](ROADMAP.md) for what comes next.

## Install

Download Studio from the [releases](https://github.com/BarPos/SinewStudio/releases): an MSI for Windows (x64 or Arm64), a disk image for macOS 14 or later (Apple silicon or Intel), or a zip for any of the six platforms. Each carries the matching `sinew`. Studio is not code-signed yet, so Windows SmartScreen and macOS ask once before the first start; [packaging/release-notes.md](packaging/release-notes.md) says what to choose.

## What works now

- An editor with Sinew syntax colours, from the same TextMate grammar as the VS Code extension.
- Errors and warnings underlined as you type, completion, hover and Format (**Shift+Alt+F**), from `sinew lsp`, the language server the VS Code extension uses. The status bar counts the problems. When the cursor rests on a name the file binds, every place of it is marked (where it is bound more strongly). **F2** renames it everywhere in the file as one undo step, **F12** goes to where it is bound and **Shift+F12** lists every place to jump to; these need a sinew with rename support (sinew lsp from PR #37 on).
- Secrets: the Secrets page of the project settings (also **Project: Secrets…** in the palette and the Tasks pane's Manage menu) lists every `secret("NAME")` the code reads, for an `--env` if you give one, and says whether its value comes from an environment variable, a `.env` file or the OS keychain, or is missing. **Store…** asks for the value without showing it and keeps it in the keychain (macOS Keychain, Windows Credential Manager or the Secret Service on Linux) through `sinew secrets set`; **Remove** takes it out. Studio never keeps a value itself.
- Snapshots: the Snapshots pane (next to Tests) lists the snapshots of the project, newest first, with the time, the script and the files and queries each kept. **Snapshot** runs the file in front and keeps a copy of everything it reads (`sinew run --snapshot`); **Replay** runs a snapshot again on exactly that data; **Compare** runs the file in front on today's data and on the snapshot's and shows the lines of output that changed (- then, + now), which is how you check what new data or a fix changed. A snapshot can be deleted from its right-click menu. It needs Sinew 2026.12.20.15 or newer, which Studio bundles.
- Databases: the Databases pane lists the databases the project names under `[databases]` in sinew.toml, with their kind and any secret that is not set. Open one to see its tables and views and their columns (PostgreSQL and SQLite). Double-click a table to read its first 1,000 rows into the console under the table's name and open them in a data view; its right-click menu also puts a `read sql` line into the file in front. Under the tree, the pane lists the queries `read sql … cache` keeps, and **Clear cache** deletes them. When a database is added to sinew.toml, the console starts a fresh session the first time it is used. It needs a sinew with `sinew sql` (BarPos/Sinew#40 on).
- Live: **Go live** in the Live pane (next to Plots) runs the saved file in front the way `sinew watch` does, in an engine of its own. The pane lists what the file watches (`watch "data/*.csv" as data`) and when each source last changed, and shows the output, charts included. When a watched file or query changes, the `live` bindings that use it are worked out again and the pane redraws; a line that fails shows its error in place and the rest keeps going. **Pause** holds changes back until **Resume**, **↻** reads every source now, and **Stop** ends the run and keeps the last output.
- Git: the Git pane (next to Files) shows the branch, how many commits are waiting to be pushed or pulled, and whether git signs commits. It lists the changed files under **Staged** and **Changes**; select one to see its diff, double-click it (or press Enter) to stage or unstage it, or use **Stage all**. Write a message and press **Commit** (Ctrl+Enter). Studio runs the git installed on the computer, so your name, hooks and commit signing (`commit.gpgsign`, with GPG, SSH or 1Password) apply as they do in a terminal. In a folder that is not a repository yet, **Create a repository** runs `git init`.
- Packages: the Packages pane lists the packages the project uses, with the version `sinew.lock` pins and the newer one its range allows (marked **upgrade**). Type in the box to search the registry, then double-click a package (or press **Add**) to add it; type `owner/repo` and press **Add** for a package from GitHub. Right-click a package to upgrade or remove it, or to insert its `use` line. **Upgrade all** and **Install** run `sinew upgrade` and `sinew install`. A plugin runs its own program on your computer, so Studio asks before it installs one.
- **Ctrl+N** starts a new file, **Ctrl+O** opens files, **Ctrl+S** saves the one in front (Sinew scripts are formatted), **Ctrl+Shift+S** saves it under another name.
- Every file opens in a tab of its own, next to the others, and keeps its text, cursor, undo history and unsaved changes while you work in another tab. Closing a tab with unsaved changes asks whether to save first. Opening a file that is already open goes to its tab.
- Any text file opens: CSV, JSON, TOML, YAML, SQL and others, highlighted when a grammar fits. Markdown (`.md`) shows a live preview beside the editor, as VS Code does; its links open other files and its `sinew` code blocks have a Run button. Only Sinew scripts and notebooks run.
- PDFs and pictures (PNG, JPEG, GIF, WebP, BMP and SVG) open as pages in a tab, with zoom, fit to width, page buttons and play and pause for an animated GIF. The tab follows the file: save the report again and it shows the new one on the page you were on. An SVG also opens as text (its right-click menu, or **Open as text** in the preview). Word, Excel and other office files open in their own program, and HTML files can be shown in Reports from the right-click menu.
- The charts, tables and documents plugins: plugin marks are drawn in Plots like any chart, styled tables print in the console and in notebooks with their colours and bold text, `show` puts the page of a styled table or a report in Reports (the last one when a run shows several), a picture a plugin draws goes to Plots, typing a package name and a dot offers its functions, and a report saved as PDF opens in a preview. When a run saves files, the console lists them under the output as buttons that open each where it is best seen. After a package is added, upgraded or removed, Studio offers a new console session so its functions can be used at once, and the README of every installed package is a page in Help.
- Right-click menus: in the editor (run the line or the file, cut, copy, paste, comment, pipe, format, AI suggestion, look up in the reference, copy the path, show it in Finder or Explorer), in the Files pane (open, run, import a data file, new file, new folder, rename, delete, copy the path or the relative path, show in Finder or Explorer, refresh), on tabs (close, close others, close all, float), in the console (copy, copy everything, clear), in Plots (previous, next, save, remove), on notebook cells (run, add above or below, move, delete), and on tests and tasks. The menus show each command's shortcut as your keymap sets it.
- Projects and solutions: **Manage** in the Tasks pane (and Project in the command palette) makes a new project or solution with `sinew new`, adds a project to the open solution or takes it out (its `members` in sinew.toml; the files stay), adds, removes or installs packages with `sinew add`, `sinew remove` and `sinew install`, and opens the project or solution settings. A new project made in an open solution joins it.
- Project and solution settings: a form over `sinew.toml` (Manage, Project settings) with the name, version and entry, the settings (locale, decimal mark, time zone, charts, rounding, currency, rules, paths), the tasks, packages and databases, and a solution's members. Saving changes only the keys you changed, so the file's comments and order stay; **Edit sinew.toml as text** opens the file itself. The Tasks pane lists a solution's projects with Open, and a right click on a project folder in the Files pane offers the same.
- Relative file names in a run (`read csv "sales.csv"`) are read from the folder of the file in front, for the console too; with an untitled file, from the project folder. Opening a project folder moves the console session to that project, so `project_dir()` and `solution_dir()` return its folders and its settings, secrets and packages apply; another project starts a fresh session, as RStudio does.
- **Folder** (**Ctrl+Shift+O**) opens a folder as the project. The Files pane lists it; a double click opens any text file. When a file changes on disk, the editor shows the change at once (Ctrl+Z undoes it); with unsaved changes it asks first.
- The Tasks pane shows the project from its `sinew.toml`: **Run the project** (`sinew run`), **Check** (`sinew check`) and a **Run** button for every task in `[tasks]`, with the output underneath and **Stop**. **+ Add a task** asks for a name and the commands and writes them to `[tasks]`; a right click on a task edits or removes it.
- The Tests pane lists the `.snw` and `.snwnb` files under `tests/` and runs them with `sinew test`: **Run all**, **Run** for the selected test, **Update** to write its golden `.out` file from what it prints now, and **New** to make a test in `tests/` with an example `expect`. Each test shows a tick or a cross; a failed one shows why underneath, and a double click opens it. **Run all tests** is also in the command palette.
- **Ctrl+P** (**Cmd+P**) jumps to any file in the project by typing part of its name; **Ctrl+Shift+P** opens the command palette with every command and its shortcut. On macOS the same commands are in the menu bar.
- Settings, Keyboard, picks a keymap (Studio's own, RStudio's or VS Code's) and gives any command your own key: click its key and press the new one. With the RStudio keymap, for example, **Ctrl+Shift+M** inserts a pipe, **Ctrl+Shift+C** comments lines out, **Ctrl+L** clears the console and **Ctrl+1** / **Ctrl+2** move between the editor and the console.
- The Help pane (next to Plots and Reports) has the whole Sinew reference, read from the bundled `sinew`, so it works offline. Search it, follow its links, copy or run any example, or press **F1** on a word in the editor to open its section.
- **Settings** (**Ctrl+,**) chooses the theme (Light, Paper, Dark, Midnight, Plum, Ember, High contrast, or following the system), the AI agent and AI completion.
- A console session that keeps its bindings between runs, like the Sinew REPL.
- **Ctrl+Enter** (**Cmd+Enter** on macOS) runs the line or the selection; **Ctrl+Shift+Enter** runs the whole file.
- What a run prints shows in the console as it happens. **Esc** or **Stop** stops a long run before its next statement; bindings made before that stay.
- Notebooks (`.snwnb`): Markdown text and Sinew code cells in one file. Errors and warnings are underlined in the cells as you type and listed under them. Each code cell runs in the console session with its output under it; **Render** saves the whole notebook as an HTML page next to it, and **Render to…** as Markdown, or as PDF or Word with the documents plugin.
- The Environment pane lists every name the session has bound, as RStudio does, grouped as Data, Values and Functions, with its type, unit and a short preview, and a filter by name. A double click opens a value: a table's rows in a grid next to the editor, a chart in Plots, anything else as text in a tab. **Remove** (or Delete) takes the selected values out of the session, **Clear all** removes every value after asking, and **Import…** reads a CSV, Excel, JSON, Parquet or Arrow file into a table by running its `read` line in the console. Right-click a value for the same and more.
- The Agent pane chats with an AI agent over the [Agent Client Protocol](https://agentclientprotocol.com). The agent is chosen in Settings, AI agent, and starts with the first message; until one is set up, or when it fails to start, the pane offers a button to that section. Claude is the default (it needs Node.js for `npx`, and signs in with your own Claude account, so its use counts against your plan); any other ACP agent works by its command. The agent runs Sinew in your console session, so you see its code and results in the console, Plots and Environment panes; it reads the reference through `sinew mcp`, and its edits appear in the editor as it makes them: only the changed part is replaced (one Ctrl+Z undoes it), typed in by an orange cursor tagged "AI", and tinted for a moment afterwards. A file it changes comes to the front in its tab (unless you are typing), and a file it writes that was not open opens in a new tab. With each message it gets the open file as you see it, unsaved changes included (also a file never saved), and it reads and changes that file in the editor through Studio's own tools; it can also see the console, the problems in the file, the project and the chart on show. It may change files in the project folder, or only the open file when no folder is open; Studio turns down its requests for any other file.
- Charts appear in the Plots pane, drawn by Sinew's own renderer, with back and forward through the last 50 and Save PNG. Every chart a run draws goes there: those from `show` lines and the run's own value. In notebooks they also show under the cell.
- Reports and charts as HTML in the Reports pane, through the system web view.
- AI completion: a grey suggestion after the cursor as you pause typing (or on **Alt+\\**); **Tab** accepts it, **Esc** hides it. In Settings, AI completion, the suggestions come from the Claude API with your own key, from a local or OpenAI-compatible server (Ollama, LM Studio and others), or from your Claude plan through the AI agent.
- The default layout: on the left, Files, Git and Packages on top and Tasks, Tests and Snapshots below; the editor and the console in the middle; on the right, Environment, Databases and Agent on top and Plots, Reports, Live and Help below. A row of tabs scrolls smoothly with a trackpad or the mouse wheel.
- Panes can be moved, tabbed, pinned and floated. A pane dragged out of the window gets a window of its own; closing that window puts the pane back, and **Reset layout** in the command palette puts every pane back where it started.

```sh
sinew-studio                 # opens an empty editor with a short example
sinew-studio report.snw      # opens a file; relative file names in it are read from its folder
sinew-studio ~/work/sales    # opens a folder as the project
sinew-studio --version
```

## Building

1. Install the .NET 10 SDK, version 10.0.405 or later (set in `global.json`).
2. `git clone https://github.com/BarPos/SinewStudio && cd SinewStudio`
3. `dotnet build` and then `dotnet test`
4. `dotnet run --project src/Sinew.Studio` opens the app.

A native build for your platform: `dotnet publish src/Sinew.Studio -c Release -r <rid> -o publish`, where `<rid>` is `win-x64`, `win-arm64`, `osx-arm64`, `osx-x64`, `linux-x64` or `linux-arm64`. Native AOT needs the platform's C toolchain (Visual Studio's C++ workload on Windows, Xcode command line tools on macOS, `clang` and `zlib1g-dev` on Linux).

Publishing downloads the `sinew` program of the release named by `SinewRelease` in `Directory.Build.props` from the BarPos/Sinew GitHub release, checks it against the release's SHA256SUMS and puts it next to `sinew-studio`. Add `-p:BundleSinew=false` to skip it.

Studio looks for `sinew` in this order: the path in `SINEW_STUDIO_SINEW`, next to `sinew-studio`, then the `PATH`. Without it Studio still runs code, but has no language features. `dotnet test` runs the language server tests only when it finds `sinew` the same way.

Set `AVALONIA_TELEMETRY_OPTOUT=1` to stop the Avalonia build tools from sending usage data.

### On Linux

The Reports pane uses WPE WebKit when it is installed. With only WebKitGTK (for example `sudo apt install libwebkit2gtk-4.1-0`), reports open in their own window, because WebKitGTK cannot be embedded in a pane. Without either, Studio still runs, and charts still appear in Plots.

## Smoke test

`sinew-studio --smoke-test` opens the window, checks the dock layout, the grammar, the engine and the chart renderer, the language server (errors as you type, format on save) when `sinew` is bundled, reports whether the web view started, prints one line per check and exits with 0 when they pass. CI runs it on all six platforms with the Native AOT build. With `SINEW_STUDIO_SCREENSHOT=path.png` set, it also saves a picture of the window.

## Installers

`packaging/` holds the app icon and the installers. `packaging/macos/make-dmg.sh` makes `Sinew Studio.app` from a publish folder (signed ad hoc) and puts it in a disk image; `packaging/windows/make-msi.ps1` builds a per-machine MSI with the [WiX Toolset](https://wixtoolset.org) (a dotnet tool, installed by the script): Program Files, a Start menu shortcut, `.snw` and `.snwnb` opening in Studio, and upgrades in place. CI builds both on every pull request, installs Studio from them as a person would (`test-dmg.sh`, `test-msi.ps1`), runs the smoke test from the installed app, starts the Mac app once more through Launch Services as Finder does, and uninstalls the MSI again. The release does the same before it publishes.

Started from Finder or the Start menu, Studio moves from `/` or its own folder to your home folder, and on macOS it takes the folders your login shell adds to `PATH`, so it finds `npx` (for the Claude agent) as a terminal would.

## Updates

Studio looks for a new release on GitHub a few seconds after it starts, at most once a day. When one is out it shows a popup with Update, Ignore (skip that version) and Disable automatic checks. Update downloads the MSI or disk image for your machine, checks it against the release's `SHA256SUMS`, closes Studio, installs it and starts the new version. Installed from a zip, Update opens the release page instead. Settings (Updates) turns automatic checks and pre-releases on or off, and Help: Check for updates checks now. Development builds (version 0) never check.

## How it is built

| Part | Library |
| --- | --- |
| Window, controls, themes | [Avalonia 12](https://avaloniaui.net) |
| Editor and syntax colours | [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) with TextMate |
| Movable panes | [Dock](https://github.com/wieslawsoltes/Dock) |
| Data viewer | [Avalonia DataGrid](https://github.com/AvaloniaUI/Avalonia.Controls.DataGrid) |
| Reports pane | Avalonia's NativeWebView (WebView2, WKWebView, WPE WebKit or WebKitGTK) |
| PDF previews | [PDFium](https://pdfium.googlesource.com/pdfium), built by [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) |
| Picture previews | [SkiaSharp](https://github.com/mono/SkiaSharp) and [Svg.Skia](https://github.com/wieslawsoltes/Svg.Skia) |
| Running code, charts | [BarPos.Sinew.Runtime](https://www.nuget.org/packages/BarPos.Sinew.Runtime), the Sinew engine |

All are MIT licensed except PDFium, which has a BSD licence; its licences are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) and in Studio under Help: Third-party licences. The Sinew grammar in `src/Sinew.Studio/Editor/Grammars` is a copy of `editors/vscode/syntaxes/sinew.tmLanguage.json` in BarPos/Sinew; change it there first.

## License

MIT. See [LICENSE](LICENSE).
