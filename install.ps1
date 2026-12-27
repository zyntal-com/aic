<#
.SYNOPSIS
    Installs aic for your Windows account. Administrator rights and .NET are not needed.
.DESCRIPTION
    Downloads a release from GitHub, checks it, unpacks it in %LOCALAPPDATA%\Programs\aic and puts "aic" on your PATH.
    Run it again to update or repair. Settings, memory and models are kept.
.EXAMPLE
    irm https://raw.githubusercontent.com/zyntal-com/aic/main/install.ps1 | iex
.EXAMPLE
    .\install.ps1 -Version 0.1.0 -Folder D:\Tools\aic
#>
[CmdletBinding()]
param(
    # A version such as 0.1.0. Without it, the newest.
    [string]$Version,
    [string]$Folder = (Join-Path $env:LOCALAPPDATA 'Programs\aic'),
    # Leaves the PATH and the list of installed apps alone.
    [switch]$FilesOnly,
    # Installs from a folder with the files of a release instead of from GitHub.
    [string]$Source
)

function Install-Aic {
    param([string]$Version, [string]$Folder, [bool]$FilesOnly, [string]$Source)
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'   # the progress bar of Windows PowerShell makes downloads many times slower
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $repository = 'zyntal-com/aic'
    $asset = 'aic-win-x64.zip'

    if (-not [Environment]::Is64BitOperatingSystem) { throw 'aic needs a 64-bit Windows.' }
    if (-not $Version) {
        if ($Source) { throw 'Give the -Version of the files in -Source.' }
        $Version = (Invoke-RestMethod -UseBasicParsing "https://api.github.com/repos/$repository/releases/latest").tag_name
    }
    $Version = $Version.TrimStart('v')
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[\w.]+)?$') { throw "`"$Version`" is not a version." }

    $Folder = [IO.Path]::GetFullPath($Folder)
    $target = Join-Path $Folder "versions\$Version"
    $link = Join-Path $Folder 'current'
    $work = Join-Path $Folder ('install-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    try {
        $zip = Join-Path $work $asset
        $sums = Join-Path $work 'SHA256SUMS'
        if ($Source) {
            Copy-Item -LiteralPath (Join-Path $Source $asset) -Destination $zip
            Copy-Item -LiteralPath (Join-Path $Source 'SHA256SUMS') -Destination $sums
        } else {
            Write-Host "Downloading aic $Version..."
            $address = "https://github.com/$repository/releases/download/v$Version"
            Invoke-WebRequest -UseBasicParsing "$address/$asset" -OutFile $zip
            Invoke-WebRequest -UseBasicParsing "$address/SHA256SUMS" -OutFile $sums
        }
        $line = Get-Content -LiteralPath $sums | Where-Object { $_ -match "^([0-9a-fA-F]{64})\s+\*?$([regex]::Escape($asset))\s*$" } | Select-Object -First 1
        if (-not $line) { throw 'The list of checksums does not name this file.' }
        if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $line.Substring(0, 64)) { throw 'The download is damaged. Try again.' }

        $fresh = Join-Path $work 'new'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $fresh)
        $answer = & (Join-Path $fresh 'aic.exe') --version
        if ($LASTEXITCODE -ne 0 -or "$answer".Trim() -ne $Version) { throw 'aic does not start on this PC.' }

        if (Test-Path -LiteralPath $target) {
            try { Remove-Item -LiteralPath $target -Recurse -Force } catch { throw "aic $Version is running. Close it and try again." }
        }
        New-Item -ItemType Directory -Force -Path (Join-Path $Folder 'versions') | Out-Null
        Move-Item -LiteralPath $fresh -Destination $target

        if (Test-Path -LiteralPath $link) {
            if (-not ((Get-Item -LiteralPath $link).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "$link is not a link, so it is left alone." }
            [IO.Directory]::Delete($link)   # only the link, never what it points to
        }
        New-Item -ItemType Junction -Path $link -Target $target | Out-Null
    } finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }

    if (-not $FilesOnly) {
        # Read and written without filling in names such as %USERPROFILE%, so that the rest of the PATH stays as it is.
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
        try {
            $path = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if (($path -split ';') -notcontains $link) {
                $key.SetValue('Path', (@($path.TrimEnd(';'), $link) | Where-Object { $_ }) -join ';', [Microsoft.Win32.RegistryValueKind]::ExpandString)
                # Setting any variable this way tells the running programs that the PATH changed.
                [Environment]::SetEnvironmentVariable('AIC_INSTALLED', $null, 'User')
            }
        } finally { $key.Dispose() }
        if (($env:Path -split ';') -notcontains $link) { $env:Path = "$env:Path;$link" }

        # So that it stands in the list of installed apps of Windows.
        $entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\aic'
        New-Item -Path $entry -Force | Out-Null
        $values = @{
            DisplayName = 'aic'; DisplayVersion = $Version; Publisher = 'Zyntal.com'; InstallLocation = $Folder; DisplayIcon = "$link\aic.exe"
            URLInfoAbout = "https://github.com/$repository"
            UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$link\uninstall.ps1`""
        }
        foreach ($name in $values.Keys) { New-ItemProperty -Path $entry -Name $name -Value $values[$name] -PropertyType String -Force | Out-Null }
        foreach ($name in 'NoModify', 'NoRepair') { New-ItemProperty -Path $entry -Name $name -Value 1 -PropertyType DWord -Force | Out-Null }
    }

    Write-Host "aic $Version is installed in $Folder." -ForegroundColor Green
    if (-not $FilesOnly) {
        Write-Host 'Open a new terminal, go to the folder of a project and type: aic'
        Write-Host 'The first time it helps you to download a model.'
    }
}

Install-Aic -Version $Version -Folder $Folder -FilesOnly $FilesOnly.IsPresent -Source $Source
