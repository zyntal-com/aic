# Tools

Programs that work together with aic, and updates. `/settings`, tab **Tools**.

In commands here, `{file}` is the file that was changed. A command is skipped when its program is not installed.

![The tab Tools in the settings](../images/settings-tools.png)

## Check a file after every change

`checks` · a command for every extension · default: `{".php":"php -l {file}",".js":"node --check {file}",".mjs":"node --check {file}",".cjs":"node --check {file}",".py":"python -I -c \"import sys,ast;ast.parse(open(sys.argv[1],encoding='utf-8').read(),sys.argv[1])\" {file}"}`

Mistakes go straight back to the worker, so this is well worth having: install `php`, `node` or `python` for the languages you use. JSON, XML and
PowerShell are always checked.

## Format a file after every change

`formatters` · a command for every extension · default: `{}`

Puts a file in shape after every change.

```json
"formatters": { ".css": "npx prettier --write {file}" }
```

## MCP servers

`mcpServers` · a server for every name · default: `{}`

Gives the agents more tools, through the [Model Context Protocol](https://modelcontextprotocol.io). Servers that are started as a program and talk
through their input and output work. Add them in `options.json`:

```json
"mcpServers": {
  "docs": {
    "command": "C:\\tools\\docs-mcp.exe",
    "arguments": ["--stdio"],
    "environment": { "DOCS_FOLDER": "C:\\docs" },
    "enabled": true
  }
}
```

| | |
|---|---|
| `command` | the program |
| `arguments` | what is passed to it (`args` is read too) |
| `environment` | variables that it gets (`env` is read too) |
| `enabled` | `false` leaves it out, without removing it |

> [!WARNING]
> A server is a program with all your rights. `options.json` keeps `environment` as plain text, so be careful with passwords and keys.

## New versions of aic

`updates` · choice · default: `notify`

| Choice | What it does |
|---|---|
| `notify` | looks once a day, and tells you |
| `auto` | also installs them, for the next start |
| `off` | never looks |

`/update` always works.

## options.json

Opens [the file with all settings](index.md#optionsjson) in Notepad.
