@echo off
rem Restaure la barre des taches, l'animation de reduction et le fond d'ecran d'origine.
taskkill /im MacSkin.exe /f >nul 2>&1
set "EXE=%LOCALAPPDATA%\Programs\MacSkin\MacSkin.exe"
if exist "%~dp0MacSkin.exe" set "EXE=%~dp0MacSkin.exe"
"%EXE%" --restore
echo Barre des taches, animations et fond d'ecran restaures.
pause
