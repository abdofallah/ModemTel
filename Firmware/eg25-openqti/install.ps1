param(
    [ValidateSet('Status', 'Install', 'Restore')][string]$Action = 'Status',
    [string]$Adb = 'adb',
    [string]$Binary = (Join-Path $PSScriptRoot 'work\out\openqti'),
    [string]$BackupDir = (Join-Path $PSScriptRoot 'work\backup'),
    [int]$MinimumUptimeMinutes = 10
)

$ErrorActionPreference = 'Stop'
$KnownOriginals = @('fc62eb6d566166dabbadf53a11e9fb2d0bb50b8da4d3a13afe82545e92cda110')
$Program = '/usr/bin/openqti'
$Saved = '/usr/bin/openqti.orig'
$Stage = '/run/openqti-install'

function Invoke-Adb([string[]]$Arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $text = & $Adb @Arguments 2>&1 | ForEach-Object { "$_" }
    $ErrorActionPreference = $previous
    return (($text -join "`n") -replace "`r", '').Trim()
}

function Get-Transport {
    $found = [regex]::Matches((Invoke-Adb @('devices', '-l')), 'community_fw\s+device.*transport_id:(\d+)')
    if ($found.Count -ne 1) { throw "Expected one modem with community firmware, found $($found.Count)." }
    return $found[0].Groups[1].Value
}

function Invoke-Modem([string[]]$Arguments) {
    return Invoke-Adb (@('-t', $script:Transport) + $Arguments)
}

function Get-RemoteHash([string]$Path) {
    $match = [regex]::Match((Invoke-Modem @('shell', "sha256sum $Path")), '(?m)^([0-9a-f]{64})\s')
    if ($match.Success) { return $match.Groups[1].Value }
    return $null
}

function Assert-Ready {
    $mounts = Invoke-Modem @('shell', 'cat /proc/mounts')
    if ($mounts -match " $Program ") { throw 'A test program is running from RAM. Power cycle the modem first.' }
    $seconds = [double]((Invoke-Modem @('shell', 'cat /proc/uptime')) -split '\s')[0]
    if ($seconds -lt $MinimumUptimeMinutes * 60) {
        throw "The modem has been running for $([math]::Floor($seconds / 60)) minutes. Let it run for $MinimumUptimeMinutes minutes without a restart first."
    }
}

function Invoke-Replace([string]$Source, [string]$ExpectedHash, [bool]$KeepOriginal) {
    $keep = if ($KeepOriginal) { "if [ ! -f $Saved ]; then cp -p $Program $Saved.new && sync && mv $Saved.new $Saved || exit 1; fi" } else { '' }
    $text = @"
#!/bin/sh
trap 'sync; mount -o remount,ro /' EXIT
mount -o remount,rw / || exit 1
$keep
cp $Source $Program.new && chmod 755 $Program.new && sync || exit 1
echo "$ExpectedHash  $Program.new" | sha256sum -c - || { rm -f $Program.new; exit 1; }
mv $Program.new $Program && sync || exit 1
echo REPLACED
"@
    $local = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($local, $text.Replace("`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
        Invoke-Modem @('push', $local, "$Stage/replace.sh") | Out-Null
    }
    finally { Remove-Item $local }
    $result = Invoke-Modem @('shell', "sh $Stage/replace.sh")
    if ($result -notmatch 'REPLACED' -or (Get-RemoteHash $Program) -ne $ExpectedHash) { throw "The program was not replaced. Output: $result" }
}

Invoke-Adb @('start-server') | Out-Null
Start-Sleep -Seconds 2
$script:Transport = Get-Transport
$current = Get-RemoteHash $Program
$original = Get-RemoteHash $Saved
if (-not $current) { throw 'The installed program could not be read.' }

if ($Action -eq 'Status') {
    "installed: $current$(if ($KnownOriginals -contains $current) { ' (original 0.7.4)' })"
    "saved original on the modem: $(if ($original) { $original } else { 'none' })"
    return
}

Assert-Ready
Invoke-Modem @('shell', "mkdir -p $Stage") | Out-Null

if ($Action -eq 'Install') {
    $Binary = (Resolve-Path $Binary).Path
    $wanted = (Get-FileHash $Binary -Algorithm SHA256).Hash.ToLower()
    if ($current -eq $wanted) { 'This build is already installed.'; return }
    if (-not $original -and $KnownOriginals -notcontains $current) { throw 'The installed program is not a known original. Nothing was changed.' }

    New-Item -ItemType Directory -Force $BackupDir | Out-Null
    $copy = Join-Path $BackupDir "openqti-$($current.Substring(0, 12))"
    Invoke-Modem @('pull', $Program, $copy) | Out-Null
    if (-not (Test-Path $copy) -or (Get-FileHash $copy -Algorithm SHA256).Hash.ToLower() -ne $current) { throw 'The backup copy does not match. Nothing was changed.' }

    Invoke-Modem @('push', $Binary, "$Stage/openqti") | Out-Null
    if ((Get-RemoteHash "$Stage/openqti") -ne $wanted) { throw 'The new program did not copy correctly. Nothing was changed.' }
    Invoke-Replace "$Stage/openqti" $wanted $true
    "Installed. Backup on this PC: $copy"
}
else {
    if (-not $original) { throw 'No saved original on the modem.' }
    if ($KnownOriginals -notcontains $original) { throw 'The saved program is not a known original. Nothing was changed.' }
    if ($current -eq $original) { 'The original is already installed.'; return }
    Invoke-Replace $Saved $original $false
    'The original program is restored.'
}
'Restart the modem to use it: adb shell reboot'
