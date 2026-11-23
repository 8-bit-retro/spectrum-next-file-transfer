<#
.SYNOPSIS
    Build NXFT.NEX with z88dk (zcc +zxn, sdcc, newlib).

.DESCRIPTION
    Output goes to next/build/. The full compiler log is written to next/build/build.log; the script
    fails if zcc fails or if the log contains warnings (matching the PC side's warnings-as-errors).
    Requires z88dk in C:\z88dk (or set -Z88dk).
#>
param(
    [string]$Z88dk = 'C:\z88dk',
    [switch]$AllowWarnings,
    # Emulator build: fixed RAM pages instead of NextZXOS IDE_BANK (CSpect's esxDOS lacks it). Never deploy.
    [switch]$Emulator
)

$ErrorActionPreference = 'Stop'
$env:ZCCCFG = Join-Path $Z88dk 'lib\config'
if ($env:Path -notlike "*$Z88dk\bin*") { $env:Path += ";$Z88dk\bin" }

$root = $PSScriptRoot
$src = Join-Path $root 'src'
$out = Join-Path $root 'build'
New-Item -ItemType Directory -Force $out | Out-Null

$sources = @('main.c', 'tile.c', 'kbd.c', 'mem.c', 'ui.c', 'upcall.c', 'proto.c', 'rpc.c', 'fs.c', 'esp.c', 'cfg.c', 'prof.c', 'uart.asm', 'crc.asm', 'divulong.asm') |
    ForEach-Object { Join-Path $src $_ }

$log = Join-Path $out 'build.log'
$zccArgs = @(
    '+zxn', '-subtype=nex', '-clib=sdcc_iy', '-startup=31', '-SO3', '--max-allocs-per-node200000',
    '--opt-code-size', '-pragma-define:CRT_INITIALIZE_BSS=1', '-m', '-create-app', "-I$src", '-o', 'NXFT'
) + $(if ($Emulator) { @('-DNXFT_FIXED_PAGES') } else { @() }) + $sources

Push-Location $out
try {
    & cmd /c "zcc $($zccArgs | ForEach-Object { '"' + $_ + '"' }) > `"$log`" 2>&1"
    $code = $LASTEXITCODE
} finally { Pop-Location }

$text = Get-Content $log -Raw
if ($code -ne 0) {
    Get-Content $log -Tail 40
    throw "zcc failed (exit $code)"
}
if (-not $AllowWarnings -and $text -match '(?i)warning') {
    Select-String -Path $log -Pattern '(?i)warning' | ForEach-Object { $_.Line }
    throw 'Build produced warnings (use -AllowWarnings to ignore)'
}

$nex = Get-Item (Join-Path $out 'NXFT.nex')
Write-Host ("Built {0} ({1} bytes)" -f $nex.FullName, $nex.Length)
