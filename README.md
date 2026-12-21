# Creality SPARKX Melody Studio

A dark-theme **Piano Roll DAW** for composing custom start/end/alert melodies for the **Creality SPARKX i7** 3D printer and installing them over SSH, replacing the stock buzzer tunes. Includes a 3-slot Sound Pack editor, searchable preset library with sparklines, live oscilloscope, MIDI/RTTTL import, algorithmic mood generator, and instant note auditioning.

![Creality SparkX Melody Studio](docs/screenshot.png)

> Unofficial community tool. Not affiliated with or endorsed by Creality.

## What's New in v1.2.0

- **Structured 4-Zone Studio Layout:** Dedicated global header with centered 3-slot Sound Pack tabs (`START · M1`, `END · M2`, `ALERT · M3`), left Melody Library sidebar, Playback & Audio card (with live oscilloscope, Soft/Piezo tone toggle, and volume slider), Compose & Import card, unified Piano Roll card (`GRID`, `INPUT`, `TRANSFORM`, `VIEW`), and dedicated Printer Connection / Deploy deck.
- **Persistent Exe-Directory Melody Library:** Automatically scans the executable folder and `Melodies\` subfolder for `.json`, `.mid`, and `.midi` files. Imported melodies (`Open`, `MIDI`, `RTTTL`, drag-and-drop) are saved permanently to `Melodies\` with a `USER` filter pill and right-click delete.
- **32 Built-In Presets (29 Verified):** Added 10 new iconic melodies (`Game of Thrones`, `Pirates of the Caribbean`, `Star Wars Main Theme`, `Zelda Main Theme`, `Cantina Band`, `Mii Channel Theme`, `Never Gonna Give You Up`, `Doom E1M1`, `The Simpsons`, `Green Hill Zone`) and verified/promoted `Take On Me` and `Megalovania` (full 4-phrase D-C-B-Bb riff).
- **Live Oscilloscope, MIDI/RTTTL Import & Mood Generator:** Real-time waveform trace synced to playback, pure-C# Standard MIDI File (`.mid`) lead-line importer with drag-and-drop, RTTTL ringtone importer, and algorithmic mood melody generator (`Triumph`, `Retro 8b`, `Sci-Fi`, `Alert`, `Calm`, `Playful`).
- **Advanced Piano Roll DAW Tools:** Draggable scrollbars, multi-select marquee (`Shift+drag`), Redo (`Ctrl+Y`), Copy/Paste/Duplicate, Scale Guide highlighting, Piezo sweet-spot stripe (`C5-C6`), ghost placement preview, step-recording with PC keyboard piano (`Z-M`, `Q-I`), Reverse/Stretch (`÷2`/`×2`), Fit, WAV/SH export, and read-only Moonraker IP discovery (`Find`).
- **Interactive Startup Tutorial Wizard:** 6-step wizard on launch that disables non-focused sections, leaves the active container enabled for live exploration, supports closing via `X`/`Esc`/`Skip`, and can be replayed via `?`.

## What's New in v1.1.0

- **Dark Piano Roll DAW:** Replaced the legacy note list with a custom-drawn, double-buffered monophonic piano roll (`C4`-`C7`) with clickable piano keys, click-to-place notes, drag-to-move, drag-edge-to-resize, right-click delete, live playhead, undo stack (60 steps), loop mode, transpose, and dark native Windows titlebar.
- **Strict Neutral Dark Palette:** Pure monochrome grays (`R == G == B`) with a single emerald accent (`#10B981`).
- **22 Built-In Presets:** Verified iconic melodies cross-checked against published sheet-music and Arduino `tone()` references (marked with a checkmark), plus adapted/conflicting melodies explicitly flagged with `(ATT)`.
- **Cleaner Audio Preview:** Added 3 ms fade-in / 6 ms fade-out envelopes per note to prevent square-wave clicks and popping, plus instant auditioning while clicking keys or dragging notes.
- **Unified Project & Metadata:** Merged `PrinterMelody.Core` into `src/PrinterMelody.App/Core`, added multi-resolution `Resources/app.ico`, and populated complete assembly metadata (`SparkXMelodyStudio.exe`).

## How it works

The printer does not play audio files for these sounds. `/usr/bin/beep_sound.sh` drives a PWM buzzer and contains three tunes (`mode1_sequence` start, `mode2_sequence` end, `mode3_sequence` alert). Creality SPARKX Melody Studio:

1. lets you compose melodies visually on the Piano Roll (or pick a preset);
2. converts them to PWM `period` / `duty_cycle` values (`period = 1e9 / frequency`, 50% duty);
3. backs up the stock script once to `/mnt/UDISK/audio_backup/beep_sound.sh.orig`;
4. patches the selected mode functions, checks syntax with `sh -n`, and installs safely.

## Requirements

- Windows 10/11 (64-bit), .NET 8 SDK
- Printer with root access enabled (SPARKX i7: *Settings > Root access*)

## Build and test

```powershell
dotnet build -c Release
dotnet test -c Release
```

The Release executable is built at:

```text
src\PrinterMelody.App\bin\Release\net8.0-windows\SparkXMelodyStudio.exe
```

## Usage & Shortcuts

1. Click on the piano roll grid to place notes, drag the body to move, drag the right edge to resize, or right-click to delete.
2. Click piano keys on the left to audition pitches, or select a melody from **PRESET**.
3. Use `Space` to Play/Pause, `Ctrl+Z` to Undo, `Delete`/`Backspace` to remove the selected note, `Up`/`Down` to transpose (`Shift` for the whole melody), `Ctrl+S`/`Ctrl+O` to save/open `.json`.
4. Enter the printer IP, user, and password, toggle target modes (`Start print`, `End print`, `Alert`), then click **Install to Printer**.
5. **Test** plays the first selected mode on the printer. **Restore** reverts to the original backup.

All printer actions (`Install`, `Test`, `Restore`) automatically refuse to run while a print is active (checked via Moonraker). The password is never stored.

## Notes and limits

- The buzzer plays one note at a time, so only monophonic melodies are supported (overlapping edits are automatically trimmed).
- Modifying `/usr/bin/beep_sound.sh` edits a system file on your printer and may affect your warranty. Use at your own risk.
- Only tested on the Creality SPARKX i7; other Creality models may use a different script or PWM channel.

## License

MIT
