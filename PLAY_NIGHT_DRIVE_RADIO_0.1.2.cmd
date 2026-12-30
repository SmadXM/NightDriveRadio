@echo off
setlocal
set "APP=%~dp0releases\0.1.2\NightDriveRadio.exe"
if not exist "%APP%" (echo Night Drive Radio 0.1.2 not found. & pause & exit /b 1)
start "" "%APP%"
