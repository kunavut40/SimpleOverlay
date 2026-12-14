@echo off
cd /d "%~dp0"
set EXE=%~dp0Release\PerfHud.exe
if not exist "%EXE%" (
    "%USERPROFILE%\.dotnet\dotnet.exe" build "%~dp0PerfHud.csproj" -c Release -o "%~dp0Release"
)
start "" "%EXE%"
