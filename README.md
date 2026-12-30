# Creality SPARKX Melody Studio: change the start and end sounds of your 3D printer

[![Latest release](https://img.shields.io/github/v/release/tiadiff/Creality-PrintMelody)](https://github.com/tiadiff/Creality-PrintMelody/releases/latest)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6)
[![MIT license](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

The **Creality SPARKX i7** plays the same tune at the start and at the end of every print. This Windows program puts yours in its place. Compose it on a piano roll, hum it, or import a MIDI file or an old phone ringtone, hear how the buzzer of the printer will play it, and install it over your local network.

![Creality SPARKX Melody Studio: the Minuet in G in the piano roll, with the library of melodies on the left](docs/screenshots/studio-en.png)

**[Download](https://github.com/tiadiff/Creality-PrintMelody/releases/latest)** · [Quick start](#quick-start) · Guide: [English](docs/quick-guide.md) ([PDF](docs/PrintMelody-Quick-guide.pdf)), [italiano](docs/guida-rapida.md) ([PDF](docs/PrintMelody-Guida-rapida.pdf)) · [Changes](CHANGELOG.md)

> Unofficial community tool, not affiliated with or endorsed by Creality. It changes a system file of the printer: see [Before you install](#before-you-install).

## Features

- **Three sounds:** start of the print, end of the print and alert. Install one, or all of them together.
- **Many ways to a melody:** 42 ready tunes, the piano roll, a MIDI keyboard, the PC keyboard with a metronome, your voice, or a mood generator.
- **Import** from MIDI, RTTTL ringtones, ABC, MusicXML (MuseScore, Finale, Sibelius, Dorico), G-code `M300` and WAV recordings.
- **Export** to G-code `M300` for Marlin and Klipper printers, ABC, MusicXML, MIDI, WAV, and sheet music as PDF or PNG.
- **Hear it before installing.** The *Buzzer* preview imitates the printer, and a microphone can calibrate it on yours. A draft can also be played on the printer without being installed.
- **Quiet hours,** so that a print that ends at night wakes nobody.
- **English and Italian,** with the notes as C D E or Do Re Mi.

![Sheet music made by Melody Studio from a melody of the piano roll](docs/screenshots/sheet-music.png)

[Every function in detail](docs/features.md)

## Quick start

1. On the printer, turn on *Settings > Root access*. Printer and PC must be on the same network.
2. Download the ZIP from the [latest release](https://github.com/tiadiff/Creality-PrintMelody/releases/latest), extract it and start `SparkXMelodyStudio.exe`. There is nothing else to install.
3. Choose a melody from the library, or write one with **Draw**.
4. Leave the **IP** field empty: the studio [finds the printer](docs/network-discovery.md). Enter the SSH user and password of the printer.
5. Press **Install Slot**, then **Test** to hear it.

At the first connection the studio shows the SSH fingerprint of the printer. Check it before you confirm. The password is never saved.

## Before you install

- The original sounds are saved on the printer once, before the first change. `⋯` > *Restore* brings them back.
- Nothing is changed while a print is running or paused. The new file takes the place of the old one only after it has been checked.
- The melodies are in `/usr/bin/beep_sound.sh`, a system file of the printer. Changing it may affect your warranty.
- Tested on the SPARKX i7. Other Creality printers may use another script or another buzzer.
- The buzzer plays one note at a time, from C4 to C7. Chords become their top note.

[All the notes and limits](docs/notes-and-limits.md)

## How it works

The printer does not play audio files. The script `beep_sound.sh` drives a buzzer and contains three sequences of notes. The studio turns each note into the period of a square wave, writes a new script next to the old one, checks it with `sh -n`, and replaces the old one in a single step. The connection is SSH, and the state of the printer comes from Moonraker.

## Documentation

| | |
| :--- | :--- |
| [Quick guide](docs/quick-guide.md) · [Guida rapida](docs/guida-rapida.md) | The first melody, step by step |
| [Features in detail](docs/features.md) | What each function does |
| [Finding the printer](docs/network-discovery.md) | Discovery on the network and what to check if it fails |
| [Notes and limits](docs/notes-and-limits.md) | What is not supported, and what has been tested |
| [Build, test and publish](docs/development.md) | For developers |

## Build from source

You need Windows and the [.NET SDK](https://dotnet.microsoft.com/download), version 9.0.200 or later.

```powershell
git clone https://github.com/tiadiff/Creality-PrintMelody.git
cd Creality-PrintMelody
dotnet build PrinterMelody.slnx -c Release
dotnet test PrinterMelody.slnx -c Release
```

The tests do not need a printer. See [development](docs/development.md).

## Contributing

Have you tried it on another Creality printer, or do you have a melody to share? [Open an issue](https://github.com/tiadiff/Creality-PrintMelody/issues).

## More for the Creality SparkX i7

[**Awesome SparkX i7**](https://github.com/tiadiff/awesome-sparkx-i7) collects the tools, models and guides that everybody has made for this printer. These are mine:

| Project | What it is for |
| :--- | :--- |
| [CronoPrint](https://github.com/tiadiff/Creality-SparkX-CronoPrint) | Print history, costs, filament spools, statistics and maintenance |
| [Vision AI](https://github.com/tiadiff/Creality-Print-VisionAI) | Spaghetti detection and a sharper camera inside Creality Print |
| [Tray widget](https://github.com/tiadiff/creality-sparkx-widgety) | The state of the print next to the Windows clock |
| [Pen Plotter Studio](https://github.com/tiadiff/Creality-SparkX-PenPlotter) | Drawings on paper, with a pen beside the nozzle |
| [Creality Print optimizer](https://github.com/tiadiff/Creality-SparkX-Optimizer) | Fixes for slow startup, freezes and crashes of Creality Print 7.3 |
| [CAD and STL models](https://github.com/tiadiff/SPARKX-i7-CFS-Nano-CAD-Files) | The printer with and without CFS Nano, for FreeCAD and Blender |

## License

[MIT](LICENSE). Creality and SPARKX are trademarks of Shenzhen Creality 3D Technology Co., Ltd.
