$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
foreach($fixture in 'readback','second'){
    $picture=[System.Drawing.Bitmap]::new((Resolve-Path "$PSScriptRoot\..\graphics\build\standalone-test\$fixture.png").Path)
    try{
        $expected=if($fixture -eq 'readback'){'240,46,31','20,204,120','28,97,247','252,184,46'}else{@('28,97,247') * 4}
        $index=0
        foreach($x in 102,300,500,700) {
            $c=$picture.GetPixel($x,100)
            if("$($c.R),$($c.G),$($c.B)" -ne $expected[$index]){throw "Unexpected RGB on $fixture at $x,100"}
            $index++
        }
        Write-Output "$fixture passed all four RGB samples."
    } finally { $picture.Dispose() }
}
