@echo off
rem Kisi Albumu baslatici. Bu dosyada bilerek Turkce karakter yok: cmd, UTF-8 karakterli .bat satirlarini bozabiliyor.
cd /d "%~dp0src\KisiAlbumu" || goto :hata
title Kisi Albumu
echo.
echo   Kisi Albumu baslatiliyor... (ilk acilista derleme biraz surebilir)
echo   Tarayici kendiliginden acilacak. Uygulamayi kullanirken BU PENCEREYI KAPATMA.
echo.
dotnet run -c Release
if errorlevel 1 goto :hata
goto :eof

:hata
echo.
echo   Uygulama baslatilamadi. Yukaridaki hata mesajini kontrol et.
pause
