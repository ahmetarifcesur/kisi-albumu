@echo off
rem Kisi Albumu kurulumu / guncelleme. Kaldirmak icin: Kur.bat -Kaldir
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Kur.ps1" %*
echo.
pause
