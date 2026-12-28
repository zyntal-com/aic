# Permissions

What the agents may do by themselves. `/settings`, tab **Permissions**. Read [Safety](../safety.md) too: it says what aic cannot protect you from.

![The tab Permissions in the settings](../images/settings-permissions.png)

## What the agents may do

### Change files, run commands, read web pages, use MCP tools

`permissions` · `allow`, `ask` or `deny` for every kind · default: `{"edit":"allow","command":"ask","web":"ask","mcp":"ask"}`

| Kind | In the settings screen | |
|---|---|---|
| `edit` | Change files | only inside the project, and `/undo` puts it back |
| `command` | Run commands | in PowerShell |
| `web` | Read web pages | also searching the web, and downloading files into the project |
| `mcp` | Use MCP tools | the tools of your [MCP servers](tools.md#mcp-servers) |

| Choice | What it does |
|---|---|
| `allow` | never asks |
| `ask` | asks you, with *yes*, *no* and *always*. The question says what *always* covers, and it counts until you close aic |
| `deny` | always refuses, also in auto mode |

The [mode](../using.md#modes) counts too:

| Mode | `allow` | `ask` | `deny` |
|---|---|---|---|
| **build** | does it | asks | refuses |
| **plan** | refuses | refuses | refuses |
| **auto** | does it | does it, **without asking** | refuses |

**Installing something on your PC** always asks, also in auto mode and with `allow`. A small model sometimes guesses the name of a package, and somebody may
have put something bad under that name.

A few exact commands that build, test or look go without asking, unless `command` is `deny`. In plan mode only those that look.

## Commands

### Never ask for

`allowedCommands` · list · default: `[]`

Commands that begin with one of these need no approval. In the settings screen, put `;` between them.

```json
"allowedCommands": ["dotnet run", "npm run dev"]
```

Commands with signs such as `;`, `|`, `&`, `>` or `$` always ask, as they can hold a second command. Plan mode still refuses.

> [!WARNING]
> Be exact. `python` or `node` alone allows everything, as those can run any code.

### Always refuse

`deniedCommands` · list · default: `["git push", "git reset --hard", "git clean", "format-volume", "shutdown", "restart-computer"]`

Every command that contains one of these is refused, also in auto mode. This stops mistakes. It is no lock: the same thing can often be written
in another way.

### Stop after seconds

`commandTimeout` · 5 to 1800 · default: `180`

A command that takes longer is stopped, with everything it started. A worker can ask for more time, up to 30 minutes.
