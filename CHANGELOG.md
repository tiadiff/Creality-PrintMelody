# Changelog

## 2026-12-21
### Added
- Redesigned `PrinterMelody.App` into a dark-theme Piano Roll DAW (`PianoRollControl`, `Theme`, `MelodyPresets`) with clickable piano audition, drag move/resize, right-click delete, undo, transpose, presets, loop preview, playhead tracking, and monochrome UI with emerald accent (`#10B981`).
- Added multi-resolution `Resources/app.ico` and complete assembly metadata/properties (`SparkXMelodyStudio.exe`, version, title, product, description, author, copyright, license) in `PrinterMelody.App.csproj`.
- Added 15 verified iconic presets to `MelodyPresets.cs` and fixed timing/pitch accuracy of existing presets (22 total).
- Upgraded DAW with interactive draggable scrollbars, multi-select marquee, redo, copy/paste/duplicate, scale-guide highlighting, step-recording with PC keyboard piano, piezo sweet-spot marker, Soft/Piezo tone toggle, volume slider, Fit/Reverse/Stretch tools, WAV/SH export, owner-drawn dark dropdowns, and read-only Moonraker IP discovery (`DiscoveryHelper`).
- Added 3-slot Sound Pack studio tabs (`START`/`END`/`ALERT`), searchable preset library sidebar with mini pitch-contour sparklines, live oscilloscope waveform visualizer, ghost note placement preview, algorithmic mood melody generator, RTTTL importer, and drag-and-drop Standard MIDI File (`.mid`) importer.
- Added studio screenshot (`docs/screenshot.png`) prominently at the top of `README.md`.
- Added automatic executable-directory melody library (`AppContext.BaseDirectory` and `Melodies/` subfolder) with persistent save on import/load, `USER` filter pill, and right-click delete in `PresetBrowserControl`; renamed duplicate `Stop` transport button to `Rew`.
- Added 6-step interactive startup tutorial wizard (`TutorialWizard.cs`) that disables non-active sections, keeps the current section enabled for live exploration, supports closing via `X`/`Esc`/`Skip`, and can be replayed via `?`.
- Added 10 verified iconic presets (32 total) from Robson Couto / RTTTL references and verified/promoted `Take On Me` and `Megalovania` (full 4-phrase D-C-B-Bb riff) to `✓ OK`.
### Changed
- Merged `PrinterMelody.Core` into `src/PrinterMelody.App/Core` and updated `PrinterMelody.slnx` and `PrinterMelody.Tests.csproj`.
- Removed blue tint from dark palette so all grays in `Theme.cs` and `PianoRollControl.cs` are strictly neutral (`R == G == B`).
- Bumped version to v1.1.0 and updated README documentation for GitHub release.
- Reorganized `MainForm.cs` into a clean 4-zone studio layout with rounded labeled section cards (`PLAYBACK & AUDIO`, `COMPOSE & IMPORT`, `GRID`/`INPUT`/`TRANSFORM`/`VIEW`, `PRINTER CONNECTION`, `DEPLOY & TEST`) and centered 3-slot switcher.
- Bumped version to v1.2.0 and updated README documentation for GitHub release.
- Updated `docs/screenshot.png` to the new 4-zone studio layout.
- Bumped version to v1.2.1 for mnemonic, dropdown width, and README screenshot patch release.
### Fixed
- Corrected pitch and rhythmic timing bugs across `MelodyPresets.cs` (`Windows XP Startup`, `Megalovania`, `Mission Impossible`, `Pink Panther`, `Mario Flagpole Clear`, `Super Mario Intro`, `Print Complete`) and added fade-in/fade-out note envelopes in `Previewer.cs` to prevent popping/distortion.
- Cross-checked all 22 presets against published Arduino / Robson Couto references, fixed `Hedwig's Theme`, `Pink Panther`, `Nokia Classic`, `Super Mario Intro`, `Fur Elise`, and `Windows XP Startup`, and labeled verified entries with checkmark and uncertain/adapted ones with `(ATT)`.
- Disabled label mnemonics (`UseMnemonic = false`) on card headers, status bar, and wizard popup so `&` renders properly, widened `SNAP` dropdown to `68px`, and cleaned search placeholder text.
