# Roadmap

Sinew Studio is built in phases. Each phase ends at a gate, a check that must pass before the next phase starts. The durations are rough estimates.

| Phase | What it delivers | Gate | Status |
| --- | --- | --- | --- |
| M0 Spike (about 2 weeks) | Avalonia 12, AvaloniaEdit with the Sinew grammar, Dock and the web view in one window; Native AOT build and smoke test on all six platforms in CI | The window opens and the smoke test passes on all six platforms | Gate passed ([#1](https://github.com/BarPos/SinewStudio/pull/1)); one hand check left |
| M1 Editor and console (4 to 6 weeks) | Errors, completion, hover and formatting from `sinew lsp`; run line or file; a richer console; Plots pane with history; cancelling a run | Run a line and see a chart in under a second | In progress |
| M2 Data, reports and notebooks (about 5 weeks) | Environment pane, data grid over Arrow tables, Reports pane, Explain and Why, question dialogs, `.snwnb` notebooks | Preview build for testers | Not started |
| M3 AI agents (about 3 weeks) | Agent panel over the Agent Client Protocol (Claude, Codex, Gemini and others, signed in with the user's own account); a Sinew MCP server, also as `sinew mcp` | Claude edits and runs a notebook | Not started |
| M4 Projects and release (about 4 weeks) | Project tree, tasks, test explorer, settings and keymaps, offline help; installers, update check, release workflow | v1.0 on the GitHub release | Not started |
| M5 Version 1.1 (4 to 6 weeks) | Packages, secrets in the OS keychain, Live pane, snapshots and replay, SQL browser, Git, rename and find references | v1.1 | Not started |
| M6 Version 2 (6 weeks or more) | Debugger over the Debug Adapter Protocol; inline AI completions | v2.0 | Not started |

## Decisions

- Studio lives in this repository and bundles the matching `sinew` release.
- Releases are not code-signed for now. Windows shows a SmartScreen warning on first run, and macOS needs the quarantine flag removed; the release notes will say how.
- The VS Code extension in BarPos/Sinew stays. Both editors get language features from `sinew lsp`.
- Every build carries the `sinew` program of the same release next to `sinew-studio` (from M1 on). `SinewRelease` in `Directory.Build.props` sets both it and the engine package.
- On Linux, reports show in the pane through WPE WebKit when it is installed. WebKitGTK cannot be embedded, so without WPE reports open in their own window.
- Studio holds no AI model key. Agents sign in by themselves, so their use counts against the user's own plan.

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
- [ ] Gate: run a line and see a chart in under a second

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
