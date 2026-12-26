param()

$ErrorActionPreference = 'Stop'
$sourceRoot = $PSScriptRoot
$appRoot = Split-Path -Parent $sourceRoot
$frameworkRoot = 'C:/Windows/Microsoft.NET/Framework64/v4.0.30319'
$compilerPath = Join-Path $frameworkRoot 'csc.exe'
$outputPath = Join-Path $appRoot 'CosmicOrbit.pending.exe'
$arguments = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',('/out:' + $outputPath),
    ('/win32icon:' + (Join-Path $appRoot 'CosmicOrbit.ico')),('/win32manifest:' + (Join-Path $sourceRoot 'app.manifest')),
    '/r:System.dll','/r:System.Core.dll','/r:System.Windows.Forms.dll','/r:System.Xml.dll','/r:System.Xml.Linq.dll','/r:System.IO.Compression.dll','/r:System.Management.dll','/r:System.Xaml.dll','/r:System.Web.Extensions.dll',
    ('/r:' + (Join-Path $frameworkRoot 'WPF/WindowsBase.dll')),
    ('/r:' + (Join-Path $frameworkRoot 'WPF/PresentationCore.dll')),
    ('/r:' + (Join-Path $frameworkRoot 'WPF/PresentationFramework.dll')))
$profileRoot = Join-Path $appRoot 'Profiles'
$requiredProfiles = @('ender3-v3-se-machine.json','ender3-v3-se-process.json','ender3-v3-se-pla.json','ender3-v3-se-petg.json','ender3-v3-se-tpu.json')
foreach ($profileName in $requiredProfiles) {
    $profilePath = Join-Path $profileRoot $profileName
    if (!(Test-Path -LiteralPath $profilePath -PathType Leaf)) { throw ('Missing source profile: ' + $profilePath) }
    $arguments += ('/resource:' + $profilePath + ',CosmicOrbit.Profiles.' + $profileName)
}
foreach ($profileNotice in Get-ChildItem -LiteralPath $profileRoot -Filter '*.txt') {
    $arguments += ('/resource:' + $profileNotice.FullName + ',CosmicOrbit.Profiles.' + $profileNotice.Name)
}
$arguments += Get-ChildItem -LiteralPath $sourceRoot -Filter '*.cs' | ForEach-Object { $_.FullName }
& $compilerPath @arguments
if ($LASTEXITCODE -ne 0) { throw 'The Windows app could not be compiled.' }
Write-Output (Join-Path $appRoot 'CosmicOrbit.exe')

$testRoot = Join-Path $appRoot 'Data/Checks'
New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
$transportCheck = Join-Path $testRoot 'TransportChecks.exe'
& $compilerPath /nologo /target:exe ('/out:' + $transportCheck) /r:System.dll /r:System.Core.dll (Join-Path $sourceRoot 'PrinterTransport.cs') (Join-Path $sourceRoot 'tests/TransportTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile protocol checks.' }
& $transportCheck
if ($LASTEXITCODE -ne 0) { throw 'Protocol checks failed.' }
$recordingCheck = Join-Path $testRoot 'RecordingChecks.exe'
& $compilerPath /nologo /target:exe ('/out:' + $recordingCheck) /r:System.dll /r:System.Core.dll /r:System.Xaml.dll ('/r:' + (Join-Path $frameworkRoot 'WPF/WindowsBase.dll')) ('/r:' + (Join-Path $frameworkRoot 'WPF/PresentationCore.dll')) (Join-Path $sourceRoot 'TimelapseRecorder.cs') (Join-Path $sourceRoot 'tests/TimelapseTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile recording checks.' }
Push-Location $testRoot
try { & $recordingCheck; if ($LASTEXITCODE -ne 0) { throw 'Recording checks failed.' } }
finally { Pop-Location }

$profileCheck = Join-Path $testRoot 'SliceProfileChecks.exe'
& $compilerPath /nologo /codepage:65001 /target:exe ('/out:' + $profileCheck) /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll (Join-Path $sourceRoot 'SlicerService.cs') (Join-Path $sourceRoot 'QualityPreset.cs') (Join-Path $sourceRoot 'SliceProfileStore.cs') (Join-Path $sourceRoot 'tests/SliceProfileTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile slice profile checks.' }
& $profileCheck
if ($LASTEXITCODE -ne 0) { throw 'Slice profile checks failed.' }

$cameraOrientationCheck = Join-Path $testRoot 'CameraOrientationChecks.exe'
& $compilerPath /nologo /codepage:65001 /target:exe ('/out:' + $cameraOrientationCheck) /r:System.dll /r:System.Core.dll ('/r:' + (Join-Path $frameworkRoot 'WPF/WindowsBase.dll')) (Join-Path $sourceRoot 'CameraOrientation.cs') (Join-Path $sourceRoot 'CameraCapture.cs') (Join-Path $sourceRoot 'tests/CameraOrientationTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile camera orientation checks.' }
Push-Location $testRoot
try { & $cameraOrientationCheck; if ($LASTEXITCODE -ne 0) { throw 'Camera orientation checks failed.' } }
finally { Pop-Location }


Move-Item -LiteralPath $outputPath -Destination (Join-Path $appRoot 'CosmicOrbit.exe') -Force

$usbCheck = Join-Path $testRoot 'UsbChecks.exe'
& $compilerPath /nologo /target:exe /main:UsbTests ('/out:' + $usbCheck) /r:System.dll /r:System.Core.dll /r:System.Management.dll (Join-Path $sourceRoot 'PrinterTransport.cs') (Join-Path $sourceRoot 'UsbDiscovery.cs') (Join-Path $sourceRoot 'tests/TransportLifecycleTests.cs') (Join-Path $sourceRoot 'tests/UsbTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile automatic USB checks.' }
& $usbCheck
if ($LASTEXITCODE -ne 0) { throw 'USB checks failed.' }
