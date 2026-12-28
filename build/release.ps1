<#
.SYNOPSIS
    Makes the files of a release in .\publish: aic-win-x64.zip and SHA256SUMS. Used by GitHub, and works the same on your own PC.
.PARAMETER Version
    Another version than the one in version.txt, for a build to try out. See install-dev.ps1.
#>
param([string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'publish'
$files = Join-Path $out 'files'
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }

$version = if ($Version) { $Version } else { (Get-Content (Join-Path $root 'version.txt') -Raw).Trim() }
dotnet publish (Join-Path $root 'AiCoding.csproj') -c Release -r win-x64 --self-contained true -p:ForRelease=true -p:DebugType=none "-p:Version=$version" -o $files --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

# Forgetting one of these would only show on the PC of somebody else.
foreach ($name in 'aic.exe', 'coreclr.dll', 'native\vulkan\bin\llama.dll', 'native\vulkan\bin\ggml-vulkan.dll', 'practices\csharp.md', 'styles\csharp.json', 'roles\coder.md', 'roles\auditor.md', 'commands\init.md', 'online-models.json', 'skills\readme.md', 'starters\maze-game-pygame.md', 'starters\maze-game-pygame\game.py', 'uninstall.ps1', 'LICENSE', 'THIRD-PARTY-NOTICES.txt', 'licenses\LLVM-OpenMP.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $files $name))) { throw "$name is missing from the release." }
}
$answer = & (Join-Path $files 'aic.exe') --version
if ("$answer".Trim() -ne $version) { throw "aic.exe says it is version $answer instead of $version." }

$zip = Join-Path $out 'aic-win-x64.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($files, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS'), "$hash  aic-win-x64.zip`n")
Write-Host "aic $version`: $([math]::Round((Get-Item $zip).Length / 1MB)) MB, $hash"
