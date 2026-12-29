# Contributing to Kodo

Thanks for your interest in contributing! Kodo is a small project built by two people, so every contribution genuinely matters.

This file is a quick-start overview. **Full contributor documentation lives in the [Kodo wiki](https://github.com/Kodo-IDE/Kodo/wiki).**

- 📖 [User Guide](https://github.com/Kodo-IDE/Kodo/wiki/User-Guide) - for using Kodo
- 🤝 [Contributions](https://github.com/Kodo-IDE/Kodo/wiki/Contributions) - for building Kodo and its extensions

Examples for all types of extensions and helper tools can be found in [Kodo-Extension-Template](https://github.com/Kodo-IDE/Kodo-Extension-Template).

---

## Packages

Kodo uses these NuGet packages:
- `Avalonia` 12.2.2
- `Avalonia.Desktop` 12.2.2
- `Avalonia.AvaloniaEdit` 12.0.0
- `Avalonia.Themes.Fluent2` 12.2.2
- `Avalonia.Fonts.Inter` 12.2.2
- `AvaloniaUI.DiagnosticsSupport` 2.2.3
- `DiscordRichPresence` 1.6.1.70
- `Svg.Controls.Skia.Avalonia` 12.2.0.2

---

## Getting Set Up

To run Kodo locally, you'll need:

1. [.NET](https://dotnet.microsoft.com/en-us/download) minimum version 10
2. Change your directory to Kodo's source folder: `cd Kodo\Source` (from the repository root - e.g. `cd path\to\Kodo\Kodo\Source` if you cloned to `path\to\Kodo`)
3. Run `dotnet build Kodo.csproj` to catch errors. A Release build must pass before you open a pull request.
4. Run `dotnet run` - it'll take a few seconds then open up

That's it. No complicated build pipeline, no extra tools.

The test suite is xunit and runs headless in under a minute. From the repository root: `dotnet test Kodo/Tests/Kodo.Tests/Kodo.Tests.csproj`.

If Kodo is not starting, run `dotnet run -- --safe-mode` from `Kodo\Source` to disable optional subsystems for that session and see what was skipped. [Safe Mode](https://github.com/Kodo-IDE/Kodo/wiki/Safe-Mode) documents the policy, the startup recovery state file and how to test both startup paths.

> **Plugin authors:** build `Kodo.csproj` once first so that your plugin can find `Kodo.dll`. From the repository root the file is at `Kodo\Source\bin\Debug\net10.0\Kodo.dll`; from `Kodo\Source` it is `bin\Debug\net10.0\Kodo.dll`. From `TemplatePlugin` the relative path is `..\..\Kodo\Kodo\Source\bin\Debug\net10.0\Kodo.dll` - use it in `HintPath` with `Private=false`.

See [Getting Started](https://github.com/Kodo-IDE/Kodo/wiki/Getting-Started) in the wiki for the full guide.

---

## Rules

1. **AI Integration**
   - **a)** No AI integration in native/default Kodo, full stop.
   - **b)** Extensions may add or use AI, but only where the effect is minimal and scoped. For example: enhancing an existing feature like CodePredict with AI is allowed; adding a general-purpose AI chat interface is not. Acceptance of AI-related extensions is at the maintainer's discretion during PR review, even if a submission technically fits these guidelines.

2. **Code Quality**
   - PRs to the main Kodo app (not extensions) must be high-quality and add clear, meaningful value.
   - Bloat, redundant functionality, or low-value features will be rejected, regardless of code quality. If we need more information about your PR's contents, we'll make an attempt to contact you.

---

## How to Contribute

### Reporting Bugs

If something's broken, open an [Issue](https://github.com/Kodo-IDE/Kodo/issues) and describe:
- What you were doing when it happened
- What you expected to happen
- What actually happened
- Your OS and .NET version if relevant

If you have Aptabase data tracking enabled, slimmer crash logs are sent automatically, with them being sent to us without revealing any personal information. If you'd like to describe the error better, please open an Issue! (Tip: if an error dialog appears, use the Report on GitHub button - this will auto-fill your Issue with all the information we need.)

### Submitting Changes

1. Fork the repo
2. Make your changes on a new branch
3. Open a Pull Request against the current development line (`dev/v2.5`) with a clear description of what you changed and why - `main` only receives finished release lines

Please keep PRs focused, one thing per PR makes it much easier to review. If you're planning something large, open an Issue first so we can discuss it before you put in the work.

### Code Style

Look at the existing code and match it. A few things to keep consistent:

- Instead of a per-file changelog comment, make a good PR - a clear title and description of what you changed and why goes a long way for review.
- `Kodo/Source/` is kept free of comments: the only comment in each file is the license header on line 1. Explain *why* in the PR description instead of in the code
- Don't leave dead code or commented-out blocks behind
- Match the naming rules in `.editorconfig`: private instance fields use `_camelCase`, private statics and constants use `PascalCase`, and every source file starts with the license header on line 1
- From the repository root, run `dotnet format Kodo/Source/Kodo.csproj --verify-no-changes`. It must exit 0 before a change is finished
- A Release build (`dotnet build Kodo/Source/Kodo.csproj -c Release`) must pass before you open a pull request

---

## Extension Development

Detailed guides for building themes, language extensions, plugins, and compilers live in the wiki:

- [Extension Development](https://github.com/Kodo-IDE/Kodo/wiki/Extension-Development) - which kind of extension to build
- [Theme Extensions](https://github.com/Kodo-IDE/Kodo/wiki/Theme-Extensions) - every theme color key
- [Language Extensions](https://github.com/Kodo-IDE/Kodo/wiki/Language-Extensions) - Legacy, LangRules, and LSP engines
- [Plugins](https://github.com/Kodo-IDE/Kodo/wiki/Plugins) - `IKodoPlugin`, lifecycle, debugging
- [Compilers](https://github.com/Kodo-IDE/Kodo/wiki/Compilers) - registering a run/build toolchain
- [Kodo File Format](https://github.com/Kodo-IDE/Kodo/wiki/Kodo-File-Format) - `.kox` anatomy and `manifest.json` reference
- [Testing and Pull Requests](https://github.com/Kodo-IDE/Kodo/wiki/Testing-and-Pull-Requests) - checklists and marketplace submission

---

## License

By contributing, you agree that your contributions to Kodo's codebase are licensed under [GPL v3.0](https://github.com/Kodo-IDE/Kodo/blob/main/LICENSE), and that your extensions are licensed under the [EXTENSIONS_LICENSE](EXTENSIONS_LICENSE).

---

## Questions?

Jump into the [Discord](https://discord.gg/cUQ6C88Z9C), we're always here to help.
