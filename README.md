# Cosmic Orbit
Free USB companion for the Creality Ender-3 V3 SE by CosmicMonkeyDesigns

## [⬇ Download Windows installer](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/v1.0.3-beta.3/CosmicOrbit-Setup-Beta3.exe)
Open **CosmicOrbit-Setup-Beta3.exe** on a Windows x64 PC (Beta 3). Includes automatic USB connection, model preparation, printing, camera preview and timelapses.

## [⬇ Download Chromebook Controller](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/chromebook-beta.1/CosmicOrbit-Chromebook-Controller.html)
Open the saved HTML file in Chrome and choose **Try demo**. Chromebook Beta 1 can print sliced G-code over USB without an SD card. It also supports SD prints, Keep Awake, temperature controls, movement and camera snapshots. [Chromebook guide](Chromebook/README.md) · [Send feedback](https://github.com/richimonkey-hue/cosmic-orbit/issues/new?template=chromebook.md)

**No ZIP or source code needed.** Start with an idle printer and a USB data cable. Opening a serial port can reset some boards. Run only one printer app at a time and supervise prints.

<details>
<summary><strong>Windows setup and USB troubleshooting</strong></summary>

1. Finish any print or recording and close previous versions. Run **CosmicOrbit-Setup-Beta3.exe** on Windows x64 with .NET Framework 4.8. This unsigned beta installs separately with its own settings. Keep Windows protections enabled.
2. Open the desktop shortcut. Plug in the Ender before or after launch. Orbit checks every three seconds while offline. It looks for a single matching printer or supported USB adapter and verifies the firmware before enabling controls. No print starts automatically.
3. If several adapters match, open **Printer USB → Connection settings**. If you have other equipment using WCH serial adapters, use **Safe Start.cmd** to disable automatic probing. See [USB compatibility](RELEASE.md) for details.
4. Choose **Set up camera** for a local preview or timelapse. Use **Open a model** for STL or 3MF files. For slicing, install Creality Print 7.3 in its default folder and restart Orbit. Check the nozzle and material settings before printing.

If startup fails, try **Safe Start.cmd** in `%LOCALAPPDATA%\CosmicMonkeyDesigns\Cosmic Orbit Beta 3`. The startup log is in `%LOCALAPPDATA%\CosmicMonkeyDesigns\OrbitBeta3\Startup.txt`. Remove personal information before sharing logs.

</details>

<details>
<summary><strong>Chromebook setup and permissions</strong></summary>

1. Open **CosmicOrbit-Chromebook-Controller.html** in a Chrome tab. No server, Linux container or account is needed. Start in **Try demo** to explore without hardware.
2. For a live connection, exit the demo and click **Connect printer**. Approve the idle printer's serial adapter. Managed Chromebooks may restrict USB access.
3. Choose **From Chromebook → Open G-code** or **Printer SD card → Read card**. Use trusted files sliced separately for the stock Ender-3 V3 SE. Keep the USB cable and charger connected, the lid open and the tab visible. Check that Chrome granted Keep Awake. Stay with the printer.

Prefer read-only monitoring? [Download the original Chromebook monitor](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/v1.0.3-beta.3/CosmicOrbit-Chromebook.html).

</details>

## Releases and testing

Both editions have passed simulated checks. Physical printer and Chromebook testing is still pending. The Windows installer is unsigned.

[Chromebook Beta 1](https://github.com/richimonkey-hue/cosmic-orbit/releases/tag/chromebook-beta.1) · [Windows Beta 3](https://github.com/richimonkey-hue/cosmic-orbit/releases/tag/v1.0.3-beta.3) · [Report a problem](https://github.com/richimonkey-hue/cosmic-orbit/issues/new/choose) · [Earlier Windows installer](https://github.com/richimonkey-hue/cosmic-orbit/releases/tag/v1.0.2-beta.2.1)

## Support the project

[![Support Cosmic Orbit on Ko-fi](https://img.shields.io/badge/Support_on_Ko--fi-72A4F2?style=flat-square&logo=kofi&logoColor=white)](https://ko-fi.com/cosmicmonkey)

Cosmic Orbit is free. If it helped you enjoy a print, an [optional tip on Ko-fi](https://ko-fi.com/cosmicmonkey) helps CosmicMonkeyDesigns test more cameras and printers. Every feature works without a donation.

## Source and credits
[Build instructions](source/README.md) · [Simulation results](source/CHECKS.txt) · [Creality preset provenance](Profiles/SOURCES.txt) · [Preset license](Profiles/Creality-license.txt) · [Runtime notices](Vision/Notices) · [Optional model information](source/Vision/README.md)

The Community Edition is available at no charge. Third-party components retain their respective terms. This independent project is unaffiliated with Creality and Obico.
