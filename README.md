# Cosmic Orbit
Free USB companion for the Creality Ender-3 V3 SE · Beta 3 by CosmicMonkeyDesigns

## [⬇ Download Windows installer](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/v1.0.3-beta.3/CosmicOrbit-Setup-Beta3.exe)
Open **CosmicOrbit-Setup-Beta3.exe** on a Windows x64 PC. Includes automatic USB connection, model preparation, printing, camera preview and timelapses.

### [⬇ Download Chromebook monitor](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/v1.0.3-beta.3/CosmicOrbit-Chromebook.html)
Open the saved file in Chrome and select **Choose printer**. View temperatures, SD print progress and your camera. Monitoring only.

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

1. Save **CosmicOrbit-Chromebook.html** and open the saved file in a Chrome tab. No server, Linux container or account is needed.
2. Click **Choose printer** and approve your printer's USB serial port. Orbit reconnects automatically while Chrome retains access. If Chrome forgets the device, choose it again. Managed Chromebooks may restrict USB access.
3. Keep the tab open. **Start camera** requests separate permission for the optional preview.

The Chrome edition is for monitoring only. Slicing, USB printing, printer controls, timelapses and optional Jet detection are Windows features. Jet can miss failures.

</details>

## Beta 3 resources

This build has passed simulated checks. Testing on physical printers, Windows PCs and Chromebooks is still pending.

[Release notes](RELEASE.md) · [SHA-256 checksums](SHA256SUMS.txt) · [Report a problem](https://github.com/richimonkey-hue/cosmic-orbit/issues/new/choose) · [Previous Windows release](https://github.com/richimonkey-hue/cosmic-orbit/releases/tag/v1.0.2-beta.2.1)

## Support the project

[![Support Cosmic Orbit on Ko-fi](https://img.shields.io/badge/Support_on_Ko--fi-72A4F2?style=flat-square&logo=kofi&logoColor=white)](https://ko-fi.com/cosmicmonkey)

Cosmic Orbit is free. If it helped you enjoy a print, an [optional tip on Ko-fi](https://ko-fi.com/cosmicmonkey) helps CosmicMonkeyDesigns test more cameras and printers. Every feature works without a donation.

## Source and credits
[Build instructions](source/README.md) · [Simulation results](source/CHECKS.txt) · [Creality preset provenance](Profiles/SOURCES.txt) · [Preset license](Profiles/Creality-license.txt) · [Runtime notices](Vision/Notices) · [Optional model information](source/Vision/README.md)

The Community Edition is available at no charge. Third-party components retain their respective terms. This independent project is unaffiliated with Creality and Obico.
