![SnapLite Banner](assets/banner.png)

# SnapLite

A fast, lightweight, lossless screenshot tool for Windows 10 and Windows 11. It compiles to a single **97 KB** executable (`SnapLite.exe`) with zero installers, zero external dependencies, and **~1.2 MB** idle working set memory in the system tray.

---

## The Problem

Many screenshot tools feel heavier than they need to be:

- **High idle memory:** Tools built on heavy frameworks or full UI windows stay resident in memory all day, often holding 30 MB to 150 MB+ of RAM just to wait for a shortcut.
- **Duplicate copies:** Launching the app twice can leave multiple background processes running and fighting over the same keyboard shortcut.
- **Slow capture start:** Waiting for window animations or fixed timers adds noticeable lag after pressing your shortcut.
- **Laggy drag overlay:** Redrawing the entire screen (for example 1920x1080 or 4K) on every mouse movement wastes CPU and causes stutter on high-refresh monitors.
- **Unwanted startup popups:** Auto-starting a normal window pops up on screen every time Windows turns on.

SnapLite solves all of these in one self-contained C# file (`SnapLite.cs`).

---

## How It Works

### 1. Headless Background Host (`--background`)
When SnapLite runs silently in the tray (or when you close its window), it does **not** keep any UI forms, buttons, or fonts alive.
- A tiny invisible Win32 message window (`NativeWindow` under `HWND_MESSAGE`) stays resident to listen for your global hotkey (`RegisterHotKey` with `MOD_NOREPEAT`).
- A single `NotifyIcon` sits in your system tray with a quick dark context menu.
- The main dashboard (`MainForm`) is created only when you open it and is completely disposed when you close or hide it back to the tray.

### 2. Memory Management & Single Instance
- **Working set trimming:** After startup in background mode, after closing `MainForm`, and after each capture completes, SnapLite clears WinForms cached graphics buffers (`BufferedGraphicsManager.Current.Invalidate()`), runs garbage collection on disposed capture bitmaps, and trims unused pages via `SetProcessWorkingSetSize(-1, -1)`.
- **Single-instance guard:** A Windows `Mutex` (`Local\SnapLite_SingleInstance_v2`) stops duplicate copies from starting. Running `SnapLite.exe` again simply opens the existing window (or triggers capture if passed `--capture`).

### 3. Fast Capture & Dirty-Region Overlay
- **Native DPI accuracy:** Enables `PER_MONITOR_AWARE_V2` at startup so captures match physical pixels 1:1 with no scaling blur.
- **Zero-delay hotkey trigger:** When the dashboard window is already hidden, pressing your shortcut starts capturing immediately (**0 ms** artificial delay). When the dashboard is open and set to hide, DWM fade transitions are disabled (`DWMWA_TRANSITIONS_FORCEDISABLED`) and `DwmFlush()` clears the window in ~30 ms.
- **Fast pixel blitting:** Virtual screen capture uses `PixelFormat.Format32bppPArgb` with `CompositingMode.SourceCopy` for fast screen blitting.
- **Dirty-region repainting:** While dragging a selection box, `RegionOverlay` invalidates only the changed area (`prev ^ cur`), the thin border/corner strips, and the size pill instead of repainting the entire screen every frame.

### 4. Zero-Disk Clipboard or Lossless PNG
- **Clipboard (default):** Copies both a standard bitmap image and a lossless `"PNG"` stream to the Windows clipboard, writing nothing to disk.
- **PNG File:** Opens a Save dialog to write a lossless `.png`.
- **Preview:** Shows a clean dark preview window with `Copy` (`Ctrl+C`), `Save PNG` (`Ctrl+S`), and `Retake`.

---

## Memory & Speed Summary

Measured on Windows 11 (1536x864 display):

| Metric | Older Version | Current SnapLite |
| :--- | :--- | :--- |
| Idle tray memory (Working Set) | ~31 - 37 MB per copy | **~1.2 MB** (`--background`) |
| Memory after closing dashboard | ~31 - 37 MB | **~1.3 MB** |
| Duplicate launch behavior | Spawns extra 30+ MB processes | Single instance (reuses existing) |
| Background hotkey wait delay | 180 ms fixed timer | **0 ms** |
| Virtual screen capture (`1536x864`) | - | **~41 ms** |
| Executable size | ~21 KB (no custom icon) | **97 KB** (`99,328` bytes, with multi-res icon) |

---

## Features

- **Capture Modes:** Select Region, Active Window (via `DwmGetWindowAttribute` extended frame bounds), and Full Screen.
- **Custom Global Shortcut:** Click the shortcut box under **SHORTCUT & STARTUP** to record your own key combination (`Ctrl`, `Shift`, `Alt`, `Win`, `F1`-`F12`, `PrtSc`). Click the mode pill (`Region` / `Full` / `Window`) to pick what the shortcut captures.
- **Start Hidden with Windows:** Flip **Start hidden with Windows** ON inside SnapLite to load quietly in the system tray at login with no popup window.
- **Persistent Settings:** Saves destination mode, hotkey, capture mode, and hide preference in `HKCU\Software\SnapLite`.

---

## Quick Start

1. Download **`SnapLite.exe`** from this repository (move it to a permanent folder like `C:\Users\<YourName>\Apps\SnapLite.exe` if you plan to enable startup).
2. Double-click `SnapLite.exe` to open the dashboard.
3. Turn on **Start hidden with Windows** if you want it ready in the tray whenever Windows starts.
4. Press `Ctrl + Shift + S` (or your custom shortcut) anytime to capture.

### Command-Line Flags

| Flag | Behavior |
| :--- | :--- |
| `--background` | Starts hidden in the system tray with no popup window (used for Windows startup). |
| `--capture` | Triggers a capture immediately (or asks the running instance to capture). |

---

## Repository Files

- `SnapLite.exe` - Pre-built single-file Windows binary (`99,328` bytes) with embedded icon.
- `SnapLite.cs` - Full single-file C# source code.
- `SnapLite.ico` - Multi-resolution application icon (`16`, `24`, `32`, `48`, `64`, `256`).
- `assets/banner.png` - Project banner.

---

## Build from Source

Requires only built-in Windows `.NET Framework 4.x` (`csc.exe`, nothing extra to install):

```bat
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /optimize+ /win32icon:SnapLite.ico /out:SnapLite.exe SnapLite.cs
```

You can also compile `SnapLite.cs` standalone without `/win32icon:SnapLite.ico` (a vector icon renderer is built directly into the code).
