param([string]$Zig = 'zig')

$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'prebuilt'
New-Item -ItemType Directory -Force $out | Out-Null
$target = Join-Path $out 'modemtel-voice-bridge'

& $Zig cc -target arm-linux-musleabihf -mcpu=cortex_a7 -Os -s -static -Wall -Wextra -Werror -o $target (Join-Path $PSScriptRoot 'voice-bridge.c')
if ($LASTEXITCODE -ne 0) { throw "build failed with exit code $LASTEXITCODE" }

$hash = (Get-FileHash $target -Algorithm SHA256).Hash.ToLower()
Set-Content -LiteralPath "$target.sha256" -Value "$hash  modemtel-voice-bridge" -Encoding ASCII
"built $target ($((Get-Item $target).Length) bytes)"
"sha256 $hash"
