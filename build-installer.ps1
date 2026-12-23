# Buduje Explorer3000 i instalator lokalnie.
# Wymagane: .NET 10 SDK oraz Inno Setup 6 (https://jrsoftware.org/isdl.php)
# Użycie:   .\build-installer.ps1 -Version 0.1.0

param(
    [string]$Version = "0.1.0"
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

Write-Host "==> Publikacja aplikacji (self-contained, jeden plik)..." -ForegroundColor Cyan
if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish src/Explorer3000.Windows/Explorer3000.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:Version=$Version -o publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish nie powiódł się" }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) { throw "Nie znaleziono Inno Setup 6. Zainstaluj go z https://jrsoftware.org/isdl.php" }

Write-Host "==> Budowanie instalatora..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" "installer\Explorer3000.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup nie powiódł się" }

Write-Host "==> Gotowe: dist\Explorer3000-Setup-$Version.exe" -ForegroundColor Green
