# Safe Mode

Safe Mode starts Kodo with optional subsystems disabled so the editor can still open when a crash, a broken extension, an unreadable setting or a failed update prevents a normal start. It is a temporary recovery session: it never deletes or rewrites your files, settings, extensions or personalization data, and it never saves its restrictions as your preferences.

## Starting Kodo in Safe Mode

You can enter Safe Mode in any of these ways:

- **Startup recovery.** If Kodo does not finish starting on two consecutive attempts, the next launch offers Safe Mode. On Windows this is a native prompt before the editor opens; on Linux and macOS an in-app banner offers the same restart. Accepted or dismissed, the offer is cleared, so Kodo needs two further unsuccessful startups before offering again. Safe Mode itself is never started automatically, so a recovery loop cannot occur.
- **Launch flag.** Run `Kodo.exe --safe-mode` (or `kodo --safe-mode`). The flag is case-insensitive, can be combined with a file or folder path, and applies only to that launch.
- **Settings.** Open **Settings → Developer Options → Restart in Safe Mode**. This is useful for testing the Safe Mode path without a terminal.

## What Safe Mode disables

| Feature | Effect in Safe Mode |
| --- | --- |
| Language servers | Completion, diagnostics, hover, signature help, folding hints and semantic highlighting are off. |
| Extension plugins | Third-party plugin assemblies, language plugins and their commands are not loaded. Installed declarative languages and themes still load. |
| Session restore | Previous tabs, panes and folders are not reopened automatically. The saved session is preserved for the next normal launch. |
| Extension updates | Installed extensions are not checked or updated automatically. The marketplace plugin index is not fetched. |
| Compiler index | Installed and manually configured compilers stay available, but the remote compiler index and automatic compiler detection are off. |
| Application updates | Kodo does not check for or install updates, hotfixes or release notes automatically. |
| Personalization | Quick Actions, Command Palette and search learning are paused and nothing new is written to the learning file. |
| Insight analysis | Code suggestions, error detection and dead-code analysis are off, including the background Insight worker. |
| Discord Rich Presence | Activity sharing is off. |
| Startup network services | Marketplace refresh, release notes and announcements are not fetched automatically. Manual marketplace browsing and language or theme installs still work. |
| File associations | Kodo does not register file associations or desktop entries. |

Everything needed to keep working stays available: the editor with syntax highlighting for installed languages, tabs and split panes, the file explorer, find and project search, the integrated terminal, Git source control, build and run commands, themes, keymaps, bookmarks, sticky scroll and all your custom commands.

## What Safe Mode preserves

- `kodosettings.json` is read normally but restricted preferences are written back from the values loaded at startup, so a Safe Mode session cannot turn off language servers, updates, personalization or session restore permanently.
- The saved tab list, split panes, active tab and last opened folder are preserved even though they are not restored during the session.
- Installed extensions, extension data, Insight learning data, bookmarks and project files are untouched.
- Malformed settings are handled by the existing loader: Kodo falls back to `kodosettings.json.bak` when it can. An unreadable original is copied to `kodosettings.corrupt-<timestamp>.json` before Kodo writes anything, and the banner and diagnostics show that path. If the copy cannot be made, automatic settings writes are blocked for the session so the original is never overwritten.

## Returning to normal

Use **Restart normally** in the Safe Mode banner, the Safe Mode section in Settings, or the Safe Mode details dialog. Kodo saves your current (non-restricted) settings, starts a new process without `--safe-mode`, and closes the restricted one. Restarting manually works too: Safe Mode applies only to the launch that requested it.

If the problem returns on the next normal launch, the startup failure counter starts again and Kodo offers Safe Mode after two unsuccessful attempts.

## Recovery actions in the session

- **Details** explains why Safe Mode is active, lists every disabled feature and links to the diagnostic log.
- **Open Settings Folder** opens Kodo's data directory so you can back up or inspect settings without a terminal.
- **Copy Diagnostics** copies version, OS, runtime, Safe Mode state, editor state, extensions and file locations. It does not collect project contents.
- **Export Kodo Data** in Developer Options writes the same report to a file.
- **Restart in Safe Mode** in Developer Options starts a diagnostic session from a normal one.

Targeted recovery is preferred over resets. Restoring a settings backup or importing settings still requires explicit confirmation in Settings, and those actions relaunch Kodo.

## Diagnostics

The log directory is:

- Windows: `%AppData%\Kodo\kodo.log`
- Linux: `~/.local/share/Kodo/kodo.log`
- macOS: `~/Library/Application Support/Kodo/kodo.log`

Safe Mode writes one `METRIC safe-mode=active` line with its activation source and the number of restrictions. With verbose logging enabled (Settings → Developer Options), every skipped subsystem is logged once as `Safe mode skipped ...`. Crash reports include a `Safe Mode: Active (...)` line so reports from recovery sessions are easy to identify.

The startup failure counter lives in `startup-recovery.json` in Kodo's data directory (`%LocalAppData%\Kodo` on Windows, `~/.local/share/Kodo` on Linux, `~/Library/Application Support/Kodo` on macOS). Delete that file to reset recovery detection, for example after fixing a problem manually.

## Limitations

- Safe Mode is not a reset. It does not delete settings, caches or extensions. Use **Restore settings backup**, **Import settings** or **Reset Kodo** explicitly when you want a destructive recovery, and read the confirmation.
- Declarative language and theme extensions still load because they are data, not executable plugins. A broken theme or language definition is therefore not isolated by Safe Mode; switch to the built-in Dark or Light theme, or remove the extension, if that is the cause.
- The pre-start recovery prompt uses the native Windows message box. On Linux and macOS the offer appears as a banner after the editor opens, which cannot help if the window never opens; use the `--safe-mode` flag there.
- Safe Mode does not change diagnostic collection: existing logging and opt-in crash reporting settings apply as usual, and no project contents are collected.

## For Kodo developers

Run a development build in Safe Mode:

```sh
dotnet run --project Kodo/Source/Kodo.csproj -- --safe-mode
```

From `Kodo/Source`, `dotnet run -- --safe-mode` works too. To test both paths in one session, use **Settings → Developer Options → Restart in Safe Mode** and **Restart normally**.

Useful environment variables:

- `KODO_STARTUP_TRACE=1` writes startup stage timings, including the Safe Mode activation stage.
- `KODO_UI_TRACE=1` writes interaction timings.

Set verbose logging in Settings → Developer Options to record component decisions in `kodo.log`. Safe Mode activation itself is always recorded as a runtime metric.

To simulate the recovery path without crashing Kodo, write this state file before launching:

```json
{ "ConsecutiveFailures": 2, "LastStartWasSafeMode": false }
```

The state lives at the path above for your platform. A safe-mode attempt resets the count and marks the last start as safe mode, which prevents repeated offers even if Safe Mode also fails.

The policy is centralized in `Kodo/Source/Infrastructure/SafeMode.cs`:

- `SafeModeRequest` parses the launch flag.
- `SafeModePolicy` owns capability decisions and the user-facing restriction list.
- `SafeModeSession` holds the active session state and logs skipped subsystems once.
- `SafeModeSettingsBaseline` captures preferences that must survive the session and reapplies them when settings are saved.

Startup failure tracking and the native prompt live in `Kodo/Source/Infrastructure/StartupRecovery.cs`. The UI (banner, settings section, details dialog and restart actions) is in `Kodo/Source/SafeModeUi.cs`.

When adding a subsystem that Safe Mode should govern:

1. Add a capability to `SafeModePolicy` and set it to `false` in `Restricted`.
2. Add a `SafeModeRestriction` entry so the UI explains it.
3. Gate initialization before the subsystem starts, using the policy rather than the command-line flag.
4. If the subsystem has a persisted preference, add it to `SafeModeSettingsBaseline`.
5. Add a test in `Kodo/Tests/Kodo.Tests/SafeModeTests.cs` for the policy, baseline and recovery behavior.

Run the checks:

```sh
dotnet build Kodo/Source/Kodo.csproj -c Release
dotnet test Kodo/Tests/Kodo.Tests/Kodo.Tests.csproj -c Debug
```
