@echo off
setlocal
cd /d "%~dp0"
set "DOCS_BASE=/"
where.exe node >nul 2>nul || goto :missing
where.exe npm >nul 2>nul || goto :missing
if not exist "node_modules\.bin\vitepress.cmd" (
    call npm ci --no-audit --no-fund || goto :failed
)
call npm run build || goto :failed
call npm run preview -- --open
exit /b %errorlevel%

:missing
echo Install Node.js LTS and npm from https://nodejs.org/ first.
:failed
pause
exit /b 1
