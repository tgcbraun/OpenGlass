param([switch]$Full)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
function Assert-OfflineFixtureSafe {
    if (Get-Process -Name FlightSimulator2024 -ErrorAction SilentlyContinue) {
        throw 'Close MSFS 2024 before -Full. The WARP fixture uses the simulator process name.'
    }
}
Push-Location $PSScriptRoot
$priorTest = $env:PANEL_TEST
try {
    node tests/catalog.mjs
    node tests/gauge.mjs
    if (!$Full) { return }
    Assert-OfflineFixtureSafe
    $env:PANEL_TEST='1'
    pwsh -NoProfile -File ./graphics/scripts/build.ps1
    pwsh -NoProfile -File ./xplane/build.ps1 -Test
    pwsh -NoProfile -File ./Publish.ps1
    Assert-OfflineFixtureSafe
    node tests/host-smoke.mjs
    node tests/host-smoke.mjs bin/OpenGlass.exe Start-MSFS-12.cmd
    Assert-OfflineFixtureSafe
    node tests/xplane.mjs
    node tests/xplane-rate.mjs
    node tests/xplane.mjs --xp-timing
    node tests/xplane.mjs --toliss
    Assert-OfflineFixtureSafe
    node tests/direct.mjs
    pwsh -NoProfile -File ./tests/pixels.ps1
    Assert-OfflineFixtureSafe
    dotnet run --project ./tests/PresenterTests.csproj -c Release -p:UseSharedCompilation=false
    Assert-OfflineFixtureSafe
    dotnet run --no-build --project ./tests/PresenterTests.csproj -c Release -- --four-rate 24 10
    pwsh -NoProfile -File ./Package.ps1
    Write-Host 'Full offline verification passed. No simulator installation performed.'
} finally {
    $env:PANEL_TEST = $priorTest
    Pop-Location
}
