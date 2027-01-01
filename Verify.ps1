param([switch]$Full,[string]$NativePackage,[string]$VerifiedPlugin)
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
    if ($NativePackage) {
        # Reuse the two unchanged DLLs from the previous release.
        $native=@(
            @('Module/OpenGlass.Capture.dll','graphics/build/dxgi.dll','336BBAEA18FE82B1636467AE6FAE43D3C89DB8347675EC7B11D8DB0F9E0C2318'),
            @('OpenGlass.Windows.dll','xplane/build/OpenGlass.Windows.dll','FB6CCA8269A6BBBEC7489093B93EEB597A34E4651F8A0B03D7648F77FCE4F368')
        )
        foreach ($entry in $native) {
            $file=Join-Path $NativePackage $entry[0]
            if ((Get-FileHash -LiteralPath $file).Hash -ne $entry[2]) { throw "Unexpected native file $file" }
            Copy-Item -LiteralPath $file -Destination $entry[1] -Force
        }
        Copy-Item -LiteralPath graphics/build/dxgi.dll -Destination graphics/build/standalone-test/version.dll -Force
    }
    if ($VerifiedPlugin) {
        # Preserve the exact 0.3.9 plugin tested in X-Plane, including its build timestamp.
        if ((Get-FileHash -LiteralPath $VerifiedPlugin).Hash -ne '1CF16B5F8C8F84E1EF6FAADC2A7CB695C89CEE8BA031ED7943DB98ED7392089B') {
            throw 'Unexpected X-Plane plugin'
        }
        Copy-Item -LiteralPath $VerifiedPlugin -Destination xplane/build/OpenGlass.xpl -Force
    }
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
