<p align="center">
  <img src="assets/logo.png" alt="TrackDeck Logo" width="128" height="128" />
</p>

<h1 align="center">TrackDeck</h1>

<p align="center">
  Turn your Windows Precision Touchpad into a configurable control surface with edge sliders, tap buttons, drawn shape gestures, and an adaptive Windows 11 Acrylic overlay.
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0078D4?style=flat-square" />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" />
  <img alt="UI" src="https://img.shields.io/badge/UI-WPF%20%2B%20Acrylic-38BDF8?style=flat-square" />
  <img alt="License" src="https://img.shields.io/badge/license-MIT-4ADE80?style=flat-square" />
</p>

---

## Overview

**TrackDeck** is a lightweight Windows 10/11 system tray app written in C# (.NET 10, x64) that reads raw multi-touch contacts directly from any **Precision Touchpad** (`HID Usage Page 0x0D / Usage 0x05`, including parallel, serial, and hybrid reporting modes) and maps them to customizable sliders, tap buttons, and `$1 Unistroke` shape gestures.

In **Normal** mode your touchpad behaves as usual (with optional always-on edge sliders). Perform a **four-finger tap** (or press `Ctrl+Alt+T`) to enter **Active** mode: pointer movement, clicks, and scrolling are suppressed via a dedicated-thread `WH_MOUSE_LL` hook, while your touchpad becomes a tactile deck with a compact, flush, edge-to-edge **Windows 11 Acrylic** mirror that adapts to the colors behind it.

## Features

- **Raw Precision Touchpad input** — Parses `WM_INPUT` via `HidP_*` APIs with physical mm scaling (`Units` / `UnitsExp`), palm rejection (`Confidence = 0`), and multi-report hybrid/serial frame assembly.
- **Zero-stutter pointer suppression** — Dedicated `WH_MOUSE_LL` hook thread reading only volatile flags / `TickCount64` (never exceeds hook timeouts, always unhooks on exit or crash).
- **Edge sliders with tactile live knobs** — Continuous step emission per `stepMm` along vertical or horizontal axes, showing a crisp rail + filled bar + white knob while sliding.
- **Tap buttons & window controls** — Default layout:
  - **Left edge:** Brightness slider (`±5%`)
  - **Right edge:** Volume slider (`±3%`)
  - **Top bar:** Screenshot (`Win+Shift+S`, auto-hides overlay before capture) & Play/Pause
  - **Bottom bar:** Minimise (`Win+Down`), Maximise (`Win+Up`), Exit (`Alt+F4`)
- **`$1 Unistroke` shape gestures** — Limited ±30° rotation invariance so directional shapes stay distinct. Built-in templates (`circle` CW/CCW from 8 start points, `triangle`, `check`, `Z`, `L`) plus custom shape recording (3+ samples via mouse or touchpad).
- **Adaptive Windows 11 Acrylic overlay & HUD** — Headerless, click-through, non-activating (`WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`), excluded from screen captures (`WDA_EXCLUDEFROMCAPTURE`). Toggleable on/off; when disabled, flashes a brief **Active** HUD pill on activation.
- **Built-in actions** — `volume` (NAudio `IAudioEndpointVolume`), `brightness` (WMI `root\wmi` + DDC/CI fallback for external monitors), `launch` (with optional **focus & maximize if already running**, including `.lnk` shortcut resolution), `keys` (`SendInput` key chords), and `media` keys.
- **Visual Settings UI** — Drag/move/resize/split zones on a hardware-aspect-ratio pad preview, record custom shapes, tune thresholds, toggle Acrylic glass / overlay visibility, and capture shortcuts with an **interactive key chord recorder** (no manual typing required).
- **Safety controls** — Emergency disable hotkey **`Ctrl+Alt+Shift+T`** is always registered. Optional **Start with Windows** toggle (`HKCU\...\Run`, no elevation). Configs are versioned and written atomically to `%APPDATA%\TrackDeck\config.json` with automatic backup & default recovery on corruption.

## Architecture

| Project | Purpose |
| --- | --- |
| `TrackDeck.Core` | UI-free models, config store, hit testing, gesture state machine, `$1 Unistroke` recognizer |
| `TrackDeck.Windows` | Raw Input sink, HID parser, frame assembler, `WH_MOUSE_LL` hook, global hotkeys, actions |
| `TrackDeck.App` | WPF tray app, edge-to-edge Acrylic overlay, OSD HUD pill, dark Settings window |
| `TrackDeck.Tests` | xUnit tests covering frame assembly, HID unit math, recorded gesture replay, shapes, actions, and config recovery |

## Requirements

- Windows 10 or Windows 11 (x64)
- A **Precision Touchpad**
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (to build from source)

> **First-run tip:** Windows does not allow apps to block built-in OS multi-finger gestures. Open **Settings → Bluetooth & devices → Touchpad → Four-finger gestures** and set them to **Nothing** so four-finger tap toggles TrackDeck cleanly.

## Build & Run

```powershell
# Build solution
dotnet build TrackDeck.sln -c Debug

# Run unit tests (x64)
dotnet test TrackDeck.Tests\TrackDeck.Tests.csproj -c Debug -p:Platform=x64

# Run the app
dotnet run --project TrackDeck.App\TrackDeck.App.csproj -c Debug -p:Platform=x64
```

You can also double-click `Run-TrackDeck.cmd` (auto-detects `dotnet` on `PATH` or falls back to `D:\Program Files\dotnet`).

## Default Controls

| Action | Default |
| --- | --- |
| Toggle Active mode | Four-finger tap or `Ctrl+Alt+T` |
| Exit Active mode | Single tap in center, four-finger tap, `Esc`, or 10 s idle |
| Emergency disable (always on) | `Ctrl+Alt+Shift+T` |
| Open Settings | Tray icon → **Settings...** |

## Configuration

Stored at `%APPDATA%\TrackDeck\config.json`:

```json
{
  "version": 1,
  "activation": {
    "fourFingerTap": true,
    "idleTimeoutSec": 10,
    "edgesAlwaysOn": true,
    "toggleHotkey": "Ctrl+Alt+T"
  },
  "zones": [
    {
      "id": "vol",
      "label": "Volume",
      "rect": [0.88, 0.0, 0.12, 1.0],
      "priority": 1,
      "trigger": "Slide",
      "axis": "Vertical",
      "stepMm": 4,
      "up": { "type": "volume", "delta": 3 },
      "down": { "type": "volume", "delta": -3 }
    }
  ],
  "shapes": [
    {
      "name": "circle",
      "action": {
        "type": "launch",
        "target": "chrome.exe",
        "maximizeIfRunning": true
      }
    }
  ],
  "overlay": {
    "position": "bottom_center",
    "widthPx": 300,
    "opacity": 0.88,
    "showOnFourFingerTap": true,
    "liquidGlassUi": true
  }
}
```

## Known Limitations

- TrackDeck intentionally runs **without elevation** (`asInvoker`). Because of Windows UIPI, `SendInput` key chords cannot be delivered to elevated (Administrator) windows.
- `WH_MOUSE_LL` cannot identify which device produced a mouse event, so an external mouse is also suppressed while a touchpad contact is down in Active mode.
- Windows-reserved global shortcuts (such as `Win+Shift+S`) are intercepted by the OS before the key recorder receives them; type them in `config.json` or use the default Screenshot button.
- Non-Precision touchpads, drivers, multi-finger shapes, per-app profiles, and cloud sync are out of scope for v1.

## License

[MIT](LICENSE)
