@echo off
cd /d "%~dp0"
if exist "%~dp0RemoteHost.exe" (
  start "" "%~dp0RemoteHost.exe"
  exit /b 0
)
if not exist "%~dp0tools\cloudflared.exe" (
  echo 正在下载手机流量访问所需的 cloudflared.exe ...
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\download-cloudflared.ps1"
)
dotnet run --project "%~dp0RemoteHost\RemoteHost.csproj"
pause
