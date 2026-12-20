param([string]$RuntimeDirectory = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'Vision'))
$ErrorActionPreference = 'Stop'
$visionOutput = [IO.Path]::GetFullPath($RuntimeDirectory)
New-Item -ItemType Directory -Force -Path $visionOutput | Out-Null
$visionFramework = 'C:/Windows/Microsoft.NET/Framework64/v4.0.30319'
$visionNetstandard = Get-ChildItem -LiteralPath 'C:/Windows/Microsoft.NET/assembly/GAC_MSIL/netstandard' -Filter netstandard.dll -Recurse | Select-Object -First 1 -ExpandProperty FullName
if (!$visionNetstandard) { throw 'The .NET Framework 4.8 netstandard facade was not found.' }
$visionArguments = @('/nologo','/target:exe','/platform:x64','/optimize+','/codepage:65001',('/out:' + (Join-Path $visionOutput 'CosmicOrbit.Vision.exe')),
    '/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll',('/r:'+$visionNetstandard))
foreach ($visionDependency in @('Microsoft.ML.OnnxRuntime.dll','System.Memory.dll','System.Buffers.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll')) {
    $visionDependencyPath = Join-Path $visionOutput $visionDependency
    if (!(Test-Path -LiteralPath $visionDependencyPath)) { throw ('Missing local AI runtime dependency: '+$visionDependency) }
    $visionArguments += '/r:'+$visionDependencyPath
}
$visionArguments += (Join-Path $PSScriptRoot 'Detector.cs'),(Join-Path $PSScriptRoot 'Program.cs')
& (Join-Path $visionFramework 'csc.exe') @visionArguments
if ($LASTEXITCODE -ne 0) { throw 'The local AI helper could not be compiled.' }
Write-Output (Join-Path $visionOutput 'CosmicOrbit.Vision.exe')
