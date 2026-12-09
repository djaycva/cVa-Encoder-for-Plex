@echo off
REM Launcher for Encode-Media.ps1. Bypasses the PowerShell execution policy for this one run and keeps the window open.
REM Extra arguments are passed through, e.g.:  Run-Encode.bat -Quality 18
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Encode-Media.ps1" %*
pause
