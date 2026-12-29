# Build, test and publish

How to build Creality SPARKX Melody Studio, run its tests and prepare a release. To use the program, see the [README](../README.md).

You need Windows 10 or 11 and the .NET 8 SDK. The `.slnx` solution needs SDK 9.0.200 or later.

```powershell
dotnet build PrinterMelody.slnx -c Release -warnaserror
dotnet test PrinterMelody.slnx -c Release --collect:"XPlat Code Coverage" --results-directory artifacts/test-results
./build/coverage-gate.ps1 -Results artifacts/test-results -Minimum 60
./build/publish.ps1
```

The Release executable is built at:

```text
src\PrinterMelody.App\bin\Release\net8.0-windows\SparkXMelodyStudio.exe
```

The printer test needs no printer. `tests/printer-emulator/printer_emulator.py` is a small SSH server on `127.0.0.1` (Python and paramiko) that runs every command in the `sh` of Git for Windows or MSYS2, on a stand-in buzzer script that writes what it would play to a log. Like Dropbear on the printer it refuses commands over 9000 bytes and SHA-1 key signatures. The test installs, reads back, plays and restores sounds, calibrates from the temporary copy, adds and removes a sign-in key, checks the host-key and print-state safeguards, and cuts the connection in the middle of an installation. CI runs it after the unit tests; locally (Python 3.9+ and Git for Windows or MSYS2, the first run creates a Python environment in `artifacts/printer-emulator`):

```powershell
./tests/printer-emulator/run-tests.ps1
```

`build/publish.ps1` writes `artifacts/publish/SparkXMelodyStudio-<version>-win-x64.zip` and its `.sha256`. Set `SIGNING_CERT_BASE64` (a base64 `.pfx`) and `SIGNING_CERT_PASSWORD` to sign the executable with `signtool`; the GitHub workflow reads them from repository secrets of the same names. To publish a release, update `<Version>` in `PrinterMelody.App.csproj` and push a matching tag such as `v1.7.0`.

The pictures in `docs/screenshots` come from `build/docs-screenshots.ps1`, run after a Debug build. It opens the studio in its offline view (no printer, network or sound device, and an empty melody library), shows it off screen without taking the keyboard from the application in front, and saves what the studio draws: the main window in English and Italian, the sheet music, a live take in 3/4 and the guided tour. `build/docs-pdf.ps1` prints the quick guides `docs/quick-guide.md` and `docs/guida-rapida.md` to `docs/PrintMelody-Quick-guide.pdf` and `docs/PrintMelody-Guida-rapida.pdf` with Microsoft Edge in headless mode.
