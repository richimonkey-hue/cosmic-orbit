@echo off
setlocal
cd /d "%~dp0"
set "LOG=%LOCALAPPDATA%\CosmicMonkeyDesigns\OrbitBeta21"
if not exist "%LOG%" mkdir "%LOG%"
if not exist "CosmicOrbit.exe" (
 echo Extract the entire ZIP first. CosmicOrbit.exe must be next to this file.
 pause
 exit /b 1
)
echo Starting Cosmic Orbit with fresh settings and software rendering.
echo Leave this window open until you close Orbit.
start "" /wait "%~dp0CosmicOrbit.exe" --safe
set "CODE=%errorlevel%"
if "%CODE%"=="0" exit /b 0
echo Safe Start exited with code %CODE%.
echo Safe Start exit code %CODE% at %date% %time% >> "%LOG%\Startup.txt"
if exist "%LOG%\Startup.txt" start "" notepad.exe "%LOG%\Startup.txt"
pause
