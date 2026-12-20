# Cosmic Orbit Community Edition 1.0.2 Beta 2.1
This is a free public prerelease. The original consumer application code has no public redistribution license assigned yet. Preserve the separate terms for third-party components.

## Rebuild
Use Windows x64 with .NET Framework 4.8, Windows PowerShell and the full extracted tree in a writable folder. Run source/build.ps1 from a development checkout for the WPF app and its checks. Copy the runtime DLLs from the installed Beta 2.1 Vision directory into the repository Vision directory. Run source/Vision/build.ps1 to rebuild the optional helper using the adjacent runtime libraries. Use a fresh staging folder without user Data. Setup/build.ps1 packages that clean tree.

The shipped binaries were cross-compiled with Roslyn 4.8, C# 5 and the .NET Framework 4.8 reference assemblies. Cross-platform simulation results are recorded in CHECKS.txt. They do not certify Windows hardware. The camera check flag --camera-integration-check opens the saved camera for a few seconds. Use only with permission after selecting a device. The --self-test flag includes discovery of Creality Print 7.3.

## Third-party inventory
Profiles/SOURCES.txt records the flattened presets and upstream repository. Profiles/Creality-license.txt contains AGPL v3. The five JSON presets and notices are embedded in the application and also provided separately. The Creality slicing engine is external. Vision/Notices holds the supplied .NET and ONNX runtime notices. The optional Obico model is downloaded separately only after user action. Review redistribution, source obligations and model terms before sharing. No affiliation with hardware, slicer or model providers is implied.
