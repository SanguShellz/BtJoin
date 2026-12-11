@echo off
setlocal
title BtJoin - Release Build

cd /d "%~dp0"

if not exist "%~dp0build.ps1" (
    echo ERROR: build.ps1 was not found.
    echo Put this .bat file in the same folder as build.ps1.
    echo.
    pause
    exit /b 1
)

echo Building btjoin.exe Release for Windows x64...
echo.

powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
set "BUILD_EXIT=%ERRORLEVEL%"

echo.
if not "%BUILD_EXIT%"=="0" (
    echo BUILD FAILED. Exit code: %BUILD_EXIT%
    echo Check the errors above.
) else (
    echo Build completed.
    echo Run publish\btjoin.exe - it is a standalone file.
)

echo.
pause
exit /b %BUILD_EXIT%
