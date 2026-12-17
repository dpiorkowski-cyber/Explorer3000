# Buduje Explorer3000 na Androida (APK) lokalnie.
# Wymagane: SDK .NET 10 z obciążeniem android, JDK 17 i Android SDK - instalacja w docs/HANDOFF-android.md.
# Użycie:   .\build-android.ps1                 (Release, APK w dist\)
#           .\build-android.ps1 -Configuration Debug

param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

# SDK .NET 10 dla użytkownika (systemowe dotnet zostaje na SDK 8 dla desktopu); na CI - dotnet z PATH.
$dotnet = "$env:LOCALAPPDATA\dotnet10\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

# Zmienne tylko na czas tego builda: zostawione w sesji psułyby następny build desktopu (SDK 8 nie zna net10.0-android).
$savedAndroid = $env:Explorer3000Android
$savedJdk = $env:JavaSdkDirectory
try {
    # Core dostaje cel net10.0-android tylko z tą zmienną (Explorer3000.Core.csproj).
    $env:Explorer3000Android = "true"

    # JDK 17 z -t:InstallAndroidDependencies; bez tego build bierze Javę z systemu (tu JDK 25 - nieobsługiwany, albo JRE 8).
    $jdk = "$env:LOCALAPPDATA\Android\jdk-17"
    if (-not $env:JavaSdkDirectory -and (Test-Path $jdk)) { $env:JavaSdkDirectory = $jdk }

    Write-Host "==> Budowanie APK ($Configuration)..." -ForegroundColor Cyan
    & $dotnet publish src/Explorer3000.Android/Explorer3000.Android.csproj -c $Configuration -f net10.0-android -o publish/android
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish nie powiódł się" }
}
finally {
    $env:Explorer3000Android = $savedAndroid
    $env:JavaSdkDirectory = $savedJdk
}

New-Item -ItemType Directory -Force dist | Out-Null
$apk = Get-ChildItem publish/android -Filter *-Signed.apk | Select-Object -First 1
if (-not $apk) { throw "Nie znaleziono podpisanego APK w publish/android" }
Copy-Item $apk.FullName dist/Explorer3000-android.apk -Force
Write-Host "==> Gotowe: dist\Explorer3000-android.apk" -ForegroundColor Green
