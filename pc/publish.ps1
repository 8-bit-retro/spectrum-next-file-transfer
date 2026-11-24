<#
.SYNOPSIS
    Publish NextTransfer.exe as one self-contained file for 64-bit Windows (phase 7d).

.DESCRIPTION
    Output: pc/publish/NextTransfer.exe (git-ignored). The exe needs no .NET install. With -WithNex, the current
    next/build/NXFT.nex is copied beside it as NXFT.NEX, so the pair can be handed over together.
#>
param([switch]$WithNex)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\NextTransfer.App\NextTransfer.App.csproj'
$out = Join-Path $PSScriptRoot 'publish'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }

dotnet publish $project -p:PublishProfile=win-x64
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }

# Symbols of the referenced projects are not bundled; they are not needed beside the exe either.
Get-ChildItem $out -Filter *.pdb | Remove-Item

$exe = Join-Path $out 'NextTransfer.exe'
if (-not (Test-Path $exe)) { throw "$exe was not produced" }
if ($WithNex) {
    $nex = Join-Path $PSScriptRoot '..\next\build\NXFT.nex'
    if (-not (Test-Path $nex)) { throw "$nex not found: run next/build.ps1 first" }
    Copy-Item $nex (Join-Path $out 'NXFT.NEX')
}
Get-ChildItem $out | ForEach-Object { '{0,-20} {1,12:N0} bytes' -f $_.Name, $_.Length }
