# Package the published Windows host with its matching Direct graphics build.
param([string]$HostDirectory='bin')
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $exe = Join-Path $HostDirectory 'OpenGlass.exe'
    $module = 'graphics/build/dxgi.dll'
    $modulePath = 'Module/OpenGlass.Capture.dll'
    $pluginPath = 'X-Plane/OpenGlass/win_x64/OpenGlass.xpl'
    if ((Get-FileHash -LiteralPath 'xplane/build/OpenGlass.xpl').Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $HostDirectory $pluginPath)).Hash) {
        throw 'Plugin build changed. Publish the matching desktop host before packaging.'
    }
    if ((Get-FileHash -LiteralPath $module).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $HostDirectory $modulePath)).Hash) {
        throw 'Graphics build changed. Publish the matching desktop host before packaging.'
    }
    $version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0]
    if ($version -ne '0.3.4-multi') { throw "Unexpected host version $version" }
    $name = Join-Path $PWD "OpenGlass-$version-win-x64.zip"
    $entries = [ordered]@{'OpenGlass.exe'=$exe; $modulePath=$module
        'Module/README.txt'='docs/MSFS-MODULE.txt'
        'OpenGlass.Windows.dll'=(Join-Path $HostDirectory 'OpenGlass.Windows.dll')
        $pluginPath='xplane/build/OpenGlass.xpl'
        'X-Plane/GUIDE.md'='docs/X-PLANE.md'
    }
    if ((Get-Item -LiteralPath $exe).Length -lt 50MB) { throw 'Use Publish.ps1 for the self-contained Windows release.' }
    foreach ($notice in 'NETCore-LICENSE','NETCore-NOTICES','WindowsDesktop-LICENSE','AspNetCore-LICENSE','AspNetCore-NOTICES') {
        $entries["Licenses/$notice.txt"]=Join-Path $HostDirectory "$notice.txt"
    }
    # Repack from either the checkout or the included Source directory.
    $root = if (Test-Path -LiteralPath 'LICENSE') { '.' } else { '..' }
    foreach ($item in 'AIRCRAFT.txt','QUICK-START.txt') { $entries[$item]=Join-Path $root $item }
    foreach ($item in 'Start-Panels.cmd','Start-MSFS-12.cmd','Start-MSFS-16.cmd','Start-Browser.cmd','Start-LAN.cmd','Start-XP-Timing.cmd','Start-ToLiss.cmd','LICENSE','NOTICE.md','THIRD_PARTY_NOTICES.md','START-HERE.txt') {
        $entries[$item] = Join-Path $root $item
    }
    foreach ($item in Get-Content -LiteralPath SourceFiles.txt) {
        if ($item -notmatch '^[A-Za-z0-9._/-]+$' -or $item -match '(^/|\.\.|(^|/)(bin|obj|local|build|archive)/|\.(exe|dll|png|jpg|zip|log|key)$)') {
            throw "Unexpected package source $item"
        }
        $entries.Add("Source/$item",$item)
    }
    foreach ($path in $entries.Values) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $path" }
    }
    $temp = "$name.partial"
    $zip = [IO.Compression.ZipArchive]::new([IO.File]::Create($temp),[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($item in $entries.GetEnumerator()) {
            $file = (Resolve-Path -LiteralPath $item.Value).Path
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file,"OpenGlass/$($item.Key)") | Out-Null
        }
    } finally { $zip.Dispose() }

    $zip = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
        if ($zip.Entries.Count -ne $entries.Count) { throw 'Unexpected entry count' }
        foreach ($item in $entries.GetEnumerator()) {
            $entry = $zip.GetEntry("OpenGlass/$($item.Key)")
            if (!$entry -or !$entry.Length) { throw "Missing or empty entry $($item.Key)" }
            $data = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $data).Hash } finally { $data.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath $item.Value).Hash) { throw "Bad hash for $($item.Key)" }
        }
        Write-Host "Verified all $($entries.Count) package entries."
    } finally { $zip.Dispose() }
    [IO.File]::Move($temp,$name,$true)
    $hash = (Get-FileHash -LiteralPath $name).Hash
    "$hash  $([IO.Path]::GetFileName($name))" | Set-Content -Encoding ascii -LiteralPath "$name.sha256"
    Get-Item -LiteralPath $name | Select-Object Name,Length
} finally { Pop-Location }
