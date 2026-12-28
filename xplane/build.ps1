# Windows x64, official X-Plane SDK. Keep SDK and fixture out of the archive.
param([switch]$Test)
$ErrorActionPreference='Stop'
$root = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $root | Out-Null
$zip = Join-Path $root 'XPSDK440-r2.zip'
if (!(Test-Path -LiteralPath $zip)) {
    Invoke-WebRequest 'https://github.com/X-Plane/xpsdk/releases/download/xpsdk_4.4.0-r2/XPSDK440-r2.zip' -OutFile $zip
}
if ((Get-FileHash -LiteralPath $zip).Hash -ne 'f27e8b5cd9d07d9c907709380fefe9f12b3d8a650855400bba7026ffbc3a4a74') {
    throw 'Unexpected X-Plane SDK checksum'
}
Expand-Archive -LiteralPath $zip -DestinationPath $root -Force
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


$env:INCLUDE = @((Join-Path $tools.FullName 'include'), (Join-Path $sdk.FullName 'ucrt'), (Join-Path $sdk.FullName 'shared'), (Join-Path $sdk.FullName 'um'), (Join-Path $sdk.FullName 'winrt')) -join ';'
$env:LIB = @((Join-Path $tools.FullName 'lib\x64'), (Join-Path $sdkRoot "Lib\$($sdk.Name)\ucrt\x64"), (Join-Path $sdkRoot "Lib\$($sdk.Name)\um\x64")) -join ';'
$env:PATH = (Split-Path $compiler) + ';' + $env:PATH


Push-Location $root
try {
    $env:INCLUDE += ';' + (Join-Path $sdk.FullName 'cppwinrt')
    & $compiler /nologo /std:c++20 /O2 /MT /W4 /WX /EHsc /LD ..\..\host\WindowCapture.cpp /link /OUT:OpenGlass.Windows.dll windowsapp.lib d3d11.lib dwmapi.lib user32.lib
    if ($LASTEXITCODE) { throw 'Desktop instrument capture build failed' }
    $flags = @('/nologo','/std:c++20','/O2','/MT','/W4','/WX','/EHsc','/DIBM=1','/DXPLM200','/DXPLM210','/DXPLM300','/DXPLM301','/DXPLM303','/DXPLM400','/DXPLM410','/DXPLM411','/DXPLM420','/DXPLM430','/ISDK\CHeaders\XPLM')
    & (Join-Path $sdkRoot "bin\$($sdk.Name)\x64\rc.exe") /nologo /fo plugin.res ..\plugin.rc
    if ($LASTEXITCODE) { throw 'X-Plane version resource failed' }
    & $compiler @flags /LD ..\plugin.cpp plugin.res /link /OUT:OpenGlass.xpl SDK\Libraries\Win\XPLM_64.lib opengl32.lib
    if ($LASTEXITCODE) { throw 'X-Plane plugin build failed' }
    if ($Test) {
        & $compiler @flags /DOPENGLASS_TEST ..\fixture.cpp /link /OUT:Fixture.exe opengl32.lib user32.lib gdi32.lib
        if ($LASTEXITCODE) { throw 'X-Plane OpenGL fixture build failed' }
    }
} finally { Pop-Location }
