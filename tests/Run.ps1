param([switch]$Live)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root '源码'
$icon = Join-Path $root 'ear-auto-connect.ico'
$out = New-Item -ItemType Directory -Path (Join-Path $root ("test-output\" + [Guid]::NewGuid()))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$previous = $env:FREECLIP_LIVE_TEST
try {
    $env:FREECLIP_LIVE_TEST = [int]$Live.IsPresent
    foreach ($name in @('Tests','DriverTests','TrayTests','UnlockTrayTests')) {
        $entry = $name
        $files = (Get-ChildItem -LiteralPath $src -Filter '*.cs').FullName
        if ($name -eq 'DriverTests' -or $name -eq 'UnlockTrayTests') {
            $entry = "FreeClip.$name"
            $classes = @('Headset','Scheduler')
            if ($name -eq 'UnlockTrayTests') { $classes += 'Tray','Storage','Handoff','DisplayWatch' }
            $files = $classes | ForEach-Object { Join-Path $src "$_.cs" }
        }
        $exe = Join-Path $out.FullName "$name.exe"
        $suite = Join-Path $PSScriptRoot "$name.cs"
        & $compiler /nologo /platform:x64 /codepage:65001 /target:exe /optimize+ /reference:System.Web.Extensions.dll "/main:$entry" "/out:$exe" "/win32icon:$icon" $files $suite
        if ($LASTEXITCODE -ne 0) { throw "Compile failed: $name" }
        & $exe
        if ($LASTEXITCODE -ne 0) { throw "Tests failed: $name" }
        Write-Output "PASS $name"
    }
}
finally { $env:FREECLIP_LIVE_TEST = $previous }
