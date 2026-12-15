# Sinew Studio

Sinew Studio is a desktop IDE for [Sinew](https://github.com/BarPos/Sinew), the data language. It sits between RStudio and Visual Studio: an editor, a live console and panes for tables, charts and reports in one window, with projects, tests and packages around them.

It runs on the six platforms Sinew ships for: Windows x64 and Arm64, macOS on Apple silicon and Intel, and Linux x64 and Arm64. Each is one native program built with .NET 10 Native AOT.

> **Status:** early. This is the first phase (M0), a spike that proves the UI stack on every platform. See [ROADMAP.md](ROADMAP.md) for what comes next.

## What works now

- An editor with Sinew syntax colours, from the same TextMate grammar as the VS Code extension.
- A console session that keeps its bindings between runs, like the Sinew REPL.
- **Ctrl+Enter** (**Cmd+Enter** on macOS) runs the line or the selection; **Ctrl+Shift+Enter** runs the whole file.
- Charts appear in the Plots pane, drawn by Sinew's own renderer.
- Reports and charts as HTML in the Reports pane, through the system web view.
- Panes can be moved, tabbed, pinned and floated.

```sh
sinew-studio                 # opens an empty editor with a short example
sinew-studio report.snw      # opens a file; relative file names in it are read from its folder
sinew-studio --version
```

## Building

1. Install the .NET 10 SDK, version 10.0.405 or later (set in `global.json`).
2. `git clone https://github.com/BarPos/SinewStudio && cd SinewStudio`
3. `dotnet build` and then `dotnet test`
4. `dotnet run --project src/Sinew.Studio` opens the app.

A native build for your platform: `dotnet publish src/Sinew.Studio -c Release -r <rid> -o publish`, where `<rid>` is `win-x64`, `win-arm64`, `osx-arm64`, `osx-x64`, `linux-x64` or `linux-arm64`. Native AOT needs the platform's C toolchain (Visual Studio's C++ workload on Windows, Xcode command line tools on macOS, `clang` and `zlib1g-dev` on Linux).

Set `AVALONIA_TELEMETRY_OPTOUT=1` to stop the Avalonia build tools from sending usage data.

### On Linux

The Reports pane uses WPE WebKit or WebKitGTK. Install one of them, for example `sudo apt install libwebkit2gtk-4.1-0`. Without it Studio still runs, and charts still appear in Plots.

## Smoke test

`sinew-studio --smoke-test` opens the window, checks the dock layout, the grammar, the engine and the chart renderer, reports whether the web view started, prints one line per check and exits with 0 when they pass. CI runs it on all six platforms with the Native AOT build. With `SINEW_STUDIO_SCREENSHOT=path.png` set, it also saves a picture of the window.

## How it is built

| Part | Library |
| --- | --- |
| Window, controls, themes | [Avalonia 12](https://avaloniaui.net) |
| Editor and syntax colours | [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) with TextMate |
| Movable panes | [Dock](https://github.com/wieslawsoltes/Dock) |
| Reports pane | Avalonia's NativeWebView (WebView2, WKWebView, WPE WebKit or WebKitGTK) |
| Running code, charts | [BarPos.Sinew.Runtime](https://www.nuget.org/packages/BarPos.Sinew.Runtime), the Sinew engine |

All are MIT licensed. The Sinew grammar in `src/Sinew.Studio/Editor/Grammars` is a copy of `editors/vscode/syntaxes/sinew.tmLanguage.json` in BarPos/Sinew; change it there first.

## License

MIT. See [LICENSE](LICENSE).
