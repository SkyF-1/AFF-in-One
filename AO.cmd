@echo off
rem AFF in One source launcher: incremental build, then start the app.
rem Set AO_NO_LAUNCH=1 to build only (for scripts or CI).
setlocal
cd /d "%~dp0"

set "PROJECT=src\Ao.App\AFF in One.App.csproj"
set "EXE=src\Ao.App\bin\Debug\net10.0\AFF in One.exe"

where dotnet >nul 2>nul
if errorlevel 1 goto no_dotnet

echo Building AFF in One...
dotnet build "%PROJECT%" -c Debug --nologo -v quiet
if errorlevel 1 goto build_failed

if not exist "%EXE%" goto no_exe

if defined AO_NO_LAUNCH (
    echo Built: %EXE%
    exit /b 0
)

start "" "%EXE%" %*
exit /b 0

:no_dotnet
echo .NET SDK not found. Install the .NET 10 SDK first:
echo https://dotnet.microsoft.com/download
pause
exit /b 1

:build_failed
echo.
echo Build failed. Check the error output above.
echo If AFF in One is already running, close it and try again.
pause
exit /b 1

:no_exe
echo Build finished, but the executable was not found:
echo %EXE%
pause
exit /b 1
