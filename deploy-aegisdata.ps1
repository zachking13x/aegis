# Deploys the latest AEGIS build. Two things ship here:
#   1) Fixed data path: your data moves to %USERPROFILE%\AegisData (a folder the Claude sandbox can't redirect),
#      so the "data rolled back after reboot" split can never happen again. Your old %APPDATA%\Aegis is kept.
#   2) Wall mode (projector): tray -> "Wall display" to pick the projector, then "Wall mode (projector)".
# RUN IN A NORMAL PowerShell (Start menu -> Windows PowerShell), NOT the terminal inside the Claude app.
$ErrorActionPreference = 'Stop'
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
$proj   = 'C:\Users\Zachk\source\repos\Aegis\Aegis.App\Aegis.App.csproj'
$exe    = 'C:\Users\Zachk\source\repos\Aegis\Aegis.App\bin\Debug\net8.0-windows10.0.19041.0\Aegis.exe'

Write-Host "1/3  Stopping AEGIS (frees the DLL lock so it can build)..."
Get-Process -Name Aegis -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

Write-Host "2/3  Building the new AEGIS..."
& $dotnet build $proj -v minimal -nologo
if ($LASTEXITCODE -ne 0) { Write-Host "BUILD FAILED - AEGIS was NOT relaunched. Nothing changed." -ForegroundColor Red; exit 1 }

Write-Host "3/3  Launching AEGIS (first run copies your data into %USERPROFILE%\AegisData)..."
Start-Process $exe -ArgumentList '--autostart'
Start-Sleep -Seconds 7

$hasData = Test-Path (Join-Path $env:USERPROFILE 'AegisData\memory.db')
Write-Host ""
if ($hasData) { Write-Host "DONE. Your data now lives in $env:USERPROFILE\AegisData and is sandbox-proof." -ForegroundColor Green }
else { Write-Host "Launched, but AegisData\memory.db not seen yet - give it a few seconds, then tell Claude to check." -ForegroundColor Yellow }
