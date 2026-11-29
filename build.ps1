# BoltWebControl build script
# Gebruik: .\build.ps1               → alles bouwen
#          .\build.ps1 -Run web      → BoltWebControl (console) starten
#          .\build.ps1 -Run app      → BoltWebControl.App (statusvenster) starten
#          .\build.ps1 -Run tray     → BoltWebControl.App --tray (alleen tray) starten
#          .\build.ps1 -Run audio    → BoltAudioBridge starten

param([string]$Run = "")

$ErrorActionPreference = "Stop"
$slnRoot   = $PSScriptRoot
$webProj   = "src\BoltWebControl\BoltWebControl.csproj"
$appProj   = "src\BoltWebControl.App\BoltWebControl.App.csproj"
$audioProj = "src\BoltAudioBridge\BoltAudioBridge.csproj"

function Build($proj, $label) {
    Write-Host "`n=== $label bouwen ===" -ForegroundColor Cyan
    dotnet build $proj -c Debug
    if ($LASTEXITCODE -ne 0) {
        Write-Host "BUILD MISLUKT: $label" -ForegroundColor Red
        exit 1
    }
    Write-Host "$label build geslaagd ✓" -ForegroundColor Green
}

Build $webProj   "BoltWebControl"
Build $appProj   "BoltWebControl.App"
Build $audioProj "BoltAudioBridge"

Write-Host "`nAlle builds geslaagd ✓" -ForegroundColor Green

switch ($Run.ToLower()) {
    "web"   { Write-Host "=== BoltWebControl (console) starten ===" -ForegroundColor Cyan
              dotnet run --project $webProj --no-build }
    "app"   { Write-Host "=== BoltWebControl.App (statusvenster) starten ===" -ForegroundColor Cyan
              dotnet run --project $appProj --no-build }
    "tray"  { Write-Host "=== BoltWebControl.App (alleen tray) starten ===" -ForegroundColor Cyan
              dotnet run --project $appProj --no-build -- --tray }
    "audio" { Write-Host "=== BoltAudioBridge starten ===" -ForegroundColor Cyan
              dotnet run --project $audioProj --no-build }
}
