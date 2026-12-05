<#
.SYNOPSIS
    Build, package and publish an NXFT release on GitHub.

.DESCRIPTION
    1. Pre-flight: clean tree, on main and level with origin/main; the version in pc/Directory.Build.props and
       next/src/nxft.h equals -Version; tag v<Version> not yet present (locally or on origin); CHANGELOG.md has
       a "## [<Version>]" section; docs/user-guide.pdf committed no earlier than docs/user-guide.md.
    2. Build: next/build.ps1 (checks the map file), dotnet test (unless -SkipTests), pc/publish.ps1 -WithNex.
    3. Package dist/NXFT-<Version>.zip (NextTransfer.exe, NXFT.NEX, NXFT User Guide.pdf, LICENSE, README.txt)
       and write its SHA-256 to dist/NXFT-<Version>.zip.sha256.
    4. Annotated tag v<Version>, pushed; gh release create with the zip and the standalone NXFT.NEX. The notes
       are the CHANGELOG section plus the SHA-256.

    -DryRun stops before step 4. In a dry run, the clean-tree, branch and origin checks only warn, so the
    packaging can be tried on a feature branch; the version, tag, CHANGELOG and PDF checks still refuse.

.EXAMPLE
    tools\release.ps1 -Version 0.9.8 -DryRun
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [switch]$SkipTests,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$tag = "v$Version"
$dist = Join-Path $root 'dist'

function Stop-Release([string]$Message) { throw "release: $Message" }

# A check that refuses a real release but only warns in a dry run.
function Assert-Strict([bool]$Ok, [string]$Message) {
    if ($Ok) { return }
    if ($DryRun) { Write-Warning "$Message (ignored: -DryRun)" } else { Stop-Release $Message }
}

function Invoke-Git {
    $out = & git -C $root @args
    if ($LASTEXITCODE -ne 0) { Stop-Release "git $($args -join ' ') failed (exit $LASTEXITCODE)" }
    $out
}

# ---- 1. Pre-flight --------------------------------------------------------------------------------------------

Write-Host "== Pre-flight for NXFT $Version" -ForegroundColor Cyan

$dirty = Invoke-Git status --porcelain
Assert-Strict (-not $dirty) 'working tree is not clean'

$branch = Invoke-Git rev-parse --abbrev-ref HEAD
Assert-Strict ($branch -eq 'main') "on branch '$branch', not main"

Invoke-Git fetch -q origin main --tags | Out-Null
$head = Invoke-Git rev-parse HEAD
$remote = Invoke-Git rev-parse origin/main
Assert-Strict ($head -eq $remote) 'HEAD is not level with origin/main'

[xml]$props = Get-Content -Raw (Join-Path $root 'pc\Directory.Build.props')
$pcVersion = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ($pcVersion -ne $Version) { Stop-Release "pc/Directory.Build.props has Version $pcVersion, not $Version" }

$nxftH = Get-Content -Raw (Join-Path $root 'next\src\nxft.h')
if ($nxftH -notmatch 'NXFT_APP_VERSION\s+"NXFT\.NEX\s+([0-9.]+)"') { Stop-Release 'NXFT_APP_VERSION not found in next/src/nxft.h' }
if ($Matches[1] -ne $Version) { Stop-Release "next/src/nxft.h has version $($Matches[1]), not $Version" }

if (Invoke-Git tag -l $tag) { Stop-Release "tag $tag already exists locally" }
$remoteTag = & git -C $root ls-remote --tags origin "refs/tags/$tag"
if ($LASTEXITCODE -ne 0) { Stop-Release 'git ls-remote origin failed' }
if ($remoteTag) { Stop-Release "tag $tag already exists on origin" }

$changelog = Get-Content -Raw (Join-Path $root 'CHANGELOG.md')
$section = [regex]::Match($changelog, '(?ms)^## \[' + [regex]::Escape($Version) + '\][^\r\n]*\r?\n(.*?)(?=^## \[|\z)')
if (-not $section.Success) { Stop-Release "CHANGELOG.md has no '## [$Version]' section" }
$notes = $section.Groups[1].Value.Trim()
if (-not $notes) { Stop-Release "CHANGELOG.md section [$Version] is empty" }

$pdfTime = [long](Invoke-Git log -1 --format=%ct -- docs/user-guide.pdf)
$mdTime = [long](Invoke-Git log -1 --format=%ct -- docs/user-guide.md)
if ($pdfTime -lt $mdTime) { Stop-Release 'docs/user-guide.pdf is older than docs/user-guide.md: rebuild it (tools/md2html.py)' }

Write-Host "Pre-flight passed (branch $branch, $($head.Substring(0, 7)))."

# ---- 2. Build -------------------------------------------------------------------------------------------------

Write-Host '== Building NXFT.NEX' -ForegroundColor Cyan
& (Join-Path $root 'next\build.ps1')

if (-not $SkipTests) {
    Write-Host '== Running PC tests' -ForegroundColor Cyan
    Push-Location (Join-Path $root 'pc')
    try {
        dotnet test
        if ($LASTEXITCODE -ne 0) { Stop-Release "dotnet test failed (exit $LASTEXITCODE)" }
    }
    finally { Pop-Location }
}

Write-Host '== Publishing NextTransfer.exe' -ForegroundColor Cyan
& (Join-Path $root 'pc\publish.ps1') -WithNex

$publish = Join-Path $root 'pc\publish'
$exe = Join-Path $publish 'NextTransfer.exe'
$nex = Join-Path $publish 'NXFT.NEX'
$exeVersion = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
if ($exeVersion -ne $Version) { Stop-Release "published exe reports version $exeVersion, not $Version" }

# ---- 3. Package -----------------------------------------------------------------------------------------------

Write-Host '== Packaging' -ForegroundColor Cyan
$name = "NXFT-$Version"
$stage = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"
New-Item -ItemType Directory -Force $dist | Out-Null
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
if (Test-Path $zip) { Remove-Item -Force $zip }
New-Item -ItemType Directory $stage | Out-Null

Copy-Item $exe $stage
Copy-Item $nex $stage
Copy-Item (Join-Path $root 'docs\user-guide.pdf') (Join-Path $stage 'NXFT User Guide.pdf')
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE.txt')

$readme = @"
NXFT $Version - Spectrum Next File Transfer
Copy files between a Windows PC and a ZX Spectrum Next over Wi-Fi.

NextTransfer.exe      the PC app (Windows 10/11, 64-bit; nothing to install)
NXFT.NEX              the Next app: copy it to the Next's SD card once, e.g. D:/NXFT/NXFT.NEX
NXFT User Guide.pdf   step-by-step guide; start with section 3, "Installing NXFT"
LICENSE.txt           MIT licence

Windows may say "Windows protected your PC" the first time: click More info, then Run anyway.
Allow NextTransfer.exe on Private networks when Windows Firewall asks.

Updates and bug reports: https://github.com/8-bit-retro/spectrum-next-file-transfer
"@
[IO.File]::WriteAllText((Join-Path $stage 'README.txt'), ($readme -replace "`r?`n", "`r`n"))

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -Recurse -Force $stage

$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $name.zip`n")

$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try { $archive.Entries | ForEach-Object { '  {0,-22} {1,12:N0} bytes' -f $_.FullName, $_.Length } }
finally { $archive.Dispose() }
Write-Host ("{0} ({1:N0} bytes)" -f $zip, (Get-Item $zip).Length)
Write-Host "SHA-256 $hash"

if ($DryRun) {
    Write-Host 'Dry run: no tag, no GitHub release.' -ForegroundColor Yellow
    return
}

# ---- 4. Tag and release ---------------------------------------------------------------------------------------

Write-Host "== Tagging $tag and creating the GitHub release" -ForegroundColor Cyan
Invoke-Git tag -a $tag -m "NXFT $Version" | Out-Null
Invoke-Git push -q origin $tag | Out-Null

$notesFile = Join-Path $dist "$name-notes.md"
$body = $notes + "`n`n---`n`n**SHA-256** of ``$name.zip``: ``$hash```n"
[IO.File]::WriteAllText($notesFile, $body)

gh release create $tag $zip $nex --title "NXFT $Version" --notes-file $notesFile --verify-tag
if ($LASTEXITCODE -ne 0) {
    Stop-Release "gh release create failed (exit $LASTEXITCODE); tag $tag is pushed: rerun the gh command by hand or delete the tag"
}
Write-Host "Released $tag." -ForegroundColor Green
