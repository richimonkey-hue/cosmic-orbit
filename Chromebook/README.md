## [⬇ Download Cosmic Orbit for Chromebook](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/chromebook-beta.1/CosmicOrbit-Chromebook-Controller.html)

**Chromebook Controller · Beta 1** is a free, independent USB controller for the stock Creality Ender-3 V3 SE. One HTML file runs locally in Chrome. No installer, Linux setup, subscription or source ZIP needed.

**Test status** · 49 simulated checks passed, plus camera and wake-lock checks in Chromium. Physical Chromebook and printer testing is still pending. Start with **Try demo**.

### Try it in a minute

1. Download **CosmicOrbit-Chromebook-Controller.html** and open the saved file in Chrome. GitHub's file preview cannot control the printer.
2. Choose **Try demo → Open G-code → Start print**. The simulated printer lets you practice without sending commands to a real device. The optional camera is real.
3. Choose **Exit demo**. For your first live check, connect a powered, idle printer using a USB data cable. Close other printer apps. Opening a serial port can reset the printer.
4. Click **Connect printer** and approve its USB serial port. Check both temperatures against the printer display. Reconnection works while Chrome retains access and Orbit detects an idle session. Managed Chromebooks may block USB.

### Two ways to print

- **From Chromebook** streams a sliced .gcode or .gco file over USB without an SD card. Use trusted, single-tool Marlin G-code prepared for your exact printer, material and nozzle. The app accepts a limited command set and files up to 24 MB or 800,000 commands. It does not slice STL or 3MF models.
- **Printer SD card** reads compatible files in the main folder of the printer's card. Verify the abbreviated filename before starting. The printer runs this file directly. The app cannot check the contents of an SD print.

For a USB print, leave the charger and cable connected, the lid open and this tab visible. Orbit requests **Keep awake** automatically and shows its status. Chrome can refuse or release that request. Check the status before starting. The optional checkbox keeps the screen awake while connected between prints.

### Controls and safety

Monitor temperatures and print progress, preheat PLA or PETG, adjust temperatures and fan speed, home and jog axes, and take camera snapshots. The manual limits are 245 °C for the nozzle and 90 °C for the bed. Clear the bed first and stay with the printer. Use only one controller at a time.

USB pause leaves the nozzle hot in place and cancels the job after 90 seconds. A normal stop waits for the current command and queued moves. Emergency stop sends a USB request and cannot guarantee a physical stop. If the connection fails, check the printer and heaters immediately. Interrupted USB prints do not restart automatically.

### Help test the beta

[Report a Chromebook result](https://github.com/richimonkey-hue/cosmic-orbit/issues/new?template=chromebook.md) · [View the release](https://github.com/richimonkey-hue/cosmic-orbit/releases/tag/chromebook-beta.1) · [Download checksums](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/chromebook-beta.1/SHA256SUMS.txt) · [Windows edition](https://github.com/richimonkey-hue/cosmic-orbit/releases/tag/v1.0.3-beta.3)

CosmicMonkeyDesigns · Independent project, unaffiliated with Creality or Google.
