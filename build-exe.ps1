# Builds a standalone single-file Windows x64 executable with all game data and branding embedded.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"

dotnet publish (Join-Path $root "src\RoseOnlineTool.App\RoseOnlineTool.App.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -p:PublishSingleFile=true `
    -o $dist

Write-Host ""
Write-Host "Published standalone executable:" -ForegroundColor Green
Get-Item (Join-Path $dist "RoseOnlineTool.exe") | Select-Object FullName, Length
