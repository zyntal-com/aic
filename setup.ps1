# For working on aic itself. To use aic, install.ps1 is enough.
# Downloads what aic needs into .\native and .\models, and builds it. Continues after an interruption. Safe to run again.
#   .\setup.ps1              engine, model (MiniCPM5 15B, 7.5 GB) and build
#   .\setup.ps1 -Model qwen     Qwen 3.5 9B instead (5.3 GB)
#   .\setup.ps1 -Model gemma    Gemma 4 12B instead (6.5 GB)
#   .\setup.ps1 -NoModel     without a model, when you already have one (see modelFolders in options.json)
#   .\setup.ps1 -Backend cuda    also gets the engine for NVIDIA cards (660 MB) and uses that one; -Backend vulkan removes it again. Not tested by us.
#   .\setup.ps1 -AddToPath   also makes "aic" work in every folder, for your Windows account
param([ValidateSet('gemma', 'qwen', 'minicpm')][string]$Model = 'minicpm', [switch]$NoModel, [switch]$AddToPath, [ValidateSet('', 'vulkan', 'cuda')][string]$Backend = '')
$ErrorActionPreference = 'Stop'
$models = "$PSScriptRoot\models"
$engine = "$PSScriptRoot\native\vulkan\bin"
New-Item -ItemType Directory -Force $models, $engine | Out-Null

function Get-Asset([string]$Url, [string]$Target) {
    if (Test-Path -LiteralPath $Target) { return }
    Write-Host "Downloading $(Split-Path $Target -Leaf)"
    & "$env:SystemRoot\System32\curl.exe" -L --fail --retry 5 -sS -C - -o "$Target.part" $Url
    if ($LASTEXITCODE -ne 0) { throw "Download failed: $Url. Run setup.ps1 again to continue." }
    Move-Item -LiteralPath "$Target.part" $Target
}

# MUST be the llama.cpp build that LLamaSharp 1.1.2 is made for. Upgrade the two together, with the checksum below.
if (-not (Test-Path "$engine\llama.dll")) {
    $zip = "$PSScriptRoot\native\llama-vulkan.zip"
    Get-Asset 'https://github.com/ggml-org/llama.cpp/releases/download/b12977/llama-b12977-bin-win-vulkan-x64.zip' $zip
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne '7eb25d19b6279242eadcd6bca45a1ffb2660b7de7fe074014ae6e2dc739c511f') { Remove-Item -LiteralPath $zip; throw 'The engine is damaged or changed. Run setup.ps1 again.' }
    & "$env:SystemRoot\System32\tar.exe" -xf $zip -C $engine 'llama.dll' 'ggml.dll' 'ggml-base.dll' 'ggml-vulkan.dll' 'ggml-cpu-*.dll' 'libomp*.dll'
    if ($LASTEXITCODE -ne 0) { throw "Extract failed: $zip" }
    Remove-Item -LiteralPath $zip
}

# The same build as above for NVIDIA cards, with the files of CUDA itself. It stands beside the other one, and aic takes it when it is there.
$cuda = "$PSScriptRoot\native\cuda"
if ($Backend -eq 'vulkan' -and (Test-Path $cuda)) { Remove-Item -LiteralPath $cuda -Recurse -Force; Write-Host 'The CUDA engine is removed. aic uses Vulkan.' }
if ($Backend -eq 'cuda' -and -not (Test-Path "$cuda\bin\llama.dll")) {
    New-Item -ItemType Directory -Force "$cuda\new" | Out-Null
    foreach ($part in @(
        @('cudart-llama-bin-win-cuda-13.5-x64.zip', 'c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba', @('*.dll')),
        @('llama-b12977-bin-win-cuda-13.5-x64.zip', '9498ee96fc0f1864422d0d9cc82edb0d5e604e3dc1b4dc80560d356a5d623a6e', @('llama.dll', 'ggml.dll', 'ggml-base.dll', 'ggml-cuda.dll', 'ggml-cpu-*.dll', 'libomp*.dll')))) {
        $zip = "$cuda\$($part[0])"
        Get-Asset "https://github.com/ggml-org/llama.cpp/releases/download/b12977/$($part[0])" $zip
        if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $part[1]) { Remove-Item -LiteralPath $zip; throw 'The CUDA engine is damaged or changed. Run setup.ps1 again.' }
        & "$env:SystemRoot\System32\tar.exe" -xf $zip -C "$cuda\new" @($part[2])
        if ($LASTEXITCODE -ne 0) { throw "Extract failed: $zip" }
        Remove-Item -LiteralPath $zip
    }
    # Only a complete one gets the name that aic looks for.
    Move-Item -LiteralPath "$cuda\new" "$cuda\bin"
}

if (-not $NoModel) {
    if ($Model -eq 'gemma') {
        Get-Asset 'https://huggingface.co/lmstudio-community/gemma-4-12B-it-QAT-GGUF/resolve/main/gemma-4-12B-it-QAT-Q4_0.gguf' "$models\gemma-4-12B-it-QAT-Q4_0.gguf"
    } elseif ($Model -eq 'minicpm') {
        Get-Asset 'https://huggingface.co/bartowski/MiniCPM5-15B-A2.5B-GGUF/resolve/main/MiniCPM5-15B-A2.5B-IQ3_M.gguf' "$models\MiniCPM5-15B-A2.5B-IQ3_M.gguf"
    } else {
        Get-Asset 'https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/main/Qwen3.5-9B-Q4_K_M.gguf' "$models\Qwen3.5-9B-Q4_K_M.gguf"
    }
}

dotnet build "$PSScriptRoot\AiCoding.csproj" -c Release -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
$bin = "$PSScriptRoot\bin\Release\net11.0-windows\win-x64"

if ($AddToPath) {
    $path = [Environment]::GetEnvironmentVariable('Path', 'User')
    if (($path -split ';') -notcontains $bin) { [Environment]::SetEnvironmentVariable('Path', "$($path.TrimEnd(';'));$bin", 'User') }
    Write-Host 'Open a new terminal, go to a project and type: aic'
} else {
    Write-Host "All set. Go to a project folder and start: $bin\aic.exe"
}
