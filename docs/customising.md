# Making it yours

Everything that shapes the agents is a plain text file. aic looks for each file in three places, and takes the first one it finds:

1. `.aicoding\<folder>` in the project
2. `%APPDATA%\AIC\<folder>`: yours, for all projects
3. the folder of aic itself (replaced by updates, so do not change files there)

New files are found by themselves.

## Style

`/style` shows choices per language, for all projects or only this one. A choice with ✓ is checked by aic itself on every new line, and
mistakes go straight back to the worker.

You can also just say it: "from now on never use var in C#". aic remembers lasting wishes and shows what it learned. `/memory` shows them all.
A word that may never appear can be written behind a wish as ``[avoid `var` in .cs]``; that is checked too.

## Best practices (`practices`)

```markdown
---
extensions: .cs, .csproj
words: c#, .net
---
## C# and .NET
- Look at TargetFramework first.
```

It is used when the task has one of the `words`, or as soon as a worker touches a file with one of the `extensions`.

## Roles (`roles`)

Kinds of workers. `tools: read` can only look, `tools: write` can change files and run commands.

```markdown
---
description: translates texts in the interface
tools: write
---
You translate ...
```

## Commands (`commands`)

`commands\translate.md` becomes `/translate`. `$ARGUMENTS` is what you type behind it.

```markdown
---
description: Translate the interface
---
Translate the interface into: $ARGUMENTS
```

## Skills (`skills`)

Longer instructions that a worker reads when it needs them, by their `description`.

## Checks and formatters

In `/settings`, tab Tools. A check runs after every change of such a file, for example `php -l {file}`. A formatter puts the file in shape,
for example `npx prettier --write {file}`.

## MCP servers

In `options.json` (opens from `/settings`, tab Tools). Servers that are started as a program and talk through their input and output work:

```json
"mcpServers": {
  "docs": { "command": "C:\\tools\\docs-mcp.exe", "arguments": ["--stdio"] }
}
```

## Rules of a project

`AGENTS.md`, or else `CLAUDE.md`, is always read. `/init` writes it.
