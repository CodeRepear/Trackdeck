# TrackDeck: implementation spec

## 0. Instructions for the coding AI
- Build in the milestone order in section 11. Do not start a milestone until the previous one passes its acceptance test.
- Do not guess Win32 signatures or HID usages. Verify them against Microsoft Learn.
- Keep recognition logic in a UI-free library with unit tests.
- If a Windows limitation blocks a requirement, say so instead of faking it.

## 1. Goal
A Windows 10/11 tray app that turns a Precision Touchpad into a configurable control surface: edge sliders, tap buttons and drawn shapes, with a translucent on-screen mirror of the pad.

## 2. Stack
- C#, .NET 10, x64.
- WPF for the overlay and settings window. One UI framework, and simple transparent windows.
- P/Invoke for Raw Input, HID parsing, low-level hooks and `SendInput`.
- NAudio (volume), `System.Management` (brightness), `System.Text.Json` (config), xUnit.

```
TrackDeck.Core     models, hit testing, gesture state machine, shape recognizer
TrackDeck.Windows  raw input, hooks, actions
TrackDeck.App      tray, overlay, settings
TrackDeck.Tests
```

## 3. Touch input
- `RegisterRawInputDevices`: usage page `0x0D`, usage `0x05`, flags `RIDEV_INPUTSINK | RIDEV_DEVNOTIFY`.
- Parse `WM_INPUT` with `HidP_GetCaps`, `HidP_GetValueCaps`, `HidP_GetUsageValue`, `HidP_GetUsages`.
- Digitizer page `0x0D`: Contact ID `0x51`, Tip Switch `0x42`, Confidence `0x47`, Contact Count `0x54`, Scan Time `0x56`.
- Generic Desktop page `0x01`: X `0x30`, Y `0x31`.
- Each finger is a separate link collection. In hybrid mode a frame spans several reports: the first carries the contact count and the rest carry 0. Assemble the full frame before processing.
- Ignore contacts with Confidence = 0 (palm).
- Normalize X/Y to 0..1. Use the physical ranges and units to get the pad's size in mm, so shapes are not distorted by aspect ratio.

## 4. Modes
| State | Behavior |
|---|---|
| Normal | Touchpad works as usual |
| Active | Zones and drawing are live; cursor, clicks and scroll from the pad are suppressed |

- Enter: four-finger tap (under 250 ms, each finger moves under 3 mm). Also a configurable hotkey.
- Exit: single-finger tap in the free middle area, four-finger tap, `Esc`, or 10 s idle (configurable).
- Option `edgesAlwaysOn` (default false): edge sliders work in Normal state, but only if the finger **lands** in the zone and moves along its axis.
- Emergency disable, always registered: `Ctrl+Alt+Shift+T`.

## 5. Suppressing normal pointer input
- Raw Input only observes. Use `WH_MOUSE_LL` and return 1 for move, button and wheel events while the state is Active and a pad contact is down (plus 100 ms after lift).
- Run the hook on a dedicated thread with a message loop. The callback only reads a volatile flag, so it never exceeds the hook timeout.
- The hook cannot identify the source device, so a real mouse is also blocked while the pad is touched. This is accepted.
- Some event leakage is possible because the two streams are not synchronized. Measure it in milestone 1.
- Unhook on exit and on unhandled exceptions.
- The app does not block Windows' own multi-finger gestures. On first run, tell the user to set four-finger gestures to "Nothing" in Touchpad settings.

## 6. Zones
A zone is a rectangle in normalized pad coordinates with one trigger type.

- `slide`: axis `vertical` or `horizontal`; emits one step per `stepMm` of travel, with separate actions for each direction.
- `tap`: press and release under 250 ms with under 3 mm movement.
- Any space not covered by a zone is the draw area.

Rules:
- A gesture belongs to the zone where it started, even if the finger leaves it.
- Zones have a `priority`. Where slide zones overlap (corners), pick the one whose axis matches the first 3 mm of movement.
- The settings UI lets the user add, delete, move, resize and split zones (into N equal parts) by dragging on a pad preview.
- Default: left edge = brightness, right edge = volume (12% wide), top edge split into two tap buttons (screenshot, play/pause).

## 7. Shape gestures
- One finger starting in the draw area while Active. The stroke ends on lift.
- Recognizer: the $1 Unistroke algorithm with rotation invariance limited to ±30°, so arrows in different directions stay distinct.
- Built-in templates: circle, triangle, check, Z, L. Generate circle templates in both directions from 8 start points.
- Users can record custom shapes (at least 3 samples each).
- Accept a match only if score ≥ 0.80 (configurable) and stroke length ≥ 20 mm. Otherwise show "No match" and do nothing.

## 8. Actions
| Type | Implementation |
|---|---|
| `volume` | `IAudioEndpointVolume`, step in percent |
| `brightness` | WMI `root\wmi`, `WmiMonitorBrightnessMethods`; DDC/CI `SetMonitorBrightness` for external monitors |
| `launch` | `Process.Start` with `UseShellExecute = true` |
| `keys` | `SendInput` key chord (screenshot = `Win+Shift+S`) |
| `media` | play/pause, next, previous virtual keys |

Actions implement `IAction.Execute()` and run off the input thread. An unsupported action (no brightness control) shows a message in the overlay. Without elevation, input cannot be sent to elevated windows; document this and do not auto-elevate.

## 9. Overlay
- Borderless, topmost, translucent; styles `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`.
- Never takes focus or mouse input.
- Same aspect ratio as the pad, per-monitor DPI aware, on the monitor holding the cursor.
- Shows zones with labels, the active zone highlighted, finger dots, the stroke trail, and the result ("Volume 64%", "Circle: Chrome").
- Visible while Active; fades out on exit. Position, size and opacity are configurable.

## 10. Config
Stored at `%APPDATA%\TrackDeck\config.json`, versioned, written atomically, with defaults restored if it is corrupt (keep a backup).

```json
{
  "version": 1,
  "activation": { "fourFingerTap": true, "idleTimeoutSec": 10, "edgesAlwaysOn": false },
  "zones": [
    { "id": "vol", "rect": [0.88, 0.0, 0.12, 1.0], "priority": 1,
      "trigger": "slide", "axis": "vertical", "stepMm": 4,
      "up": { "type": "volume", "delta": 3 },
      "down": { "type": "volume", "delta": -3 } },
    { "id": "shot", "rect": [0.12, 0.0, 0.38, 0.12], "priority": 2,
      "trigger": "tap", "action": { "type": "keys", "chord": "Win+Shift+S" } }
  ],
  "shapes": [
    { "name": "circle", "action": { "type": "launch", "target": "chrome.exe" } }
  ]
}
```
`rect` is `[x, y, width, height]`.

## 11. Milestones
1. **Spike:** console app printing contacts per frame, plus the hook. Pass: correct IDs and coordinates for 4 fingers, and the cursor stays still while suppression is on. **Stop and report if suppression also stops the raw touch data.**
2. **Core:** state machine, hit testing, slide and tap. Pass: unit tests replaying recorded frames.
3. **Actions + tray app.** Pass: default edges and buttons work on real hardware.
4. **Overlay.** Pass: live fingers shown; focus never leaves the current app.
5. **Shapes.** Pass: at least 18 of 20 circles recognized, and no action on random scribbles.
6. **Settings UI.** Pass: split the top zone, reassign it, restart, and the change persists.

## 12. Out of scope for v1
Drivers, non-Precision touchpads, multi-finger shapes, per-app profiles, cloud sync.
