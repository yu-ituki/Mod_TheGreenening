@echo off
setlocal
cd /d "%~dp0"
echo === The Greenening Optimizer - Apply ===
if "%~1"=="" (
    "TheGreenening.Patcher.exe"
) else (
    "TheGreenening.Patcher.exe" "%~1"
)
echo.
pause
