"""A local stand-in for the SSH side of a Creality SPARKX i7, for PrintMelody's integration test.

It listens on 127.0.0.1 only and never contacts a printer. Commands run in a real POSIX shell
(Git for Windows or MSYS2), with the printer paths PrintMelody uses mapped into a scratch folder:

    /usr/bin/beep_sound.sh   -> <state>/fs/usr/bin/beep_sound.sh   a stand-in buzzer script
    /mnt/UDISK               -> <state>/fs/mnt/UDISK               where the original is backed up
    /tmp/printmelody-test-   -> <state>/fs/tmp/printmelody-test-   calibration copies
    $HOME of root            -> <state>/fs/root                    .ssh/authorized_keys

The stand-in script writes what the buzzer would play to $HOME/played.log instead of driving the
PWM output, and its sleep only writes the pause down, so a melody "plays" at once. While
<state>/control/real-sleep exists it also waits out every pause, as long as on the printer.

Sign-in, like Dropbear on the printer: user root with a random password, or a key listed in
$HOME/.ssh/authorized_keys, signed with rsa-sha2-256 (a recent Dropbear refuses SHA-1 ssh-rsa and
has no rsa-sha2-512). Commands longer than 9000 bytes are refused, as Dropbear does.
While <state>/control/refuse-keys exists every key is refused (a printer that reads its keys
from somewhere else). When <state>/control/drop-at holds a number N, N more commands run and
the connection is then cut at the next one, like a Wi-Fi link that fails.
When <state>/control/clock holds a time as HH:MM, that is the printer's clock: "date +%H" and
"date +%H:%M" answer with it (other formats are the real date), for the quiet hours.

    python printer_emulator.py --state <folder> [--sh <sh.exe>] [--lifetime <seconds>] [--parent-pid <pid>]

When ready it writes <state>/emulator.json (port, password, host key as SSH.NET shows it: SHA-256
in base64 without padding, and the folders above) and deletes it when it stops. Every start
begins with a fresh stand-in printer.
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import hmac
import json
import logging
import os
import re
import secrets
import shutil
import socket
import subprocess
import sys
import threading
import time
import uuid
from pathlib import Path

import paramiko
import paramiko.transport
from paramiko.auth_handler import AuthHandler

USER = "root"
MAX_COMMAND_BYTES = 9000
COMMAND_TIMEOUT_SECONDS = 120
# The emulator may run without a console (pythonw): never open a console window per command.
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)

STOCK_SCRIPT = """#!/bin/sh
# PrintMelody printer emulator: a stand-in for the buzzer script of the SPARKX i7.
# play and sleep write to $HOME/played.log instead of driving the PWM buzzer; sleep waits only
# when the emulator asks for real time (EMULATOR_REAL_SLEEP).
PWM_PATH="$HOME/pwm"
LOG="$HOME/played.log"
mkdir -p "$PWM_PATH"

sleep()
{
    echo "sleep $1" >> "$LOG"
    if [ -n "$EMULATOR_REAL_SLEEP" ]; then
        command sleep "$1"
    fi
}

play()
{
    echo "$1" > "$PWM_PATH/period"
    echo "$2" > "$PWM_PATH/duty_cycle"
    echo 1 > "$PWM_PATH/enable"
    echo "tone $1 $2 $3" >> "$LOG"
    if [ -n "$EMULATOR_REAL_SLEEP" ]; then
        command sleep "$3"
    fi
}

mode1_sequence()
{
    play 1911128 955564 0.12
    sleep 0.04
    play 1516875 758437 0.12
    sleep 0.04
    play 1275526 637763 0.24
}

mode2_sequence()
{
    play 1275526 637763 0.12
    sleep 0.04
    play 1516875 758437 0.12
    sleep 0.04
    play 1911128 955564 0.24
}

mode3_sequence()
{
    play 1012384 506192 0.1
    sleep 0.1
    play 1012384 506192 0.1
    sleep 0.1
    play 1012384 506192 0.1
}

echo "mode $1" >> "$LOG"
case "$1" in
    1) mode1_sequence ;;
    2) mode2_sequence ;;
    3) mode3_sequence ;;
    *) echo "usage: beep_sound.sh 1|2|3" >&2; exit 2 ;;
esac
echo 0 > "$PWM_PATH/enable"
"""

# Put first on PATH while <control>/clock exists: the stand-in printer's clock.
CLOCK_SHIM = """#!/bin/sh
# PrintMelody printer emulator: date answers with the time written in <control>/clock (HH:MM).
clock=$(cat "$EMULATOR_CLOCK")
case "$1" in
    +%H) echo "${clock%%:*}" ;;
    +%H:%M) echo "$clock" ;;
    *) exec /usr/bin/date "$@" ;;
esac
"""

SAFE_POSIX_PATH = re.compile(r"^[A-Za-z0-9/._-]+$")

log = logging.getLogger("printer-emulator")


def find_shell(explicit: str | None) -> Path:
    candidates = [
        explicit,
        os.environ.get("PRINTMELODY_SH"),
        r"C:\Program Files\Git\usr\bin\sh.exe",
        r"C:\msys64\usr\bin\sh.exe",
        r"C:\devkitPro\msys2\usr\bin\sh.exe",
    ]
    for candidate in candidates:
        if candidate and Path(candidate).is_file() and (Path(candidate).parent / "cygpath.exe").is_file():
            return Path(candidate)
    raise SystemExit("No POSIX sh found. Install Git for Windows or MSYS2, or pass --sh <path to sh.exe>.")


class Emulator:
    def __init__(self, state: Path, shell: Path):
        self.state = state
        self.shell = shell
        self.fs = state / "fs"
        self.home = self.fs / "root"
        self.control = state / "control"
        self.exec_dir = state / "exec"
        self.temp_dir = state / "shell-tmp"
        self.info_path = state / "emulator.json"
        self.stock_copy = state / "stock-beep_sound.sh"
        self.clock_bin = state / "clock-bin"
        self.password = secrets.token_urlsafe(18)
        self.host_key = paramiko.RSAKey.generate(2048)
        self.stopping = threading.Event()
        self.drop_lock = threading.Lock()
        self.listener: socket.socket | None = None

        self.reset_printer()
        posix_fs = self.posix(self.fs)
        if not SAFE_POSIX_PATH.match(posix_fs):
            raise SystemExit(f"The state folder must not contain spaces or shell characters: {posix_fs}")
        self.posix_exec = self.posix(self.exec_dir)
        self.posix_clock = self.posix(self.control / "clock")
        self.mapping = {
            "/usr/bin/beep_sound.sh": f"{posix_fs}/usr/bin/beep_sound.sh",
            "/mnt/UDISK": f"{posix_fs}/mnt/UDISK",
            "/tmp/printmelody-test-": f"{posix_fs}/tmp/printmelody-test-",
        }
        self.mapping_pattern = re.compile("|".join(re.escape(path) for path in self.mapping))
        system_root = os.environ.get("SYSTEMROOT", r"C:\Windows")
        self.environment = {
            "HOME": str(self.home),
            "PATH": os.pathsep.join([str(self.shell.parent), str(Path(system_root) / "System32")]),
            "TMPDIR": str(self.temp_dir),
            "TMP": str(self.temp_dir),
            "TEMP": str(self.temp_dir),
            "SYSTEMROOT": system_root,
            "WINDIR": os.environ.get("WINDIR", system_root),
            "LANG": "C.UTF-8",
            "USER": USER,
            "LOGNAME": USER,
        }

    @property
    def host_key_fingerprint(self) -> str:
        digest = hashlib.sha256(self.host_key.asbytes()).digest()
        return base64.b64encode(digest).decode("ascii").rstrip("=")

    def posix(self, path: Path) -> str:
        cygpath = self.shell.parent / "cygpath.exe"
        converted = subprocess.run(
            [str(cygpath), "-u", str(path)],
            check=True,
            capture_output=True,
            text=True,
            creationflags=NO_WINDOW,
        )
        return converted.stdout.strip()

    def reset_printer(self) -> None:
        shutil.rmtree(self.fs, ignore_errors=True)
        shutil.rmtree(self.control, ignore_errors=True)
        for folder in [
            self.fs / "usr" / "bin",
            self.fs / "mnt" / "UDISK",
            self.fs / "tmp",
            self.home,
            self.control,
            self.exec_dir,
            self.temp_dir,
        ]:
            folder.mkdir(parents=True, exist_ok=True)
        (self.fs / "usr" / "bin" / "beep_sound.sh").write_bytes(STOCK_SCRIPT.encode("ascii"))
        self.stock_copy.write_bytes(STOCK_SCRIPT.encode("ascii"))
        self.clock_bin.mkdir(parents=True, exist_ok=True)
        (self.clock_bin / "date").write_bytes(CLOCK_SHIM.encode("ascii"))

    def map_paths(self, command: str) -> str:
        return self.mapping_pattern.sub(lambda match: self.mapping[match.group(0)], command)

    def accepts_key(self, key: paramiko.PKey) -> bool:
        if (self.control / "refuse-keys").exists():
            return False
        try:
            lines = (self.home / ".ssh" / "authorized_keys").read_text(encoding="utf-8").splitlines()
        except FileNotFoundError:
            return False
        offered = key.asbytes()
        for line in lines:
            parts = line.split()
            if len(parts) < 2 or parts[0].startswith("#"):
                continue
            try:
                if base64.b64decode(parts[1], validate=True) == offered:
                    return True
            except ValueError:
                continue
        return False

    def should_drop(self) -> bool:
        """True when <control>/drop-at says that the connection fails now."""
        marker = self.control / "drop-at"
        with self.drop_lock:
            if not marker.exists():
                return False
            remaining = int(marker.read_text(encoding="ascii").strip() or "0")
            if remaining > 0:
                marker.write_text(str(remaining - 1), encoding="ascii")
                return False
            marker.unlink()
            return True

    def run(self, channel: paramiko.Channel, raw_command: bytes) -> None:
        started = time.monotonic()
        summary = raw_command[:100].decode("utf-8", "replace").replace("\n", "\\n")
        try:
            code, output, error = self.execute(raw_command.decode("utf-8"))
        except Exception as problem:  # Report any emulator fault to the client as a failed command.
            code, output, error = 255, b"", f"emulator: {problem}\n".encode("utf-8")
        log.info("exec %5d B  exit %3d  %5.0f ms  %s", len(raw_command), code, (time.monotonic() - started) * 1000, summary)
        try:
            if output:
                channel.sendall(output)
            if error:
                channel.sendall_stderr(error)
            channel.send_exit_status(code)
            channel.shutdown_write()
        except (OSError, EOFError, paramiko.SSHException) as problem:
            log.warning("could not answer the client: %s", problem)
        finally:
            channel.close()

    def execute(self, command: str) -> tuple[int, bytes, bytes]:
        # A script file, not "sh -c": the command never passes through a Windows command line.
        script = self.exec_dir / f"{uuid.uuid4().hex}.sh"
        script.write_bytes(self.map_paths(command).encode("utf-8"))
        environment = dict(self.environment)
        if (self.control / "real-sleep").exists():
            environment["EMULATOR_REAL_SLEEP"] = "1"
        if (self.control / "clock").exists():
            environment["PATH"] = os.pathsep.join([str(self.clock_bin), environment["PATH"]])
            environment["EMULATOR_CLOCK"] = self.posix_clock
        try:
            completed = subprocess.run(
                [str(self.shell), f"{self.posix_exec}/{script.name}"],
                cwd=self.home,
                env=environment,
                stdin=subprocess.DEVNULL,
                capture_output=True,
                timeout=COMMAND_TIMEOUT_SECONDS,
                creationflags=NO_WINDOW,
            )
            return completed.returncode, completed.stdout, completed.stderr
        except subprocess.TimeoutExpired:
            return 124, b"", b"emulator: command timed out\n"
        finally:
            script.unlink(missing_ok=True)

    def start(self) -> int:
        self.listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(8)
        self.listener.settimeout(0.5)
        port = self.listener.getsockname()[1]
        info = {
            "port": port,
            "user": USER,
            "password": self.password,
            "hostKey": self.host_key_fingerprint,
            "script": str(self.fs / "usr" / "bin" / "beep_sound.sh"),
            "backupDir": str(self.fs / "mnt" / "UDISK" / "audio_backup"),
            "tmp": str(self.fs / "tmp"),
            "home": str(self.home),
            "control": str(self.control),
            "stock": str(self.stock_copy),
            "pid": os.getpid(),
        }
        staging = self.info_path.with_suffix(".json.tmp")
        staging.write_text(json.dumps(info, indent=2), encoding="utf-8")
        os.replace(staging, self.info_path)
        log.info("listening on 127.0.0.1:%d, shell %s, host key SHA256:%s", port, self.shell, self.host_key_fingerprint)
        threading.Thread(target=self.serve, name="accept", daemon=True).start()
        return port

    def serve(self) -> None:
        assert self.listener is not None
        while not self.stopping.is_set():
            try:
                connection, peer = self.listener.accept()
            except socket.timeout:
                continue
            except OSError:
                break
            threading.Thread(target=self.handle, args=(connection, peer), daemon=True).start()

    def handle(self, connection: socket.socket, peer) -> None:
        transport = paramiko.Transport(connection, disabled_algorithms={"pubkeys": ["rsa-sha2-512"]})
        transport.add_server_key(self.host_key)
        # paramiko closes a channel once nothing refers to it: keep them until they are closed.
        channels: list[paramiko.Channel] = []
        try:
            transport.start_server(server=PrinterServer(self, transport))
            while transport.is_active() and not self.stopping.is_set():
                channel = transport.accept(timeout=1)
                if channel is not None:
                    channels.append(channel)
                channels = [open_channel for open_channel in channels if not open_channel.closed]
        except (paramiko.SSHException, EOFError, OSError) as problem:
            log.info("connection from %s ended: %s", peer, problem)
        finally:
            transport.close()

    def stop(self) -> None:
        self.stopping.set()
        if self.listener is not None:
            self.listener.close()
        self.info_path.unlink(missing_ok=True)
        log.info("stopped")


class DropbearAuthHandler(AuthHandler):
    """Answers a signature algorithm it does not accept with a failure, as Dropbear and OpenSSH do, so the
    client can try its next one. paramiko itself would close the connection."""

    def _parse_userauth_request(self, m):
        if self.transport.server_mode and not self.authenticated:
            username = m.get_text()
            m.get_text()  # service
            method = m.get_text()
            if method == "publickey":
                m.get_boolean()  # signature attached
                algorithm = m.get_text()
                if algorithm not in self.transport.preferred_pubkeys:
                    log.info("key sign-in for %s with %s: refused, not accepted here", username, algorithm)
                    self.auth_username = username
                    self._send_auth_result(username, method, paramiko.AUTH_FAILED)
                    return
            m.rewind()
        super()._parse_userauth_request(m)


paramiko.transport.AuthHandler = DropbearAuthHandler


class PrinterServer(paramiko.ServerInterface):
    def __init__(self, emulator: Emulator, transport: paramiko.Transport):
        self.emulator = emulator
        self.transport = transport

    def get_allowed_auths(self, username: str) -> str:
        return "publickey,password"

    def check_auth_password(self, username: str, password: str) -> int:
        accepted = username == USER and hmac.compare_digest(password.encode("utf-8"), self.emulator.password.encode("utf-8"))
        log.info("password sign-in for %s: %s", username, "accepted" if accepted else "refused")
        return paramiko.AUTH_SUCCESSFUL if accepted else paramiko.AUTH_FAILED

    def check_auth_publickey(self, username: str, key: paramiko.PKey) -> int:
        accepted = username == USER and self.emulator.accepts_key(key)
        log.info("key sign-in for %s (%s key): %s", username, key.get_name(), "accepted" if accepted else "refused")
        return paramiko.AUTH_SUCCESSFUL if accepted else paramiko.AUTH_FAILED

    def check_channel_request(self, kind: str, chanid: int) -> int:
        if kind == "session":
            return paramiko.OPEN_SUCCEEDED
        return paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_exec_request(self, channel: paramiko.Channel, command: bytes) -> bool:
        if self.emulator.should_drop():
            log.info("exec %5d B  connection cut, as asked", len(command))
            threading.Thread(target=self.transport.close, daemon=True).start()
            return False
        if len(command) > MAX_COMMAND_BYTES:
            # Dropbear (MAX_CMD_LEN) answers such a request with a failure and runs nothing.
            log.info("exec %5d B  refused: longer than Dropbear accepts", len(command))
            return False
        # Answer the request first; the command starts right after.
        threading.Timer(0.05, self.emulator.run, args=(channel, bytes(command))).start()
        return True


def watch_parent(pid: int, stopping: threading.Event) -> None:
    """Stops the emulator once the process that started it has gone, even if it could not clean up."""
    if os.name == "nt":
        import ctypes
        from ctypes import wintypes

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.OpenProcess.restype = wintypes.HANDLE
        kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        kernel32.WaitForSingleObject.restype = wintypes.DWORD
        kernel32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
        kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
        synchronize = 0x00100000
        handle = kernel32.OpenProcess(synchronize, False, pid)
        if not handle:
            log.info("process %d is not running: stopping", pid)
            stopping.set()
            return
        try:
            while not stopping.is_set():
                if kernel32.WaitForSingleObject(handle, 1000) == 0:
                    log.info("process %d has ended: stopping", pid)
                    stopping.set()
        finally:
            kernel32.CloseHandle(handle)
    else:
        while not stopping.wait(1):
            try:
                os.kill(pid, 0)
            except OSError:
                log.info("process %d has ended: stopping", pid)
                stopping.set()


def main() -> int:
    parser = argparse.ArgumentParser(description="Local SSH stand-in for a SPARKX i7, for PrintMelody's tests.")
    parser.add_argument("--state", required=True, type=Path, help="folder for the stand-in printer and emulator.json")
    parser.add_argument("--sh", help="sh.exe of Git for Windows or MSYS2 (found automatically when omitted)")
    parser.add_argument("--lifetime", type=float, default=900, help="stop after this many seconds (default 900)")
    parser.add_argument("--parent-pid", type=int, help="stop when this process ends")
    arguments = parser.parse_args()

    state = arguments.state.resolve()
    state.mkdir(parents=True, exist_ok=True)
    handlers: list[logging.Handler] = [logging.FileHandler(state / "emulator.log", mode="w", encoding="utf-8")]
    if sys.stderr is not None:
        handlers.append(logging.StreamHandler(sys.stderr))
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s", handlers=handlers)
    logging.getLogger("paramiko").setLevel(logging.INFO)

    emulator = Emulator(state, find_shell(arguments.sh))
    emulator.start()
    if arguments.parent_pid:
        threading.Thread(target=watch_parent, args=(arguments.parent_pid, emulator.stopping), daemon=True).start()
    try:
        emulator.stopping.wait(arguments.lifetime)
    except KeyboardInterrupt:
        pass
    finally:
        emulator.stop()
    return 0


if __name__ == "__main__":
    sys.exit(main())
