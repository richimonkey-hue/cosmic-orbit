$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if(Test-Path (Join-Path $root 'Data')){throw 'Use a clean build folder without Data.'}
$out=Split-Path -Parent $root
$zip=Join-Path $out 'CosmicOrbit-Portable.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($root,$zip)
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:Microsoft.CSharp.dll ("/out:"+(Join-Path $out 'CosmicOrbit-Setup.exe')) ("/win32icon:"+(Join-Path $root 'CosmicOrbit.ico')) ("/resource:"+$zip+",app.zip") (Join-Path $PSScriptRoot 'Setup.cs')
if ($LASTEXITCODE -ne 0) {throw 'Setup compile failed.'}
