---
extensions: .sh, .bash, .bat, .cmd
words: bash, shell, sh, batch, linux, cron
---
## Shell scripts
- Bash: `#!/usr/bin/env bash` and `set -euo pipefail`. Quote every variable: "$file", "$@". `[[ ]]` for tests, `$( )` for output, `local` in functions.
- Loop over files with a glob or `find -print0` with `while IFS= read -r -d ''`, never over the output of ls. `--` before file names from outside.
- mktemp for temporary files and trap to clean them up. Check with `command -v` whether a program exists. Errors to stderr, and a useful exit code.
- Before `rm -rf`: be sure that the variable is not empty: "${dir:?}". Scripts with LF line endings.
- Batch: `@echo off`, `setlocal`, quotes as in `set "name=value"`, `%~dp0` for the script's folder, `if errorlevel 1`, `exit /b`. For anything longer, PowerShell is better.
