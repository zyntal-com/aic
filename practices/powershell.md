---
extensions: .ps1, .psm1, .psd1
words: powershell, pwsh, ps1, script, scripting, scripts, cmdlet
---
## PowerShell
- Must work in Windows PowerShell 5.1 unless 7 is certain: no ternary, `??`, `&&`, `||` or ForEach-Object -Parallel.
- Start with [CmdletBinding()] and a param block: types, [Parameter(Mandatory)], ValidateSet and ValidateScript. Verb-Noun names with approved verbs. Comment-based help with .SYNOPSIS and .EXAMPLE.
- `$ErrorActionPreference = 'Stop'` and try/catch around what can fail. After a native program check $LASTEXITCODE.
- Return objects ([pscustomobject]), not formatted text. Write-Verbose for progress, no Write-Host for data. Everything not captured is output, so send unwanted results to $null.
- -LiteralPath for paths from outside (names may contain [ and ]), Join-Path to build them, $PSScriptRoot for files beside the script. Quote paths with spaces.
- Full names of cmdlets and parameters, no aliases. Single quotes unless something is filled in. Splatting for many parameters.
- `$null -eq $x`, with $null on the left. @(...) when something may return zero, one or many. Select-Object -ExpandProperty for values.
- Changes and deletions: SupportsShouldProcess with -WhatIf. Never Invoke-Expression. Call programs with & and separate arguments.
- Files: always -Encoding utf8 in 5.1. Passwords as PSCredential or SecureString, not as text.
- Large loops: a List or the output of the loop instead of `+=` on an array.
