# Cosmic Orbit 1.0.3 • Beta 3

**Windows** — [Download the installer (.exe)](https://github.com/richimonkey-hue/cosmic-orbit/raw/refs/heads/main/downloads/CosmicOrbit-Setup-Beta3.exe)

**Chromebook** — [Download the monitor (.html)](https://github.com/richimonkey-hue/cosmic-orbit/raw/refs/heads/main/Chrome/CosmicOrbit-Chromebook.html)

Skip the source code ZIP. Beta 3 adds automatic USB discovery and idle reconnection on Windows, plus a standalone Chromebook monitor.

## Windows x64
Run CosmicOrbit-Setup-Beta3.exe on Windows x64 with .NET Framework 4.8. Close all versions of Orbit after any print or recording finishes. Beta 3 installs separately and has its own settings. The installer is unsigned. Keep Windows security protections enabled.

For the first connection, start with the printer idle and a data-capable cable. Connect it before or after opening Orbit. Check that Windows shows a working serial port in Device Manager and close other serial hosts. The app checks every three seconds when offline. It prefers a uniquely labelled Ender-3 V3 SE. Otherwise it tries one matching WCH USB bridge (1A86:7523, 5523 or 55D4). These adapters are also used by other equipment. If you use unrelated USB serial equipment, launch Safe Start.cmd or run CosmicOrbit.exe --no-usb before attaching it. The automatic handshake opens the candidate at 115200 and sends M115 to check the printer's identity. This can reset some boards. Never attach a new serial host in the middle of a print.

Orbit checks firmware and SD-card status before controls become available. Automatic connection does not print, home, heat, or replay a file. Multiple ambiguous candidates, unsupported drivers, non-stock firmware and unrecognized responses may need Printer USB → Connection settings. For a busy port, close the conflicting app. If you unplug an idle printer, reconnect it and wait for detection. Disconnect turns off automatic USB until you turn it back on. After a fault or interrupted USB job, check the machine before a manual connection. Supervise prints.

## Chromebook and Chrome
Download CosmicOrbit-Chromebook.html. Open the saved file directly in a Chrome tab, not a preview. Press Choose printer, then approve the printer serial adapter. Orbit only uses previously granted, matching USB ports for automatic connection. Chrome can forget permission, especially on unplugging a USB bridge without a stable serial number. If necessary select it again. Admin restrictions on managed Chromebooks may block access. Keep this tab open, the Chromebook awake and the cable connected. Do not connect Windows Orbit and the Chrome monitor to the same printer simultaneously.

This local companion monitors temperatures, targets, SD print progress by bytes and the selected file. Start camera requests separate permission for live preview and snapshots. Chrome does not run the Windows slicer, desktop model library, Jet, USB print streaming or motion/heater controls. No server, account, Linux container, or developer mode required.

## Validation
Simulated serial devices only. Run the Windows checks in source/build.ps1. Chrome/tests includes a browser simulation. Physical performance, Windows installation, camera compatibility, ChromeOS policies and actual permission persistence are unverified.
