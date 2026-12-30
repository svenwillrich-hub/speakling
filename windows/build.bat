@echo off
setlocal
title Speakling - Windows-App bauen
cd /d "%~dp0"
echo.
echo ============================================
echo   Speakling - Windows-App bauen und starten
echo ============================================
echo.
docker build -q --output type=local,dest=dist . || goto :fehler
set ZIEL=%LOCALAPPDATA%\Programs\Speakling
if not exist "%ZIEL%" mkdir "%ZIEL%"
if exist "%ZIEL%\Speakling.exe" start "" /wait "%ZIEL%\Speakling.exe" --beenden
copy /y dist\Speakling.exe "%ZIEL%\" >nul || goto :fehler
start "" "%ZIEL%\Speakling.exe"
echo Fertig. Speakling laeuft und sitzt unten rechts neben der Uhr.
echo Programm: %ZIEL%\Speakling.exe
if not defined OHNE_PAUSE pause
exit /b 0

:fehler
echo.
echo FEHLER: siehe Meldung oben. Laeuft Docker Desktop?
if not defined OHNE_PAUSE pause
exit /b 1
