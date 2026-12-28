<#
.SYNOPSIS
    Puts the code as it stands here in the place of the installed aic, to try it out as a user would.
.DESCRIPTION
    Builds the files of a release from this folder and installs them over the aic on your PATH, under a version of its own such as
    0.2.1-dev.1228.1530. That is the next version with a mark: newer than the last release, so nothing asks you to update, and older
    than the next one, so "aic --update" brings you back by itself when that is there.
    Settings, memory and models are kept. Close every aic that runs the same development version first.
.PARAMETER Back
    Goes back to the newest release from GitHub, and removes the development versions.
.EXAMPLE
    .\build\install-dev.ps1
.EXAMPLE
    .\build\install-dev.ps1 -Back
#>
[CmdletBinding()]
param(
    [switch]$Back,
    [string]$Folder = (Join-Path $env:LOCALAPPDATA 'Programs\aic')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$install = Join-Path $root 'install.ps1'
$versions = Join-Path $Folder 'versions'

if ($Back) {
    & $install -Folder $Folder
} else {
    if ((Get-Content (Join-Path $root 'version.txt') -Raw).Trim() -notmatch '^(\d+)\.(\d+)\.(\d+)') { throw 'version.txt does not hold a version.' }
    $version = "$($Matches[1]).$($Matches[2]).$([int]$Matches[3] + 1)-dev.$(Get-Date -Format 'MMdd.HHmm')"
    & (Join-Path $PSScriptRoot 'release.ps1') -Version $version
    & $install -Version $version -Folder $Folder -Source (Join-Path $root 'publish')
}

# Earlier development versions are of no use any more. One that still runs stays until the next time.
$inUse = (Get-Item -LiteralPath (Join-Path $Folder 'current')).Target | Select-Object -First 1
foreach ($old in Get-ChildItem -LiteralPath $versions -Directory | Where-Object { $_.Name -match '-dev\.' -and $_.FullName -ne $inUse }) {
    # The program first: Windows refuses that while it runs, and then everything stays. Deleting the folder at once would take
    # away the files that are not in use, one by one, from under a running aic.
    try { [IO.File]::Delete((Join-Path $old.FullName 'aic.exe')) } catch { Write-Host "$($old.Name) is still running, so it stays."; continue }
    try { Remove-Item -LiteralPath $old.FullName -Recurse -Force } catch { Write-Host "$($old.Name) could not be removed completely: $($_.Exception.Message)" }
}
