<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Gesture: Draw and practice per-app mouse gestures"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Gesture</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Gesture/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Gesture/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Gesture/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Gesture/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#train-and-test">Train and test</a> &middot; <a href="#privacy-and-storage">Privacy</a> &middot; <a href="#build-and-tests">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Gesture/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Train a mouse gesture in a local practice pad, then recognize it in other Windows apps. Gesture starts **stopped**. Practice and global preview never send shortcuts.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Gesture/releases/latest/download/Gesture-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Gesture/releases/latest/download/Gesture-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Gesture/releases/latest/download/Gesture-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Gesture/releases/latest/download/Gesture-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Gesture** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Gesture.exe`. Keep `rusty-gesture-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Gesture.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Gesture-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Gesture/releases/latest/download/SHA256SUMS.txt) from the same release.

No administrator setup, service, account or startup task is needed.

## Train and test

1. In **Practice**, hold the left mouse button and draw one continuous shape at least 24 pixels across. The ring marks its start and the colored dot marks its end.
2. Choose **Add stroke to draft**. Name the gesture. Leave the foreground app blank for all apps, or enter just its executable name, for example `notepad.exe`. Matching is case-insensitive, by file name, not by installation path or window title.
3. Add up to six variations, then **Save gesture**. Redraw it to compare against saved gestures. The app selector below the pad simulates a foreground app; **Other app** tests only all-app bindings.
4. **Gestures** lists up to 80 saved gestures. Use **Ctrl+F** to search, **Edit** to rename, disable, add or remove examples, or **Delete** to remove a binding after confirmation. Select an example thumbnail to remove it from a draft. Save to apply edits.

The matcher compares 48 equally spaced points and the endpoints. Speed, location and overall scale can vary; direction, proportions and orientation matter. A similarity percentage is not a probability. The default minimum is 82%. Similar active examples in overlapping scopes produce a warning. Within six points of the best score, a qualifying app-specific match takes precedence over an all-app match. Close competitors in the selected scope block execution. Redraw or disable one of them.

## Use a gesture outside the pad

**Start preview** installs a mouse listener for this session. Focus another app, hold **Ctrl**, press and hold the **middle button**, draw, release the **button first**, then release Ctrl. The target is the foreground window at the start, not the window under the pointer. Check the latest result in Gesture. A missing or changed target, early modifier release, another button press, scrolling, an overly complex stroke or a hold longer than six seconds cancels the attempt.

In **Activation**, choose Ctrl, Shift or both, plus the middle or right button. Save to change the chord or similarity threshold. The chosen chord consumes that button press even for a tap or failed match; other clicks and pointer movement pass through. Gesture ignores injected mouse input and its own foreground window.

- The title and status bar show **Stopped**, **Paused**, **Preview on** or **Shortcuts on**. Minimizing leaves the current mode running.
- **Pause** or **Ctrl+P** while Gesture is focused removes the hook. **Resume preview** never rearms shortcuts. Saving changes also pauses a running listener. **Stop** and closing the window end listening. **Ctrl+B** toggles the sidebar.

### Optional shortcuts

All-app and custom-app bindings are recognition only. For `notepad.exe`, `msedge.exe`, `chrome.exe`, `firefox.exe`, `brave.exe`, `vivaldi.exe`, `opera.exe` and `code.exe`, choose **Find** (Ctrl+F), **Zoom in** (Ctrl+plus), **Zoom out** (Ctrl+minus) or **Reset zoom** (Ctrl+0). Save, test in preview, then review **Activation → Start with shortcuts** and confirm. Permission lasts only for that run of the listener.

Release the modifiers within about one second of the button. Gesture checks the foreground window again before submitting a fixed Ctrl chord through Windows `SendInput`. No arbitrary keystrokes, macros or commands are accepted. Windows can block input to protected or elevated apps. Keyboard layouts, remapped shortcuts, app versions and focused controls can change what a chord does. Executable names do not verify identity, and synthesized keys cannot be pinned atomically to a window. Use only with trusted apps and keep focus steady.

## Privacy and storage

`%LOCALAPPDATA%\Rusty\Gesture.WinUI\bindings.json` contains named bindings, enabled flags, normalized training examples and activation preferences. The shell keeps appearance and a single-instance lock there. Invalid settings are not replaced silently: back up and reset from the recovery prompt or move the file aside while Gesture is closed.

No screen capture, keyboard hook, stroke history, activity log or network service. Only the configured held chord collects movement outside the pad. Live strokes are processed in memory and discarded; only the latest result is shown. No listening or execution permission is restored on launch.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Gesture.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyGesture.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Gesture.exe` in the build output. Keep `rusty-gesture-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build and tests

Use stable Rust for Windows MSVC, Visual Studio C++ Build Tools and the Windows SDK (including `rc.exe`). The vendored `pulse_ui` shell uses eframe/egui. Gesture also uses `windows-sys`, `serde` and `serde_json`.

```powershell
cargo test --locked
cargo clippy --locked --all-targets -- -D warnings
.\release.ps1
```

`.\release.ps1 -Architecture arm64` or `-Architecture x64` selects a target with the matching Rust and MSVC components installed. Tests use synthetic strokes, settings and capture events; they do not install hooks or send input.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
