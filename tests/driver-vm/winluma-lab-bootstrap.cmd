@echo off
if /i not "%COMPUTERNAME%"=="WINLUMALAB" exit /b 2
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0guest.ps1" -Bootstrap
exit /b %ERRORLEVEL%
