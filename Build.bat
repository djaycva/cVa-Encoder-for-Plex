@echo off
setlocal
REM Builds Encode Media into dist\
REM   dist\EncodeMedia.exe (+ Encode-Media.ps1, Run-Encode.bat)  - runs straight from here, using tools\ in this folder
REM   dist\EncodeMedia-Setup-<version>.exe                        - the installer (needs Inno Setup 6.3 or later)
REM Usage:  Build.bat            build both
REM         Build.bat exe        build the app only
REM Add "nopause" anywhere to skip the final pause.
cd /d "%~dp0"
set "PAUSE=pause"
set "ONLYEXE="
for %%A in (%*) do (
    if /i "%%~A"=="nopause" set "PAUSE="
    if /i "%%~A"=="exe" set "ONLYEXE=1"
)

if not exist "installer\EncodeMedia.ico" (
    echo Drawing the icon ...
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "installer\Make-Icon.ps1" || goto :fail
)

if defined ONLYSETUP (
    if not exist "dist\EncodeMedia.exe" (
        echo dist\EncodeMedia.exe is missing - run Build.bat exe first.
        goto :fail
    )
    goto :setup
)

set "CSC=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "dist" mkdir "dist"
echo Compiling EncodeMedia.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /win32icon:installer\EncodeMedia.ico /out:dist\EncodeMedia.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll src\EncodeMedia.cs || goto :fail
copy /y src\Encode-Media.ps1 dist\ >nul || goto :fail
copy /y src\Run-Encode.bat dist\ >nul || goto :fail
if defined ONLYEXE goto :done

set "ISCC="
for %%P in ("%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" "%ProgramFiles%\Inno Setup 6\ISCC.exe" "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe") do (
    if not defined ISCC if exist %%P set "ISCC=%%~P"
)
if not defined ISCC (
    echo Inno Setup 6 was not found, so only the app was built. Install it with:  winget install -e --id JRSoftware.InnoSetup
    goto :fail
)
for %%F in (tools\ffmpeg\ffmpeg.exe tools\ffmpeg\ffprobe.exe tools\dovi_tool\dovi_tool.exe tools\hdr10plus_tool\hdr10plus_tool.exe) do (
    if not exist "%%F" (
        echo Missing %%F - see README.md for where to get the tools.
        goto :fail
    )
)
echo Building the installer ...
"%ISCC%" /Q "installer\EncodeMedia.iss" || goto :fail

:done
echo.
echo Done. Output is in %~dp0dist
%PAUSE%
exit /b 0

:fail
echo.
echo Build failed.
%PAUSE%
exit /b 1
