param(
    [string]$Zig = 'zig',
    [string]$WorkDir = (Join-Path $PSScriptRoot 'work'),
    [string]$Revision = '48483f7d5c25038951acaee2adc70141f80be0cf',
    [Parameter(Mandatory = $true)][string]$PicoLibrary
)

$ErrorActionPreference = 'Stop'
$source = Join-Path $WorkDir 'meta-qcom'
$output = Join-Path $WorkDir 'out'
$PicoLibrary = (Resolve-Path $PicoLibrary).Path

function Invoke-Git([string[]]$Arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & git @Arguments 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($code -ne 0) { throw "git $($Arguments -join ' ') failed with exit code $code" }
}

New-Item -ItemType Directory -Force $WorkDir, $output | Out-Null
if (-not (Test-Path $source)) {
    Invoke-Git @('clone', '-c', 'core.autocrlf=false', 'https://github.com/the-modem-distro/meta-qcom.git', $source)
}
if (& git -C $source status --porcelain) {
    throw "$source has local changes. Delete it or use another -WorkDir."
}
Invoke-Git @('-C', $source, 'checkout', '--detach', $Revision)

$patches = Get-ChildItem (Join-Path $PSScriptRoot 'patches') -Filter *.patch | Sort-Object Name
try {
    foreach ($patch in $patches) { Invoke-Git @('-C', $source, 'apply', $patch.FullName) }

    Copy-Item $PicoLibrary (Join-Path $output 'libttspico.so') -Force
    $files = Join-Path $source 'recipes-modem\openqti\files'
    $names = 'chat_helpers audio2text nas_client voice_client dms_client wds_client space_mon thermal config scheduler pico2aud qmi timesync call command proxy sms tracking helpers atfwd logger md5sum ipc audio mixer pcm openqti'.Split(' ')
    $binary = Join-Path $output 'openqti'
    $arguments = @(
        'cc', '-target', 'arm-linux-gnueabihf.2.35', '-mcpu=cortex_a7', '-O2', '-s', '-std=gnu11',
        '-fno-sanitize=undefined', '-U_FORTIFY_SOURCE', '-Wno-everything',
        '-Wno-error=implicit-function-declaration', '-Wno-error=int-conversion', '-Wno-error=incompatible-pointer-types',
        '-I', (Join-Path $files 'inc'), '-I', (Join-Path $source 'recipes-tts\libttspico\files')
    )
    $arguments += $names | ForEach-Object { Join-Path $files "src\$_.c" }
    $arguments += @('-o', $binary, '-L', $output, '-lpthread', '-lttspico')
    & $Zig @arguments
    if ($LASTEXITCODE -ne 0) { throw "build failed with exit code $LASTEXITCODE" }
}
finally {
    Invoke-Git @('-C', $source, 'checkout', '--', '.')
}

"built $binary ($((Get-Item $binary).Length) bytes)"
"sha256 $((Get-FileHash $binary -Algorithm SHA256).Hash.ToLower())"
