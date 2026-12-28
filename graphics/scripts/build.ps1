# Panel Relay Direct, unofficial standalone-only modification of the IFreemz build.
param([switch]$RebuildShaders)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$vswhere = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $installation) { throw 'Visual Studio with the C++ x64 tools is required' }
$tools = Get-ChildItem -LiteralPath (Join-Path $installation 'VC\Tools\MSVC') -Directory | Sort-Object Name -Descending | Select-Object -First 1
$compiler = Join-Path $tools.FullName 'bin\Hostx64\x64\cl.exe'
$sdkRoot = 'C:\Program Files (x86)\Windows Kits\10'
# The newest SDK with dxc. Only version folders: the Windows Driver Kit adds Include\wdf, which sorts after them by name.
$sdk = Get-ChildItem -LiteralPath (Join-Path $sdkRoot 'Include') -Directory | Where-Object { $_.Name -match '^\d+(\.\d+){3}$' -and (Test-Path (Join-Path $sdkRoot "bin\$($_.Name)\x64\dxc.exe")) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $sdk) { throw 'A Windows SDK with dxc is required (see BUILDING.md)' }
$dxc = Join-Path $sdkRoot "bin\$($sdk.Name)\x64\dxc.exe"
$rc = Join-Path $sdkRoot "bin\$($sdk.Name)\x64\rc.exe"
$env:INCLUDE = @((Join-Path $tools.FullName 'include'), (Join-Path $sdk.FullName 'ucrt'), (Join-Path $sdk.FullName 'shared'), (Join-Path $sdk.FullName 'um'), (Join-Path $sdk.FullName 'winrt')) -join ';'
$env:LIB = @((Join-Path $tools.FullName 'lib\x64'), (Join-Path $sdkRoot "Lib\$($sdk.Name)\ucrt\x64"), (Join-Path $sdkRoot "Lib\$($sdk.Name)\um\x64")) -join ';'
$env:PATH = (Split-Path $compiler) + ';' + $env:PATH

$minhook = Join-Path $root 'third_party\minhook'
if (-not (Test-Path (Join-Path $minhook 'include\MinHook.h'))) {
    throw 'MinHook source missing. Extract the full Direct source archive first.'
}
$build = Join-Path $root 'build'
New-Item -ItemType Directory -Path $build -Force | Out-Null
Push-Location $build
try {
    & $compiler /nologo /c /TC /W3 /MT /O2 (Join-Path $minhook 'src\buffer.c') (Join-Path $minhook 'src\hook.c') (Join-Path $minhook 'src\trampoline.c') (Join-Path $minhook 'src\hde\hde64.c')
    if ($LASTEXITCODE) { throw 'MinHook compilation failed' }
    # Shaders -> one generated header (32 display-slot variants of the map shader, flat/brightness/VR/screen-t0/plain, + compute passes).
    if ($RebuildShaders -or !(Test-Path overlay_shaders.h)) {
    $headers = @()
    foreach ($slot in 0..31) {
        & $dxc -T ps_6_6 -HV 2021 -E main -D "DISPLAY_SLOT=$slot" -WX -O3 -Fh "map_ps_$slot.h" -Vn "map_ps_$slot" (Join-Path $root 'src\display_map.hlsl')
        if ($LASTEXITCODE) { throw "Map shader $slot failed" }
        $headers += "map_ps_$slot.h"
        & $dxc -T ps_6_6 -HV 2021 -E main -D "DISPLAY_SLOT=$slot" -D BRIGHTNESS=1 -WX -O3 -Fh "map_ps_b_$slot.h" -Vn "map_ps_b_$slot" (Join-Path $root 'src\display_map.hlsl')
        if ($LASTEXITCODE) { throw "Brightness map shader $slot failed" }
        $headers += "map_ps_b_$slot.h"
        & $dxc -T ps_6_6 -HV 2021 -E main -D "DISPLAY_SLOT=$slot" -D VR=1 -WX -O3 -Fh "map_ps_vr_$slot.h" -Vn "map_ps_vr_$slot" (Join-Path $root 'src\display_map.hlsl')
        if ($LASTEXITCODE) { throw "VR map shader $slot failed" }
        $headers += "map_ps_vr_$slot.h"
        & $dxc -T ps_6_6 -HV 2021 -E main -D "DISPLAY_SLOT=$slot" -D VR=1 -D BRIGHTNESS=1 -WX -O3 -Fh "map_ps_vr_b_$slot.h" -Vn "map_ps_vr_b_$slot" (Join-Path $root 'src\display_map.hlsl')
        if ($LASTEXITCODE) { throw "VR brightness map shader $slot failed" }
        $headers += "map_ps_vr_b_$slot.h"
        & $dxc -T ps_6_6 -HV 2021 -E main -D "DISPLAY_SLOT=$slot" -D SCREEN_T0=1 -WX -O3 -Fh "map_ps_t0_$slot.h" -Vn "map_ps_t0_$slot" (Join-Path $root 'src\display_map.hlsl')
        if ($LASTEXITCODE) { throw "Screen-t0 map shader $slot failed" }
        $headers += "map_ps_t0_$slot.h"
        & $dxc -T ps_6_6 -HV 2021 -E main -D "DISPLAY_SLOT=$slot" -D VR=1 -D SCREEN_T0=1 -WX -O3 -Fh "map_ps_vr_t0_$slot.h" -Vn "map_ps_vr_t0_$slot" (Join-Path $root 'src\display_map.hlsl')
        if ($LASTEXITCODE) { throw "VR screen-t0 map shader $slot failed" }
        $headers += "map_ps_vr_t0_$slot.h"
        & $dxc -T ps_6_6 -HV 2021 -E main -D "DISPLAY_SLOT=$slot" -D PLAIN=1 -WX -O3 -Fh "map_ps_p_$slot.h" -Vn "map_ps_p_$slot" (Join-Path $root 'src\display_map.hlsl')
        if ($LASTEXITCODE) { throw "Plain map shader $slot failed" }
        $headers += "map_ps_p_$slot.h"
    }
    # Screen capture: the screen texture's colour at the moment the sim draws it (flat; standard and screen-t0 variants).
    & $dxc -T ps_6_6 -HV 2021 -E main -D DISPLAY_SLOT=0 -D COLOUR=1 -WX -O3 -Fh 'map_colour_ps.h' -Vn 'map_colour_ps' (Join-Path $root 'src\display_map.hlsl')
    if ($LASTEXITCODE) { throw 'Colour capture shader failed' }
    & $dxc -T ps_6_6 -HV 2021 -E main -D DISPLAY_SLOT=0 -D COLOUR=1 -D SCREEN_T0=1 -WX -O3 -Fh 'map_colour_ps_t0.h' -Vn 'map_colour_ps_t0' (Join-Path $root 'src\display_map.hlsl')
    if ($LASTEXITCODE) { throw 'Screen-t0 colour capture shader failed' }
    $headers += 'map_colour_ps.h', 'map_colour_ps_t0.h'
    foreach ($pass in 'zero', 'fit', 'solve', 'composite', 'clear', 'glass_filter', 'restore', 'total', 'bounds', 'find', 'find_output', 'arguments') {
        & $dxc -T cs_6_6 -HV 2021 -E $pass -WX -O3 -Fh "cs_$pass.h" -Vn "cs_$pass" (Join-Path $root 'src\overlay.hlsl')
        if ($LASTEXITCODE) { throw "Compute pass $pass failed" }
        $headers += "cs_$pass.h"
    }
    # The passes with 64-bit integers or double precision, for GPUs without them (COMPAT in overlay.hlsl).
    foreach ($pass in 'fit', 'solve', 'total') {
        & $dxc -T cs_6_6 -HV 2021 -D COMPAT=1 -E $pass -WX -O3 -Fh "cs_$($pass)_plain.h" -Vn "cs_$($pass)_plain" (Join-Path $root 'src\overlay.hlsl')
        if ($LASTEXITCODE) { throw "Compute pass $pass (plain) failed" }
        $headers += "cs_$($pass)_plain.h"
    }
    Set-Content -LiteralPath 'overlay_shaders.h' -Value (@('#pragma once') + ($headers | ForEach-Object { "#include `"$_`"" }))
    }
    # Version resources (file properties in Explorer, and ReShade's add-on list: name, author, version).
    & $rc /nologo /I (Join-Path $root 'src') /I (Join-Path $sdk.FullName 'um') /I (Join-Path $sdk.FullName 'shared') /fo version.res (Join-Path $root 'src\version.rc')
    if ($LASTEXITCODE) { throw 'Version resource failed' }
    & $rc /nologo /D GLASS_RESHADE_ADDON /I (Join-Path $root 'src') /I (Join-Path $sdk.FullName 'um') /I (Join-Path $sdk.FullName 'shared') /fo version_addon.res (Join-Path $root 'src\version.rc')
    if ($LASTEXITCODE) { throw 'Add-on version resource failed' }
    # The fix is compiled once and linked into both versions; only how it gets loaded differs (src\host.hpp).
    $sources = 'glass_cockpit_dlss_fix.cpp', 'performance.cpp', 'status_report.cpp', 'vtable_slots.cpp', 'dxgi_proxy.cpp', 'proxy_exports.cpp' | ForEach-Object { Join-Path $root "src\$_" }
    & $compiler /nologo /std:c++20 /EHsc /W4 /WX /MT /O2 /permissive- /c /I $build /I (Join-Path $minhook 'include') $sources
    if ($LASTEXITCODE) { throw 'Compilation failed' }
    $fix = 'glass_cockpit_dlss_fix.obj', 'performance.obj', 'status_report.obj', 'vtable_slots.obj', 'buffer.obj', 'hook.obj', 'trampoline.obj', 'hde64.obj'
    # The standalone's pass-through exports of version.dll and winmm.dll (src\proxy_exports.asm), for installing it under
    # those names.
    & (Join-Path (Split-Path $compiler) 'ml64.exe') /nologo /c /Fo proxy_exports_asm.obj (Join-Path $root 'src\proxy_exports.asm')
    if ($LASTEXITCODE) { throw 'Export stubs failed' }
    # Standalone. No dxgi.lib: this DLL is dxgi.dll and passes its exports through to the system's (src\dxgi_proxy.cpp,
    # src\dxgi.def). /NOIMPLIB: an import library named dxgi.lib here would be linked into the test host and the add-on
    # instead of the SDK's.

    & $compiler /nologo /LD $fix dxgi_proxy.obj proxy_exports.obj proxy_exports_asm.obj version.res /link /DEF:"$root\src\dxgi.def" /NOIMPLIB d3d12.lib advapi32.lib user32.lib gdi32.lib shell32.lib ole32.lib windowscodecs.lib /OUT:dxgi.dll
    if ($LASTEXITCODE) { throw 'dxgi.dll link failed' }
    if ($env:PANEL_TEST -eq '1') {
        $test = Join-Path $build 'standalone-test'
        New-Item -ItemType Directory -Force $test | Out-Null
        & $compiler /nologo /std:c++20 /EHsc /O2 /MT /Fe:"$test\FlightSimulator2024.exe" (Join-Path $root '..\tests\fixture.cpp') /link d3d12.lib dxgi.lib version.lib
        if ($LASTEXITCODE) {throw 'Fixture compilation failed'}
        Copy-Item dxgi.dll "$test\version.dll" -Force
        Set-Content -LiteralPath "$test\fixture_ps.cso" -Value 'offline-fixture'
    }
} finally { Pop-Location }
