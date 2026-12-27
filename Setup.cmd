@echo off
rem Double-click to set up FreeExtend on this PC (safe to run again). Details: tools\setup.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\setup.ps1" %*
pause
