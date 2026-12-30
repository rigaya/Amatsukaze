@echo off
setlocal
cd /d "%~dp0" || exit /b 1
if not exist "exe_files\AmatsukazeGUI.exe" (
    echo AmatsukazeGUI.exe not found.
    goto failed
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\exe_files\SetupZLUDA.ps1"
if errorlevel 1 goto failed
if not defined HIP_VISIBLE_DEVICES set "HIP_VISIBLE_DEVICES=0"
set "HIP_PATH=%CD%\zluda\rocm"
set "PATH=%HIP_PATH%\bin;%CD%\exe_files;%PATH%"
"%CD%\zluda\zluda.exe" -- "%CD%\exe_files\AmatsukazeGUI.exe" -l standalone
if errorlevel 1 goto failed
exit /b 0

:failed
pause
exit /b 1
