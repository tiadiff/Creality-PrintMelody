# How the studio finds the printer

What happens on the network when the **IP** field is empty, and what to check when the printer is not found. See also the [README](../README.md).

- Use discovery on trusted local networks only. At startup, on Windows network changes, periodically while open and before printer actions, Studio checks the last address first. A valid address normally needs only a few read-only HTTP requests. Clear a manually typed address to return to automatic discovery.
- If needed, Studio tries Moonraker mDNS (`_moonraker._tcp.local`), the remembered `.local` hostname and a bounded HTTP fallback on each active private IPv4 Wi-Fi/Ethernet interface (its own `/24` or smaller actual subnet). It verifies Moonraker on TCP port 7125. **Find** lists available printers; **Stop** cancels the search. For larger or routed networks with multicast disabled, enter the private IPv4 address manually.
- The address, optional hostname/MAC and verified SSH host fingerprint are remembered per Windows user. The password is **not** saved or sent during discovery. An unexpected SSH key blocks login. Only after independently verifying a new device/key, choose **Find** and enable **Pair a different printer or verify a new SSH host key**.
- A 5 GHz PC and a 2.4 GHz printer can communicate on a shared LAN. If discovery fails, check guest Wi-Fi, AP/client isolation, separate VLANs and local firewall rules. A reachable Moonraker API (7125) and enabled SSH root access (22) are both required. The app does not change router settings.

Importing different compositions with the same name keeps numbered copies. Repeated identical imports reuse the existing copy. Final rests are retained in the editor, the slot, playback and export.
