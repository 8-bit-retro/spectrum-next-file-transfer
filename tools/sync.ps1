<#
.SYNOPSIS
    Stage the built .nex files and run the NextSync server so `.sync` on the Next pulls them.

.DESCRIPTION
    NextSync (https://github.com/jarikomppa/specnext, sync/server/nextsync.py) mirrors its working
    folder to the root of the Next's drive. This script copies next/build/*.nex into
    <SyncRoot>\NXFT\ and starts the server there, so files land in C:/NXFT/ on the Next.
    The server stays running; press Ctrl+C to stop it. On the Next: `.sync <pc-ip>` the first time,
    then `.sync`.

.PARAMETER ServerDir
    Folder that holds nextsync.py (not vendored into this repo).
#>
param(
    [string]$ServerDir = 'C:\NextSync',
    [string]$SyncRoot = 'C:\NextSync\root',
    [switch]$Once
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$build = Join-Path $repo 'next\build'
$server = Join-Path $ServerDir 'nextsync.py'
if (-not (Test-Path $server)) { throw "nextsync.py not found in $ServerDir" }

$target = Join-Path $SyncRoot 'NXFT'
New-Item -ItemType Directory -Force $target | Out-Null
$ignore = Join-Path $SyncRoot 'syncignore.txt'
if (-not (Test-Path $ignore)) { Copy-Item (Join-Path $ServerDir 'syncignore.txt') $ignore }

$nex = Get-ChildItem $build -Filter '*.nex' -ErrorAction SilentlyContinue
if (-not $nex) { throw "No .nex files in $build - run next\build.ps1 first" }
foreach ($f in $nex) {
    Copy-Item $f.FullName (Join-Path $target $f.Name.ToUpperInvariant()) -Force
    Write-Host "Staged $($f.Name.ToUpperInvariant())"
}

$ips = Get-NetIPAddress -AddressFamily IPv4 |
    Where-Object { $_.PrefixOrigin -in 'Dhcp', 'Manual' -and $_.IPAddress -notlike '169.254.*' } |
    Select-Object -ExpandProperty IPAddress
Write-Host "PC IPv4: $($ips -join ', ')  (on the Next: .sync <ip>)"

$pyArgs = @('-u', $server, '-c')
if ($Once) { $pyArgs += '-o' }
Push-Location $SyncRoot
try { & python @pyArgs } finally { Pop-Location }
