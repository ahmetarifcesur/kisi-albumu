@echo off
chcp 65001 >nul
cd /d "%~dp0src\KisiAlbumu"
title Kişi Albümü
echo.
echo   Kişi Albümü başlatılıyor... (ilk açılış derleme nedeniyle biraz sürebilir)
echo.
dotnet run -c Release
if errorlevel 1 pause
