@echo off
cd /d "%~dp0"
set EXE=%~dp0Release\PerfHud.exe
if not exist "%EXE%" (
    "%USERPROFILE%\.dotnet\dotnet.exe" build "%~dp0PerfHud.csproj" -c Release -o "%~dp0Release"
)
powershell -NoProfile -Command "Start-Process -FilePath 'powershell' -Verb RunAs -WindowStyle Hidden -ArgumentList '-NoProfile','-Command','Get-Process PerfHud -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 250; Start-Process -FilePath ''%EXE%'''"
