@echo off
rem Builds RatWar (Release) if anything changed, then runs it. Double-click it, or run it from a terminal.
rem Extra arguments are passed on to the game. Optional: set RAT_WINDOWED=1 first for a window instead of fullscreen.
setlocal
cd /d "%~dp0"

set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "PATH=%DOTNET_ROOT%;%PATH%"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1

echo Building RatWar...
dotnet build ratwar\src\RatWar -c Release -v quiet -nologo
if errorlevel 1 (
    echo.
    echo Build failed - see the errors above.
    pause
    exit /b 1
)

echo Starting RatWar...
"ratwar\src\RatWar\bin\Release\net10.0\RatWar.exe" %*
if errorlevel 1 (
    echo.
    echo RatWar exited with an error ^(code %errorlevel%^).
    pause
)
endlocal
