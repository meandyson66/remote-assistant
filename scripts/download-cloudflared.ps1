$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$toolsDir = Join-Path $root "tools"
$target = Join-Path $toolsDir "cloudflared.exe"
$url = "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe"

New-Item -ItemType Directory -Force -Path $toolsDir | Out-Null

if (Test-Path $target) {
    Write-Host "cloudflared.exe 已存在：$target"
    exit 0
}

Write-Host "正在下载 cloudflared.exe ..."
Invoke-WebRequest -Uri $url -OutFile $target -UseBasicParsing
Write-Host "已保存：$target"
