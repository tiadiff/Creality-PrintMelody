# PrintMelody 1.7 · Quick guide

*Creality SPARKX Melody Studio* composes the three sounds of the **Creality SPARKX i7** printer (print start, print end and alert), plays them on your PC and installs them on the printer over the local network in place of the stock melodies. It is a community tool, not affiliated with or endorsed by Creality.

![The studio in English: Minuet in G in 3/4, with its bars on the ruler and the note names on the keys](screenshots/studio-en.png)

## What you need

- 64-bit Windows 10 or 11. The release ZIP holds everything: extract `SparkXMelodyStudio.exe` and run it, with no .NET to install.
- A SPARKX i7 with root access turned on (*Settings > Root access* on the printer's screen), on the same local network as the PC.
- Optional: a microphone, to hum a melody or calibrate the *Buzzer* preview, and a MIDI keyboard.

## First start

On first start a **guided tour** of 19 steps in six chapters begins: the studio dims except the part being explained, which stays usable. Start it again from **?** → *Studio tour*. The same **?** menu sets the language (as Windows, English or Italiano) and the note names (C D E or Do Re Mi). Your work saves itself and **Ctrl+Z** undoes every step.

## Three slots, three sounds

The **START · M1**, **END · M2** and **ALERT · M3** tabs at the top are the printer's three sounds; each shows the length and a miniature of its melody, with an asterisk when it has changes not saved to a file. **Ctrl+1**, **Ctrl+2** and **Ctrl+3** switch between slots, and each slot has its own undo history.

## Composing

- **Library**: 42 built-in melodies plus your own files. ✓ marks tunes checked note for note against a published transcription, with most of their notes in the buzzer's loudest octave, C5–C6; a tag such as "3/4" or "6/8" next to the name gives its time signature. Point at a melody to see its tempo, length, pickup and range; type a time signature such as 6/8 in the search box to list the tunes written in it. The round button and **Preview** only play the melody; a double-click or **Load slot** copies it into the active slot, and **Ctrl+Z** takes it out again.
- **Draw** (F2) places notes and stretches them, **Select** (F3) picks several, **Slice** (F4) splits them. **GRID** sets the step; the scale with **Lock** keeps new notes in the chosen key.
- **Play** (or Space) plays the slot; **Loop** repeats it, **Click** (Ctrl+M) turns the metronome on, **BPM** and **Tap** set the tempo.
- The button next to **Tap** shows the slot's **time signature**, for example "3/4 ▾". Click it to choose 2/4, 3/4, 4/4, 5/4, 6/8, 9/8, 12/8, 3/8 or 2/2, or a **pickup** in half beats for tunes that start before the first downbeat. Grid, ruler, clock, metronome, sheet music and exports follow the bars; every choice undoes with **Ctrl+Z**.
- The sound button switches from **Soft** to **Piezo** to **Buzzer**: *Buzzer* models the printer's buzzer and can be calibrated with a microphone (`⋯` → *Calibrate the Buzzer preview with a microphone…*).
- **Ctrl+K** opens the quick actions, **F1** the full list of shortcuts.

## Other ways to create: the Create menu

- *Record live with the metronome…*: after a count-in of whole bars in the slot's time signature (3 clicks in 3/4, 4 in 4/4, the first one higher) you play on the PC keys Z–M and Q–I or on a MIDI keyboard, for up to 60 seconds. Notes played during the count-in become the pickup; after **Stop** you can change the grid without playing again.
- *Hum or whistle a melody…*: up to 15 seconds from the microphone, one note at a time, written in the slot's time signature.
- *Extract melody from WAV…*: mark 0.5 to 15 seconds on the waveform and compare the audio with the notes found; when the passage has a steady beat, the window suggests a BPM and a grid.
- Import MIDI, MusicXML, ABC, RTTTL and G-code M300, also by dropping the file on the window. *Variation of this slot · same rhythm* changes a few inner notes and keeps the rhythm and the bars.

## Sheet music and exports

**Export** → *Sheet music…* shows the slot on the staff, in its time signature and with its pickup bar if it has one, with the note names underneath. The key signature after the clef is the one that leaves the fewest signs to read; other black keys usually take a sharp when the next note is a semitone higher and a flat when it is a semitone lower. **Listen** follows the notes as they play, **Save as…** creates a PNG or a PDF and **Print…** sends it to a Windows printer. The same **Export** menu saves MIDI, MusicXML, ABC, RTTTL, G-code M300 for Marlin or Klipper printers, the shell script and WAV: *WAV with editable notes…* keeps notes, rests, BPM and time signature, so the studio opens it again exactly.

## Installing on the printer

1. Leave **IP** empty for automatic discovery, or use **Find** or type the address. Enter **USER** (root) and **PASS**, or sign in with a key instead (`⋯` → *Sign in with a key instead of the password…*). On the first connection, check the printer's SSH fingerprint before you confirm.
2. **Install Slot** sends the active slot, **Install Pack** every slot that is not empty; an empty slot leaves that printer sound as it is. Before the first change the studio backs up the original script to `/mnt/UDISK/audio_backup/beep_sound.sh.orig`.
3. **Test** plays the installed sound; **Shift+click** on **Test** plays your draft without installing it. **Read** shows what is on the printer and can bring it back into the editor.
4. Every operation is blocked during a print. `⋯` → *Restore the original Creality sounds…* puts the stock script back.

The `⋯` menu also holds the **Quiet hours** (the installed sounds stay silent in the hours you choose; **Test** still plays them), *Alert me on this PC when a print ends* and the *Install history*.

## Good practice

- Notes under 10 ms cannot be installed and the editor shows them in amber; under 40 ms they sound like clicks. The buzzer is loudest between C5 and C6 (*Centre in sweet spot* moves the melody there), and sounds longer than 15 seconds can become tiring.
- The password is never saved nor sent during discovery, and the operation log (**?** → *Open the operation log*) holds no password.
- Every printer action checks the print state first and stops when a print is running or paused.

## Main shortcuts

| Keys | Action |
| --- | --- |
| Space | Play or pause |
| Ctrl+Z · Ctrl+Y | Undo · redo |
| Ctrl+1 · Ctrl+2 · Ctrl+3 | START · END · ALERT slot |
| Ctrl+O · Ctrl+S | Open · save a melody |
| Ctrl+Shift+O · Ctrl+Shift+S | Open · save the sound pack of the three slots |
| F2 · F3 · F4 | Draw · Select · Slice |
| Up · Down (with Shift: an octave) | Transpose the selection |
| Ctrl+M | Metronome |
| Shift+F | Fit the view to the whole score |
| Ctrl+K · F1 | Quick actions · shortcuts |
