@echo off
cd /d "%~dp0"
set EXE=%~dp0Release\SimpleOverlay.exe
if not exist "%EXE%" (
    "%USERPROFILE%\.dotnet\dotnet.exe" build "%~dp0SimpleOverlay.csproj" -c Release -o "%~dp0Release"
)
start "" "%EXE%"
