# Publish one ready-to-run Windows build, with the licenses of the exact packs used.
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
Push-Location $PSScriptRoot
try {
    dotnet publish ./host/PanelRelay.csproj -c Release -o bin -p:UseSharedCompilation=false --self-contained true -p:IncludeNativeLibrariesForSelfExtract=true
    $assets=Get-Content -Raw host/obj/project.assets.json | ConvertFrom-Json -AsHashtable
    $deps=Get-Content -Raw host/bin/Release/net10.0-windows/win-x64/OpenGlass.deps.json | ConvertFrom-Json -AsHashtable
    foreach($runtime in 'NETCore','WindowsDesktop','AspNetCore'){
        $package="Microsoft.$runtime.App.Runtime.win-x64"
        $match=@($deps.libraries.Keys | Where-Object { $_ -like "runtimepack.$package/*" })
        if ($match.Count -ne 1) {throw "Missing runtime pack $package"}
        $version=$match[0].Split('/')[1]
        $dir=$assets.packageFolders.Keys | ForEach-Object { Join-Path $_ "$package/$version" } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$dir) {throw "Missing runtime notices for $package"}
        $license=if($runtime -eq 'WindowsDesktop'){'LICENSE'}else{'LICENSE.TXT'}
        Copy-Item -LiteralPath (Join-Path $dir $license) -Destination "bin/$runtime-LICENSE.txt"
        if ($runtime -ne 'WindowsDesktop') {
            Copy-Item -LiteralPath (Join-Path $dir 'THIRD-PARTY-NOTICES.TXT') -Destination "bin/$runtime-NOTICES.txt"
        }
    }
} finally { Pop-Location }
