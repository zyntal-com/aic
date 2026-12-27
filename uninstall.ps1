<#
.SYNOPSIS
    Removes aic from your Windows account.
.DESCRIPTION
    Removes the program, its place on the PATH and in the list of installed apps. Settings, memory, conversations and models
    are kept, unless you use -All. Files in your projects are never touched.
#>
[CmdletBinding()]
param(
    [string]$Folder = (Join-Path $env:LOCALAPPDATA 'Programs\aic'),
    # Also removes the settings, the memory, the conversations and the downloaded models.
    [switch]$All
)
$ErrorActionPreference = 'Stop'
$Folder = [IO.Path]::GetFullPath($Folder)
$link = Join-Path $Folder 'current'
if (-not (Test-Path -LiteralPath (Join-Path $Folder 'versions'))) { throw "There is no aic in $Folder." }

if (Get-Process -Name aic -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$Folder\", [StringComparison]::OrdinalIgnoreCase) }) {
    throw 'aic is running. Close it and try again.'
}
Set-Location $env:TEMP   # a folder that is in use cannot be removed

$key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
try {
    $path = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    $rest = ($path -split ';' | Where-Object { $_ -and $_ -ne $link }) -join ';'
    if ($rest -ne $path.TrimEnd(';')) {
        $key.SetValue('Path', $rest, [Microsoft.Win32.RegistryValueKind]::ExpandString)
        [Environment]::SetEnvironmentVariable('AIC_INSTALLED', $null, 'User')
    }
} finally { $key.Dispose() }
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\aic' -Recurse -Force -ErrorAction SilentlyContinue

if (Test-Path -LiteralPath $link) { [IO.Directory]::Delete($link) }
# Only what the installer made, in case somebody chose a folder that also holds other things.
Remove-Item -LiteralPath (Join-Path $Folder 'versions') -Recurse -Force
if (-not (Get-ChildItem -LiteralPath $Folder -Force)) { Remove-Item -LiteralPath $Folder -Force }

$data = Join-Path $env:APPDATA 'AIC'
$sessions = Join-Path $env:TEMP 'AIC'
if ($All) {
    foreach ($item in $data, $sessions) { if (Test-Path -LiteralPath $item) { Remove-Item -LiteralPath $item -Recurse -Force } }
    Write-Host 'aic is removed, with its settings, conversations and models.'
} else {
    Write-Host "aic is removed. Your settings and memory are still in $data, and conversations and models in $sessions."
}
