@echo off
setlocal
title Speakling - Release
cd /d "%~dp0"
echo.
echo ============================================
echo   Speakling - Release: main -^> GitHub -^> Server
echo ============================================
echo.
for /f "delims=" %%b in ('git rev-parse --abbrev-ref HEAD') do set BRANCH=%%b
if /i not "%BRANCH%"=="main" (
    echo FEHLER: Du bist auf "%BRANCH%". Releases laufen immer vom Branch "main".
    pause
    exit /b 1
)
echo Geaenderte Dateien (das Repository ist OEFFENTLICH):
git status --short
echo.
echo Noch nicht auf GitHub:
git fetch -q origin || goto :fehler
git --no-pager log --oneline origin/main..main
echo.
choice /c JN /m "Lokal getestet und jetzt live schalten"
if errorlevel 2 exit /b 0

py -3 -B scripts\gleichstand.py || goto :fehler
git add -A
git diff --cached --quiet && goto :push
set /p TEXT=Kurz: Was ist neu? 
if not defined TEXT set TEXT=Aenderungen
git commit -q -m "%TEXT%" || goto :fehler
:push
echo [1/2] Push zu GitHub ...
git push -u origin main || goto :fehler
echo [2/2] Ausrollen ...
py -3 -B scripts\deploy.py ausrollen || goto :fehler
echo.
echo Fertig. Zurueck zur vorherigen Fassung:  py -3 scripts\deploy.py zurueck
pause
exit /b 0

:fehler
echo.
echo FEHLER: siehe Meldung oben.
pause
exit /b 1
