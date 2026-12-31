param([string]$Zig = 'zig', [switch]$TestOnly)

$ErrorActionPreference = 'Stop'

function Build([string]$Folder, [string]$Name, [string[]]$Options, [string[]]$Sources) {
    $out = Join-Path $PSScriptRoot $Folder
    New-Item -ItemType Directory -Force $out | Out-Null
    $target = Join-Path $out $Name
    & $Zig cc @Options -Wall -Wextra -Werror -o $target @($Sources | ForEach-Object { Join-Path $PSScriptRoot $_ })
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
    $hash = (Get-FileHash $target -Algorithm SHA256).Hash.ToLower()
    if ($Folder -eq 'prebuilt') { Set-Content -LiteralPath "$target.sha256" -Value "$hash  $Name" -Encoding ASCII }
    "built $Name ($((Get-Item $target).Length) bytes) sha256 $hash"
}

Build 'work' 'core-test.exe' @('-target', 'x86_64-windows-gnu', '-O1', '-fsanitize=undefined', '-fsanitize-trap=undefined') @('core.c', 'core-test.c')
& (Join-Path $PSScriptRoot 'work\core-test.exe')
if ($LASTEXITCODE -ne 0) { throw 'core test failed' }
if (-not $TestOnly) {
    Build 'prebuilt' 'modemtel-keys' @('-target', 'arm-linux-musleabihf', '-mcpu=cortex_a7', '-Os', '-s', '-static', '-D_GNU_SOURCE') @('core.c', 'modem.c', 'self_test.c')
}
