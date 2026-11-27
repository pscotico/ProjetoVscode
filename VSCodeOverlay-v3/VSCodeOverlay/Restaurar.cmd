@echo off
cd /d "%~dp0"
if not exist VSCodeOverlay.exe goto falta
start "" /wait VSCodeOverlay.exe --restore
exit /b 0
:falta
echo Rode Compilar.cmd primeiro.
pause
