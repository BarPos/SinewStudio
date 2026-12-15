# Contributing to Sinew Studio

Thanks for helping. Sinew Studio is the desktop IDE for the Sinew data language, written in C# on .NET 10 with Avalonia.

## Before you start
- For anything bigger than a typo, open an issue first so we can agree on the approach.
- Language features belong in [BarPos/Sinew](https://github.com/BarPos/Sinew) first: the engine, the `sinew` command and its language server. Studio calls them, so `sinew` and VS Code users get the same features. A Studio PR then moves the `BarPos.Sinew.Runtime` version up.
- `ROADMAP.md` lists the phases. When your PR finishes an item, tick it there.

## Setup
1. Install the .NET 10 SDK, version 10.0.405 or later (set in `global.json`).
2. `git clone https://github.com/BarPos/SinewStudio && cd SinewStudio`
3. `dotnet build` and then `dotnet test`

## Tests
- Unit tests live in `tests/Sinew.Studio.Tests`. Keep logic out of views where you can, so it can be tested without a window.
- `sinew-studio --smoke-test` checks the real window; CI runs it on every platform with the Native AOT build. Add a check there when you add a pane or a platform-specific part.
- New behaviour needs a test, and a bug fix needs a test that failed before the fix.

## Pull requests
- Keep each PR to one change, and branch from `main`.
- CI must pass on Windows, macOS and Linux, on x64 and Arm64, including the Native AOT smoke test.
- You don't need to sign your commits.
- Write docs, messages and comments in plain English.
- Don't add new dependencies without asking first. Studio ships as one native program per platform, so every library must work with Native AOT.

## License
By contributing, you agree that your work is released under the project's license (see LICENSE).
