@echo off
rem Builds the Rat Editor (Release) if anything changed, then runs it on RatWar's assets. Double-click it, or run it
rem from a terminal. Arguments are passed on: a level to open (RunEditor.cmd ratwar\assets\levels\mainmap.ratlevel),
rem or nothing for a new level.
setlocal
cd /d "%~dp0"

set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "PATH=%DOTNET_ROOT%;%PATH%"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1

echo Building the editor...
dotnet build engine\src\Rat.Editor -c Release -v quiet -nologo
if errorlevel 1 (
    echo.
    echo Build failed - see the errors above.
    pause
    exit /b 1
)

echo Starting the editor...
"engine\src\Rat.Editor\bin\Release\net10.0\RatEditor.exe" --game "%~dp0ratwar\assets" %*
if errorlevel 1 (
    echo.
    echo The editor exited with an error ^(code %errorlevel%^).
    pause
)
endlocal
