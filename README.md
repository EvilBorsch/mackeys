# MacKeys

Lightweight, zero-dependency Windows system tray utility (single-file C# / .NET Framework 4.x) that brings native macOS-style `Cmd` keyboard shortcuts to Windows without AutoHotkey or external runtimes.

## Features

- **True `Cmd` -> `Ctrl` mapping**: `Cmd+C/V/X/Z/A/T/W/F/R/...` work natively across browsers, editors, messengers, and desktop apps while keeping physical `Ctrl` untouched (great for terminal `Ctrl+C`, `Ctrl+Shift+Esc`, etc.).
- **`Cmd + Tab` -> native `Alt + Tab`**: switches windows with Windows' standard Alt+Tab switcher instead of opening Task View (`Win+Tab`).
- **`Cmd + Space` & `Cmd + Shift`**: instant keyboard layout switching (`RU <-> EN`) with `WM_INPUTLANGCHANGEREQUEST` + fallback pulse.
- **`Cmd + Arrows`**: `Cmd+Left/Right` -> `Home/End`, `Cmd+Up/Down` -> `Ctrl+Home/End` (toggleable in tray).
- **`Cmd + F4` -> `Alt + F4`**.
- **Three modifier modes** (switchable from tray):
  - `Mac mode`: `LWin + RAlt + RWin` = `Cmd` (`LAlt` stays `Option/Alt`)
  - `Win mode`: `LAlt + RAlt + RWin` = `Cmd` (`LWin` stays `Win`)
  - `All Cmd`: `LWin + LAlt + RAlt + RWin` = `Cmd`
- **Auto-pause in games** (enabled by default): automatically passes all keys through natively in Steam (`steamapps\common`), Epic Games, Riot, Battle.net, Ubisoft, EA/Origin, GOG, XboxGames, known game executables (Dota 2, CS2, Valorant, etc.), and exclusive Direct3D/Vulkan fullscreen apps — while never pausing in browsers or editors.
- **Self-healing hook & modifier state**:
  - Reconciles passed-through modifiers via `GetAsyncKeyState` to recover from missed `KeyUp` events (e.g., `Ctrl+Shift+Esc` / Task Manager / UAC).
  - Releases active synthetic modifiers when focus moves to an elevated window or secure desktop.
  - Automatically reinstalls the low-level keyboard hook on sleep resume, session unlock, tray re-enable, or watchdog detection, plus a manual **Reset / Reinstall Hook** tray action.

## Build & Run

No SDK or external dependencies needed — builds using the built-in Windows .NET Framework 4.x `csc.exe`:

```powershell
# Compile MacKeys.exe in the current directory
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Compile, install to %LOCALAPPDATA%\Programs\MacKeys, enable autostart, and launch
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Install -Autostart
```

## Notes

- Settings are saved automatically to `settings.ini` next to `MacKeys.exe`.
- Because Windows UIPI blocks non-elevated keyboard hooks from injecting input into elevated (Administrator) windows such as Task Manager, MacKeys pauses while an elevated window has focus and resumes cleanly as soon as you switch back.

## License

MIT
