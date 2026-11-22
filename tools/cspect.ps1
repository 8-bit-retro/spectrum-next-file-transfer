<#
.SYNOPSIS
    Run next/build/NXFT.nex in CSpect with esxDOS emulation on a host folder.

.DESCRIPTION
    The host folder (-Mmc) is the emulated SD card. On first use it gets SYS/NXFT.CFG pointing at
    127.0.0.1:2350, so the emulated Next reaches the PC app on this machine even if CSpect's ESP
    emulation does not pass UDP broadcasts. Start the PC app first.
#>
param(
    [string]$CSpect = 'C:\CSpect',
    [string]$Mmc = (Join-Path $env:LOCALAPPDATA 'NXFT\cspect-sd'),
    [string]$PcIp = '127.0.0.1',
    [int]$Scale = 3
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$nex = Join-Path $repo 'next\build\NXFT.nex'
if (-not (Test-Path $nex)) { throw "Build first: next\build.ps1" }

New-Item -ItemType Directory -Force (Join-Path $Mmc 'SYS') | Out-Null
$cfg = Join-Path $Mmc 'SYS\NXFT.CFG'
if (-not (Test-Path $cfg)) {
    [IO.File]::WriteAllText($cfg, "ip=$PcIp`r`nport=2350`r`n")
}
Copy-Item $nex (Join-Path $Mmc 'NXFT.NEX') -Force

$mmcArg = '-mmc=' + $Mmc.TrimEnd('\') + '\'
Start-Process -FilePath (Join-Path $CSpect 'CSpect.exe') -WorkingDirectory $CSpect `
    -ArgumentList @("-w$Scale", '-zxnext', '-nodelay', '-analytics', $mmcArg, (Join-Path $Mmc 'NXFT.NEX'))
Write-Host "CSpect started; SD folder $Mmc"
