<h1 align="center">Kodo</h1>

<h3 align="center">Code fast. Stay light.</h3>

<p align="center">
  <img width="160" height="160" alt="Kodo Logo" src="https://github.com/user-attachments/assets/e044cdac-5434-41d7-b08f-20897a1ba771" />
</p>

<p align="center">
  <strong>A fast, lightweight code editor. No accounts. No ads. Free forever.</strong>
</p>

<p align="center">
  <img src="https://img.shields.io/github/downloads/Kodo-IDE/Kodo/total?style=for-the-badge&label=Downloads&color=8C00FF" alt="Downloads" />
  <img src="https://img.shields.io/github/v/release/Kodo-IDE/Kodo?style=for-the-badge&label=Latest%20Release&color=8C00FF" alt="Latest Release" />
  <img src="https://img.shields.io/github/commit-activity/t/Kodo-IDE/Kodo/main?style=for-the-badge&label=Commits&color=8C00FF" alt="Commits on main" />
  <img src="https://img.shields.io/github/commit-activity/w/Kodo-IDE/Kodo/main?style=for-the-badge&label=Weekly%20Commits&color=8C00FF" alt="Weekly Commit Activity on main" />
  <img src="https://img.shields.io/github/last-commit/Kodo-IDE/Kodo/main?style=for-the-badge&label=Last%20Commit&color=8C00FF" alt="Last Commit on main" />
  <img src="https://img.shields.io/badge/Platform-Windows%20%7C%20Linux-8C00FF?style=for-the-badge" alt="Windows and Linux"/>
  <img src="https://img.shields.io/badge/License-GPL--3.0-8C00FF?style=for-the-badge" alt="GPL-3.0 License"/>
</p>

---

Kodo is built by [KerbalMissile](https://github.com/KerbalMissile) and [SS-YYC](https://github.com/SS-YYC) around a few simple ideas: your editor should stay out of your way. Quick setup, syntax highlighting via extensions, and zero friction from launch to coding. We want to make coding human again; no bloat, but still a good user experience.

**Kodo v2.5.0** adds Atlas, a project map of folders, files and symbols with reference and dependency views, plus Safe Mode with startup recovery. It also brings a reworked Smart Syntax engine, an Insight Dashboard with learning history and coding streaks, tab pinning and reordering, terminal output search and zoom, and linked plugins and language extensions.

A fresh Kodo install is **14.9%** of VS Code's installed size (i.e. **85.1%** less disk). In ratio terms, a fresh install of VS Code is **6.7×** bigger.

Released under the [GPL-v3.0 license](https://github.com/Kodo-IDE/Kodo/blob/main/LICENSE).

<p align="center">
  <a href="https://kodo-ide.github.io/">
    <img src="https://img.shields.io/badge/Website-Visit-8C00FF?style=for-the-badge&logo=googlechrome&logoColor=white" alt="Website"/>
  </a>
  <a href="https://discord.gg/cUQ6C88Z9C">
    <img src="https://img.shields.io/badge/Discord-Join%20the%20Community-8C00FF?style=for-the-badge&logo=discord&logoColor=white" alt="Join Discord"/>
  </a>
</p>

If Kodo will not start, launch it with `--safe-mode` or accept the startup recovery offer. Safe Mode disables optional subsystems for one session and leaves your settings, extensions and files untouched. See [Safe Mode](SAFE_MODE.md) for what it disables and how to return to normal.

---

## What's New in v2.5.0

* **Atlas** - explore folders, files and symbols in a project map, with counts, details, a filter and reveal controls. Open a file or jump to a symbol from the map, copy paths, and explore references, callers, called methods, dependencies and referencing files. Map Codebase finds Depends on and Used by links across the project, and Atlas integrates with Quick Actions, menus, commands and settings.
* **Safe Mode** - if Kodo fails to start twice, the next launch offers Safe Mode. It disables optional subsystems for one session without touching your files or settings, and its banner can copy diagnostics, open the settings folder or restart normally. You can also launch with `--safe-mode` or restart from Developer Options.
* **Smart Syntax** - one shared editing engine for all code files and both split panes. It adds bracket and quote pairing, selection wrapping, string and comment checks, improved Enter, Backspace, Tab, Paste and line comments, single-step undo, and a Settings toggle.
* **Insight Dashboard** - review what Insight has learned, view learning history and category totals, track coding streaks on a 53-week grid, and manage personalization, analysis periods and backups in one place. The analysis period is now 3 days.
* **Quick Actions and Command Palette** - Quick Actions now adapt to the active page or panel, file type, selection, problems, unsaved files and split editors, with new file and tab actions. The Command Palette and Quick Actions gain Atlas and terminal commands.
* **Tabs and terminal** - pin, unpin and drag to reorder editor tabs and terminal sessions, with saved order restored. Terminal output gains Find, `Ctrl + Scroll` zoom and a session count badge, and open files now follow external changes.
* **Marketplace and extensions** - enable or disable installed languages, plugins and themes while keeping update and uninstall actions. Plugins and language extensions can now be linked to each other.
* **Interface** - Fluent2 is now the default UI theme. Session restore also reopens the Atlas page, expanded nodes, selected node and saved codebase map. Recent file and folder entries gain context menus, and progress bars show a numbered percentage.

---

## Features

| Feature                             | Description                                                                                             |
| ----------------------------------- | ------------------------------------------------------------------------------------------------------- |
| 🧩 **Extension Marketplace**        | Install languages, themes, and **plugins** via `.kox` files and **compilers** via standalone installers; enable or disable installed extensions |
| 🔍 **Insight**                      | Code completion, error detection and dead-code highlighting, an Insight Dashboard with learning history and streaks, plus on-device learning for Quick Actions and Command Palette ordering |
| 🧭 **Atlas**                        | Map folders, files and symbols; explore references, callers, dependencies and Map Codebase links; open files or jump to symbols |
| 🛟 **Safe Mode**                    | Recover from failed launches with optional subsystems disabled for one session; copy diagnostics or restart normally |
| 🔨 **Build / Run**                  | Compile and run projects from within Kodo with custom commands                                          |
| 🧑‍💻 **Integrated Terminal**       | Run code from within Kodo, search and zoom terminal output, and pin or reorder sessions                   |
| 📑 **Tabs & Sessions**              | Pin, unpin and drag to reorder editor tabs and terminal sessions; saved order is restored                  |
| 🎨 **Themes**                       | Built-in Dark, Light, and System Default modes + custom extension themes                                |
| 🗂️ **Smart File Icons**          | Project markers, repo files, READMEs and folder roles get their own Explorer labels; extensions can declare theirs too |
| 📁 **Folder Support**               | Browse, auto-refresh, and resize the file explorer       |
| 🔎 **Search**                       | Find in file, file-name search, and project-wide search (`Ctrl+Shift+F`)                                |
| 📌 **Bookmarks**                    | Bookmark lines, label them, jump across files, and track them on the minimap                            |
| 🧷 **Sticky Scroll**                | Nested classes and structures stay pinned at the top while you scroll                                    |
| ⚡ **Quick Actions**                 | Context-aware actions in the Activity Bar that adapt to the current page, selection and project state; run the top one with `Ctrl + .` |
| ⌘ **Command Palette**                | Open files, run commands, navigate to lines and symbols, and run plugin, Atlas and terminal commands    |
| ↔ **Split Editor**                   | Edit two files side by side with independent editor groups                                                |
| 🌿 **Git Source Control**            | Review repository changes and use Git tools from the native Integrations UI                              |
| 🗺️ **Editor Minimap**               | See and scroll through a compact map of the current file                                                   |
| 💾 **Autosave**                     | Configurable autosave so you never lose work                                                            |
| 🔤 **Syntax Highlighting**          | Language support delivered through the extension system                                                 |
| 🎨 **Color Picker & Smart Syntax**  | Built-in color picker, change-all-occurrences, bracket and quote pairing, selection wrapping, auto-indent |
| 🖼️ **Image Preview**               | View image files directly in the editor, with zoom                                                      |
| 🕓 **Recent Files**                 | Jump back into recent files and folders from the home screen, with context menus                        |
| 🎮 **Discord Rich Presence**        | Show what you're working on in Discord                                |
| ⚡ **Performance Mode**              | Disable live GitHub panels and debounce search for large projects                                       |
| 🔄 **Background Auto-Updates**      | Kodo checks GitHub releases and keeps the app and extensions up to date             |
| 🚀 **Guided Tutorial**              | Short built-in walkthrough for first-time setup, revisitable from Settings                              |

**Coming soon:** real-time collaborative editing · macOS support · experimental code optimization · and more!

---

## Benchmarks

Measured on the same Windows machine with clean profiles and the same project, 26 November 2026. Kodo numbers come from the v2.4.0 release build.

| Benchmark | Kodo v2.4.0 | VS Code | Result |
|---|---:|---:|---|
| Fresh install on disk | **176 MB** | 1,186 MB | **6.7× smaller** |
| Private memory, welcome screen | **223 MB** | 1,035 MB | **78% less** |
| Working set, 12,000-file project | **314 MB** | 1,127 MB | **72% less** |

Memory figures are medians of 3 trials, with the welcome screen open and with the 12,000-file project loaded. Install sizes exclude runtime caches created on first launch.

---

## Getting Started

Download the latest release from the [Releases page](https://github.com/Kodo-IDE/Kodo/releases), choose the appropriate package for your platform, install Kodo, and launch it. Available package formats include `.exe`, `.deb`, `.tar.gz`, and `.AppImage`.

**Prerequisites (running the app):**

* **Windows:** Windows 10 (version 1809 or later) or Windows 11 (x64).
* **Linux:** x64 or ARM64.
* **macOS:** Not currently supported.

Kodo is distributed as a self-contained application, so a separate .NET runtime installation is not required.

---

### Building from Source

To build Kodo from source, refer to the [contribution guidelines](https://github.com/Kodo-IDE/Kodo/blob/main/CONTRIBUTING.md) for the required tools and packages.

You're welcome to clone the repository, explore the code, and make modifications. All contributions must comply with GPL-3.0 and the guidelines outlined in `CONTRIBUTING.md`.

Feedback, pull requests, and discussions are always welcome!

---

## Contributing

Contributions are welcome. The best ways to help:

* **Bug reports** - open an Issue with steps to reproduce
* **Pull Requests** - keep them focused; one change or fix per PR
* **Extensions** - build a `.kox` (language / theme / plugin) or add a compiler and submit it to the marketplace

See https://github.com/Kodo-IDE/Kodo/blob/main/CONTRIBUTING.md for full details and rules, including how to build and submit extensions.

---

## License

© 2026 Kodo-IDE (KerbalMissile and SS-YYC). Kodo's code is licensed under the [GNU GPL-v3.0 license](https://github.com/Kodo-IDE/Kodo/blob/main/LICENSE). Extension developers, there is an exception to this. Please see `EXTENSIONS_LICENSE`.
