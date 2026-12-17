$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$app = Join-Path $dir 'FreeClipReconnect.exe'
$icon = Join-Path $dir 'ear-auto-connect.ico'
$files = (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs').FullName
& $compiler /nologo /platform:x64 /codepage:65001 /target:winexe /optimize+ "/win32icon:$icon" /reference:System.Web.Extensions.dll "/out:$app" $files
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Get-Item -LiteralPath $app | Select-Object Name,Length,LastWriteTime
