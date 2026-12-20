# Cosmic Orbit
**Free Community Edition · Windows x64 · Beta 2.1**  
A desktop companion for the Creality Ender-3 V3 SE by CosmicMonkeyDesigns.

[Download the Beta 2.1 Windows installer](https://github.com/richimonkey-hue/cosmic-orbit/releases/download/v1.0.2-beta.2.1/CosmicOrbit-Setup-Beta2.1.exe) · [Release notes](RELEASE.md)

[![Support Cosmic Orbit on Ko-fi](https://img.shields.io/badge/Support_on_Ko--fi-72A4F2?style=flat-square&logo=kofi&logoColor=white)](https://ko-fi.com/cosmicmonkey)

Cosmic Orbit is free. If it helped you enjoy a print, an [optional tip on Ko-fi](https://ko-fi.com/cosmicmonkey) helps CosmicMonkeyDesigns test more cameras and printers. Every feature works without a donation.

## First run
1. Run **CosmicOrbit-Setup-Beta2.1.exe** on a Windows x64 PC with .NET Framework 4.8. Use the desktop shortcut after setup. The installer is unsigned. Keep Windows protections enabled.
2. Choose **Set up camera**, select a compatible DirectShow camera and start preview. Try a snapshot or record a local timelapse. No printer connection is required.
3. Choose **Open a model** to preview an STL or 3MF. For slicing, install Creality Print 7.3 in its default folder and restart Orbit.
4. For USB monitoring, connect an idle Ender-3 V3 SE and verify the serial port. Check the stock 0.4 mm nozzle and material settings before printing. Supervise the printer and keep the computer awake.

## Beta notes
Beta 2.1 installs alongside Beta 2 with its own settings. The previous portable version failed to launch on one Lenovo. A clean installation is still unverified. Use the release installer. GitHub's automatic source downloads are for development.

If startup fails, run **Safe Start.cmd** in `%LOCALAPPDATA%\CosmicMonkeyDesigns\Cosmic Orbit Beta 2.1`. Check `%LOCALAPPDATA%\CosmicMonkeyDesigns\OrbitBeta21\Startup.txt` before restarting. Remove personal paths and identifying information before [reporting a bug](https://github.com/richimonkey-hue/cosmic-orbit/issues/new/choose).

The camera and printer controls are local. There is no phone pairing or remote dashboard. Jet is optional and downloads a separate model for local processing. It can miss failures. Never rely on it for unattended printing.

## Source and credits
[Build instructions](source/README.md) · [Simulation results](source/CHECKS.txt) · [Creality preset provenance](Profiles/SOURCES.txt) · [Preset license](Profiles/Creality-license.txt) · [Runtime notices](Vision/Notices) · [Optional model information](source/Vision/README.md)

The Community Edition is available at no charge. Third-party components retain their respective terms. This independent project is unaffiliated with Creality and Obico.
