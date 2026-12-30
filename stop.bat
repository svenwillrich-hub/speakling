@echo off
title Speakling - Stop
cd /d "%~dp0"
docker compose down
if errorlevel 1 (
    echo FEHLER: Der Container liess sich nicht stoppen.
    pause
    exit /b 1
)
echo Speakling ist gestoppt.
pause
