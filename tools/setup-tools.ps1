# SPDX-FileCopyrightText: 2026 Epyx
# SPDX-License-Identifier: GPL-3.0-or-later
#
# Downloads the third-party tools RetroForge Studio needs during development
# into tools/<name>/. These folders are excluded from git.
#
#   cc65 snapshot (ca65/ld65)  -> tools/cc65/
#   Mesen 2                    -> tools/mesen/
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools/setup-tools.ps1 [-Force]

param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ToolsDir = $PSScriptRoot
$DownloadDir = Join-Path $ToolsDir 'downloads'

# Sha256: expected hash of the download. Fixed releases are pinned; the cc65
# snapshot is rebuilt upstream from time to time, so its hash is only printed.
$Tools = @(
    @{
        Name   = 'cc65 (snapshot, win64)'
        Url    = 'https://sourceforge.net/projects/cc65/files/cc65-snapshot-win64.zip/download'
        File   = 'cc65-snapshot-win64.zip'
        Target = 'cc65'
        Check  = 'bin/ca65.exe'
        Sha256 = $null
    },
    @{
        Name   = 'Mesen 2.1.1 (Windows)'
        Url    = 'https://github.com/SourMesen/Mesen2/releases/download/2.1.1/Mesen_2.1.1_Windows.zip'
        File   = 'Mesen_2.1.1_Windows.zip'
        Target = 'mesen'
        Check  = 'Mesen.exe'
        Sha256 = '23CCC2BC060B663C68DAD3A8C5D6DA7D23A50F872D04F135BAFA2B04FF7D5CBE'
    }
)

New-Item -ItemType Directory -Force -Path $DownloadDir | Out-Null

foreach ($tool in $Tools) {
    $targetDir = Join-Path $ToolsDir $tool.Target
    $checkPath = Join-Path $targetDir $tool.Check

    if ((Test-Path $checkPath) -and -not $Force) {
        Write-Host "[skip] $($tool.Name) already installed in $targetDir"
        continue
    }

    $zipPath = Join-Path $DownloadDir $tool.File
    Write-Host "[download] $($tool.Name)"
    # curl.exe follows the SourceForge mirror redirect reliably
    & curl.exe --location --fail --silent --show-error --output $zipPath $tool.Url
    if ($LASTEXITCODE -ne 0) { throw "Download failed: $($tool.Url)" }

    $hash = (Get-FileHash -Algorithm SHA256 $zipPath).Hash
    Write-Host "           SHA256 $hash"
    if ($tool.Sha256 -and $hash -ne $tool.Sha256) {
        Remove-Item -Force $zipPath
        throw "$($tool.Name): SHA256 mismatch (expected $($tool.Sha256))."
    }

    if (Test-Path $targetDir) { Remove-Item -Recurse -Force $targetDir }
    Expand-Archive -Path $zipPath -DestinationPath $targetDir

    if (-not (Test-Path $checkPath)) {
        throw "$($tool.Name): expected $($tool.Check) after extraction, not found."
    }
    Write-Host "[ok] $($tool.Name) -> $targetDir"
}

# Mesen 2 portable mode: a settings.json next to Mesen.exe makes Mesen keep all
# of its data in tools/mesen instead of the user's Documents folder. Without
# it, a fresh machine (e.g. a CI runner) shows the first-run setup wizard and
# even headless --testrunner runs block forever.
$mesenSettings = Join-Path $ToolsDir 'mesen/settings.json'
if (-not (Test-Path $mesenSettings)) {
    Set-Content -Path $mesenSettings -Encoding utf8 -Value '{ "Version": "2.1.1", "ConfigUpgrade": 5 }'
    Write-Host "[ok] Mesen 2 portable mode -> $mesenSettings"
}
