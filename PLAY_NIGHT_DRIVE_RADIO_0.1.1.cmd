@echo off
setlocal
set "RELEASE=%~dp0releases\0.1.1"
set "EXE=%RELEASE%\NightDriveRadio.exe"
if not exist "%EXE%" (
    echo Night Drive Radio V0.1.1 release is not available yet.
    echo Expected executable:
    echo "%EXE%"
    pause
    exit /b 1
)
start "" /D "%RELEASE%" "%EXE%"
exit /b %errorlevel%
