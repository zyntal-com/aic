# Settings

`/settings` opens a screen with everything, in the same tabs as these pages. Changes are saved at once.

| Tab | |
|---|---|
| [Model](model.md) | the model, its context and memory |
| [Agents](agents.md) | the team, questions, the map of the code, thinking |
| [Online](online.md) | models of Claude, OpenAI, Gemini or your own server |
| [Permissions](permissions.md) | what they may do by themselves |
| [Style](style.md) | how your code should look, for every language |
| [Git & docs](git-and-docs.md) | commits, changelog and README |
| [Memory](memory.md) | what aic learns, and your conversations |
| [Look](look.md) | theme, layout, meters and output |
| [Tools](tools.md) | checks, formatters, MCP servers and updates |

## What most people change

| You want | Setting |
|---|---|
| a model that fits on a smaller card | [Size of the context](model.md#size), and a smaller [model](../models.md) |
| models on another disk | [Downloads go to](model.md#downloads-go-to) |
| fewer questions about commands | [Never ask for](permissions.md#never-ask-for) |
| your own code style | [Style](style.md) |
| a changelog that writes itself | [Always write the changelog](git-and-docs.md#always-write-the-changelog) |
| other colours | [Theme](look.md#theme) |

Many have a command of their own: `/model`, `/think`, `/style`, `/changelog`, `/theme` and `/output`.

## options.json

All settings except [style](style.md) and what aic remembers are in one file, with an explanation above every line:

| You run | It is in |
|---|---|
| the installed aic | `%APPDATA%\AIC\options.json` |
| aic from its source code | the folder of the source |

Close aic before you change it in Notepad, or start aic again afterwards. Comments and a comma too many are fine. In a path, write every `\` twice. When the file has a mistake,
aic starts with the standard settings, says so, and keeps yours as `options.json.broken`. To get a standard value back, remove its line. To get
all of them back, remove the file.

## All settings by name

| In `options.json` | In the settings screen | Tab |
|---|---|---|
| [`allowedCommands`](permissions.md#never-ask-for) | Never ask for | Permissions |
| [`animations`](look.md#animations) | Animations | Look |
| [`changelog`](git-and-docs.md#always-write-the-changelog) | Always write the changelog | Git & docs |
| [`checks`](tools.md#check-a-file-after-every-change) | Check a file after every change | Tools |
| [`codeMap`](agents.md#map-of-the-code) | Map of the code | Agents |
| [`commandTimeout`](permissions.md#stop-after-seconds) | Stop after seconds | Permissions |
| [`compressAt`](model.md#begins-at-percent-of-the-context) | Begins at percent of the context | Model |
| [`compression`](model.md#way) | Way | Model |
| [`contextPrecision`](model.md#precision) | Precision | Model |
| [`contextSize`](model.md#size) | Size | Model |
| [`deniedCommands`](permissions.md#always-refuse) | Always refuse | Permissions |
| [`downloadFolder`](model.md#downloads-go-to) | Downloads go to | Model |
| [`formatters`](tools.md#format-a-file-after-every-change) | Format a file after every change | Tools |
| [`gitCommits`](git-and-docs.md#commit-after-the-work) | Commit after the work | Git & docs |
| [`inNormalMemory`](model.md#part-in-normal-memory) | Part in normal memory | Model |
| [`keysFromEnvironment`](online.md#use-keys-from) | Use keys from | Online |
| [`layout`](look.md#header-and-input) | Header and input | Look |
| [`learnPreferences`](memory.md#learn-from-what-you-say) | Learn from what you say | Memory |
| [`maxSteps`](agents.md#most-steps-per-task) | Most steps per task | Agents |
| [`maxVramGb`](model.md#memory-limit-in-gb) | Memory limit in GB | Model |
| [`mcpServers`](tools.md#mcp-servers) | MCP servers | Tools |
| [`model`](model.md#model) | Model | Model |
| [`loadModelAtStart`](model.md#load-it-at-start) | Load it at start | Model |
| [`toolCalls`](model.md#way-of-calling-tools) | Way of calling tools | Model |
| [`modelPerRole`](online.md#who-uses-what) | Who uses what | Online |
| [`onlineCompressAt`](online.md#summarise-from) | Summarise from | Online |
| [`onlineEffort`](online.md#how-much-they-think) | How much they think | Online |
| [`onlineServer`](online.md#your-own-server) | Your own server | Online |
| [`modelFolders`](model.md#folders-with-models) | Folders with models | Model |
| [`output`](look.md#how-much-you-see) | How much you see | Look |
| [`parallelTasks`](agents.md#coding-agents-at-the-same-time) | Coding agents at the same time | Agents |
| [`permissions`](permissions.md#change-files-run-commands-read-web-pages-use-mcp-tools) | Change files, run commands, read web pages, use MCP tools | Permissions |
| [`questions`](agents.md#when-in-doubt) | When in doubt | Agents |
| [`readStep`](model.md#read-step) | Read step | Model |
| [`redFrom`](look.md#red-from-percent) | Red from percent | Look |
| [`resumeAtStart`](memory.md#go-on-with-the-last-one-at-start) | Go on with the last one at start | Memory |
| [`selfCheck`](agents.md#check-own-work-at-the-end) | Check own work at the end | Agents |
| [`sessionFolder`](memory.md#kept-in) | Kept in | Memory |
| [`spendingLimit`](online.md#ask-at-this-many-dollars) | Ask at this many dollars | Online |
| [`splash`](look.md#logo-at-the-start) | Logo at the start | Look |
| [`systemStats`](look.md#meters-in-the-status-line) | Meters in the status line | Look |
| [`systemWarnings`](look.md#warn-when-almost-full) | Warn when almost full | Look |
| [`temperature`](model.md#creativity) | Creativity | Model |
| [`theme`](look.md#theme) | Theme | Look |
| [`thinking`](agents.md#everybody) | Everybody | Agents |
| [`thinkingPerRole`](agents.md#per-role) | Per role | Agents |
| [`updates`](tools.md#new-versions-of-aic) | New versions of aic | Tools |
