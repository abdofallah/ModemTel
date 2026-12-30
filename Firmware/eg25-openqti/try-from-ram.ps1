param(
    [string]$Adb = 'adb',
    [string]$Binary = (Join-Path $PSScriptRoot 'work\out\openqti')
)

$ErrorActionPreference = 'Stop'
$Binary = (Resolve-Path $Binary).Path
$expected = (Get-FileHash $Binary -Algorithm SHA256).Hash.ToLower()
$remote = '/run/openqti-test'

function Invoke-Adb([string[]]$Arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $text = & $Adb @Arguments 2>&1 | ForEach-Object { "$_" }
    $ErrorActionPreference = $previous
    return ($text -join "`n")
}

function Get-Transport {
    $found = [regex]::Matches((Invoke-Adb @('devices', '-l')), 'community_fw\s+device.*transport_id:(\d+)')
    if ($found.Count -gt 1) { throw 'More than one modem with community firmware is connected. Leave only one connected.' }
    if ($found.Count -eq 1) { return $found[0].Groups[1].Value }
    return $null
}

function Invoke-Modem([string[]]$Arguments) {
    $transport = Get-Transport
    if (-not $transport) { throw 'No modem with community firmware is visible to adb.' }
    return Invoke-Adb (@('-t', $transport) + $Arguments)
}

function Send-Script([string]$Text, [string]$Name) {
    $local = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($local, $Text.Replace("`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
        Invoke-Modem @('push', $local, "$remote/$Name") | Out-Null
    }
    finally { Remove-Item $local }
}

Invoke-Adb @('start-server') | Out-Null
Start-Sleep -Seconds 2
Invoke-Modem @('shell', "mkdir -p $remote") | Out-Null
Invoke-Modem @('push', $Binary, "$remote/openqti.new") | Out-Null
Send-Script @'
#!/bin/sh
R=/run/openqti-test
grep -q ' /usr/bin/openqti ' /proc/mounts && umount -l /usr/bin/openqti
mv $R/openqti.new $R/openqti
mount -o bind $R/openqti /usr/bin/openqti || exit 1
kill $(pidof openqti)
'@ 'swap.sh'
Send-Script @'
#!/bin/sh
setsid /run/openqti-test/swap.sh > /run/openqti-test/swap.log 2>&1 < /dev/null &
sleep 1
'@ 'launch.sh'
Invoke-Modem @('shell', "chmod 755 $remote/openqti.new $remote/swap.sh $remote/launch.sh") | Out-Null
Invoke-Modem @('shell', "$remote/launch.sh") | Out-Null

$deadline = (Get-Date).AddSeconds(60)
do {
    Start-Sleep -Seconds 3
    $state = if (Get-Transport) { Invoke-Modem @('shell', 'sha256sum /usr/bin/openqti; pidof openqti') } else { '' }
} until ($state -match "$expected[^\n]*\n+\s*\d+" -or (Get-Date) -gt $deadline)

if ($state -notmatch "$expected[^\n]*\n+\s*\d+") { throw "The patched program did not start. Power cycle the modem to go back to the original. Last state: $state" }
'The patched openqti is running from RAM. Power cycle the modem to go back to the original.'
