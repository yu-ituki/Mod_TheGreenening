@echo off
setlocal
cd /d "%~dp0"
echo === The Greenening Optimizer - Restore ===
if "%~1"=="" (
    "TheGreenening.Patcher.exe" --restore
) else (
    "TheGreenening.Patcher.exe" "%~1" --restore
)
echo.
pause
