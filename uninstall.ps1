<#
.SYNOPSIS
    Removes aic from your Windows account.
.DESCRIPTION
    Removes the program, its place on the PATH and in the list of installed apps. Then it asks whether your models,
    conversations and settings have to go too. Files in your projects are never touched.
.EXAMPLE
    .\uninstall.ps1 -All     # removes everything, without questions
    .\uninstall.ps1 -Keep    # keeps your own things, without questions
#>
[CmdletBinding()]
param(
    [string]$Folder = (Join-Path $env:LOCALAPPDATA 'Programs\aic'),
    # Also removes the models, the conversations, the settings and the memory, without asking.
    [switch]$All,
    # Keeps all of those, without asking.
    [switch]$Keep
)
$ErrorActionPreference = 'Stop'
$Folder = [IO.Path]::GetFullPath($Folder)
$link = Join-Path $Folder 'current'
if (-not (Test-Path -LiteralPath (Join-Path $Folder 'versions'))) { throw "There is no aic in $Folder." }

if (Get-Process -Name aic -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$Folder\", [StringComparison]::OrdinalIgnoreCase) }) {
    throw 'aic is running. Close it and try again.'
}
Set-Location $env:SystemRoot   # a folder that is in use cannot be removed

$key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
try {
    $path = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    if (($path -split ';') -contains $link) {
        $rest = ($path -split ';' | Where-Object { $_ -and $_ -ne $link }) -join ';'
        $key.SetValue('Path', $rest, [Microsoft.Win32.RegistryValueKind]::ExpandString)
        [Environment]::SetEnvironmentVariable('AIC_INSTALLED', $null, 'User')
    }
} finally { $key.Dispose() }
# There may be another aic, in another folder.
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\aic'
$listed = Get-ItemProperty -Path $entry -ErrorAction SilentlyContinue
if ($listed -and $listed.InstallLocation -eq $Folder) { Remove-Item -Path $entry -Recurse -Force }

if (Test-Path -LiteralPath $link) { [IO.Directory]::Delete($link) }
# Only what the installer made, in case somebody chose a folder that also holds other things.
Remove-Item -LiteralPath (Join-Path $Folder 'versions') -Recurse -Force
if (-not (Get-ChildItem -LiteralPath $Folder -Force)) { Remove-Item -LiteralPath $Folder -Force }
Write-Host 'aic is removed.' -ForegroundColor Green

# ---- Your own things ----

$settings = Join-Path $env:APPDATA 'AIC'
$large = Join-Path $env:LOCALAPPDATA 'AIC'
$old = Join-Path $env:TEMP 'AIC'   # where version 0.1.0 kept them

function Get-Size([string[]]$paths) {
    $bytes = ($paths | ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File -Force -ErrorAction SilentlyContinue } | Measure-Object Length -Sum).Sum
    if ($bytes -ge 1GB) { '{0:N1} GB' -f ($bytes / 1GB) } else { '{0:N1} MB' -f ($bytes / 1MB) }
}

$canAsk = [Environment]::UserInteractive -and -not [Console]::IsInputRedirected
$conversations = @(Join-Path $large 'conversations') + @(Get-ChildItem -LiteralPath $old -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'project.json') } | ForEach-Object FullName)
$groups = @(
    @{ Name = 'the downloaded models'; Paths = @((Join-Path $large 'models'), (Join-Path $old 'models')) }
    @{ Name = 'your conversations'; Paths = $conversations }
    @{ Name = 'your settings and what aic remembers about you'; Paths = @($settings) }
)
$kept = @()
foreach ($group in $groups) {
    $paths = @($group.Paths | Where-Object { Test-Path -LiteralPath $_ })
    if (-not ($paths | ForEach-Object { Get-ChildItem -LiteralPath $_ -Force } | Select-Object -First 1)) { $paths | ForEach-Object { Remove-Item -LiteralPath $_ -Recurse -Force }; continue }
    $remove = $All
    if (-not $All -and -not $Keep -and $canAsk) {
        $remove = (Read-Host "Remove $($group.Name) too? $(Get-Size $paths) in $($paths -join ', ')  [y/N]") -match '^\s*y'
    }
    if ($remove) {
        foreach ($path in $paths) { Remove-Item -LiteralPath $path -Recurse -Force }
        Write-Host "Removed $($group.Name)."
    } else { $kept += "  $($group.Name): $($paths -join ', ')" }
}
foreach ($path in $large, $old) { if ((Test-Path -LiteralPath $path) -and -not (Get-ChildItem -LiteralPath $path -Force)) { Remove-Item -LiteralPath $path -Force } }
if ($kept) { Write-Host "Kept:`n$($kept -join "`n")" }
if (-not $All) { Write-Host 'Models or conversations in a folder that you chose yourself are never removed.' }
if ($canAsk -and -not $All -and -not $Keep) { Read-Host 'Press Enter to close' | Out-Null }
