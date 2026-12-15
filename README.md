# Soundpad (Windows Desktop Soundboard)

A lightweight, native Windows soundboard application built in C# (.NET Framework) with zero external dependencies.

## Quick Start
1. Double-click **`Soundpad.exe`** to launch the app.
2. On first launch, 4 starter sounds are automatically created in `sounds/` with hotkeys `F1`–`F4`.
3. Double-click any sound (or press its hotkey) to play it!
4. Press **`Esc`** (or click **Stop All**) to immediately stop playback.

## Features
- **Supports MP3, WAV, M4A, WMA, AAC, FLAC** (decoded via Windows Media Foundation).
- **Dual Output Routing**: Play sounds simultaneously to your **Speakers/Headphones** AND a **Virtual Mic / 2nd Output** (e.g., VB-CABLE `CABLE Input`) so friends in Discord or games hear them too.
- **Global Hotkeys**: Assign any key or combo (`F1`–`F12`, `NumPad1`, `Ctrl+1`, etc.) that works even while gaming or in Discord.
- **Built-in Mic Recorder**: Record clips directly from your microphone into `sounds/` as `.wav`.
- **Drag & Drop + Search + Per-Sound Volume + Overlap Mode**.

## Rebuilding
Run `build.bat` to recompile `Soundpad.exe` from `src/`.
