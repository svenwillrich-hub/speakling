@echo off
setlocal
title Speakling - Windows-App bauen
cd /d "%~dp0"
echo.
echo ============================================
echo   Speakling - Windows-App bauen und starten
echo ============================================
echo.
docker build -q --output type=local,dest=.. . || goto :fehler
start "" "..\Speakling.exe"
echo Fertig. Speakling laeuft und sitzt unten rechts neben der Uhr.
echo Programm: Speakling.exe im Projektordner, zum Doppelklicken und Weitergeben.
if not defined OHNE_PAUSE pause
exit /b 0

:fehler
echo.
echo FEHLER: siehe Meldung oben. Laeuft Docker Desktop?
if not defined OHNE_PAUSE pause
exit /b 1
