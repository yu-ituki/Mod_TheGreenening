@echo off
setlocal
cd /d "%~dp0"

set "GAME_DATA_DIR=%~1"
if "%GAME_DATA_DIR%"=="" set "GAME_DATA_DIR=%THE_GREENENING_DATA_DIR%"
if "%GAME_DATA_DIR%"=="" (
    echo Usage: build.bat "PATH\TO\The Greenening\data_The Greenening_windows_x86_64"
    echo Or set environment variable THE_GREENENING_DATA_DIR.
    exit /b 1
)

if exist "release" rmdir /s /q "release"
mkdir "release"

dotnet build "Optimizer\Mod\TheGreenening.Optimizer.csproj" -c Release -p:GameDataDir="%GAME_DATA_DIR%" -o "release"
if errorlevel 1 exit /b 1

dotnet build "Optimizer\Patcher\TheGreenening.Patcher.csproj" -c Release -o "release"
if errorlevel 1 exit /b 1

copy /y "Optimizer\optimizer.json" "release\" >nul
copy /y "Optimizer\Apply.bat" "release\" >nul
copy /y "Optimizer\Restore.bat" "release\" >nul

echo.
echo [OK] Build complete: release\
