$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "RemoteHost\RemoteHost.csproj"
$cloudflared = Join-Path $root "tools\cloudflared.exe"
$publishDir = Join-Path $root "dist\RemoteHost-portable"
$zipPath = Join-Path $root "dist\RemoteHost-portable-win-x64.zip"

if (-not (Test-Path $cloudflared)) {
    & (Join-Path $PSScriptRoot "download-cloudflared.ps1")
}

if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}
if (Test-Path $zipPath) {
    Remove-Item $zipPath -Force
}

New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

dotnet publish $project `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $publishDir

Copy-Item $cloudflared (Join-Path $publishDir "cloudflared.exe") -Force
Copy-Item (Join-Path $root "packaging\启动远程助手.bat") (Join-Path $publishDir "启动远程助手.bat") -Force
Copy-Item (Join-Path $root "packaging\使用说明.txt") (Join-Path $publishDir "使用说明.txt") -Force

Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -Force

Write-Host "便携包已生成："
Write-Host $publishDir
Write-Host $zipPath
