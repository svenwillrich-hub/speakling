@echo off
title Speakling - Lokal
cd /d "%~dp0"
echo.
echo ============================================
echo   Speakling - lokal bauen und starten
echo ============================================
echo.
echo Beim ersten Mal wird das Sprachmodell geladen (rund 660 MB), danach geht es schnell.
echo.
docker compose up -d --build --remove-orphans --wait
if errorlevel 1 (
    echo.
    echo FEHLER: Speakling konnte nicht gestartet werden.
    echo Laeuft Docker Desktop? Details:  docker compose logs
    echo.
    pause
    exit /b 1
)
echo.
echo ============================================
echo   Speakling:  http://localhost:8091
echo   Passwort:   lokal  (oder das aus der Datei .env)
echo.
echo   Nach Aenderungen am Code: start.bat erneut ausfuehren.
echo   Anhalten: stop.bat
echo ============================================
echo.
start "" http://localhost:8091
pause
