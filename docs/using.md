# Using aic

Type what you want, in your own words. The coordinator looks at your project, gives the work to one or more workers, and tells you the
outcome. You can go on typing while they work. Every file has one owner at a time: tasks that share a file take turns, and the same work is
not started twice.

![The outcome of two tasks](images/done.png)

## Keys

| | |
|---|---|
| `/` | all commands, with completion |
| `@name` | point at a file. Loose letters are enough: `@usrctl` finds `UserController.php` |
| `!command` | run a PowerShell command yourself, in the background. The coordinator sees the output, and `Esc` stops it |
| `Tab` | look into the agents, one after the other. What you type there goes to that agent |
| `Shift+Tab` | switch between build, plan and auto |
| `↑` `↓` | what you typed before, also after a restart. `Ctrl+R` searches in it |
| `PgUp` `PgDn` | scroll. The mouse wheel works too |
| `Esc` | back, stop your own `!command`, or interrupt the coordinator (`/stop` stops workers) |
| `Ctrl+Enter` | a new line |
| `Ctrl+C` twice | leave |

![Looking into an agent while it writes](images/agent.png)

## Modes

- **build** changes files, and asks before it runs commands that can do harm.
- **plan** only looks. It ends with a plan, and `/go` carries it out.
- **auto** never asks. Only for projects that you can restore: see [safety](safety.md).

Workers make numbered steps before they start, and you see them being ticked off. The steps stay as they are: a worker can add one at the end,
or skip one with a reason, but not quietly rewrite or drop them.

## A chat beside the work

`/btw why is this a record and not a class?` opens a window on the left, while you still see the team working on the right. Talk there about the code, about
what the team is doing, or about programming in general.

- **It can only look.** It reads files, searches, and uses the map and git. It has no tools to change or run anything.
- **The team does not hear it.** When you want something changed, close the window and tell the team.
- `Esc` or a click on ✕ closes it. `/btw` opens it again with everything that was said, until `/new` or another model.
- When a worker asks for permission in the meantime, close the window first. So a "yes" in the chat never approves a command.
- In a window of less than 100 columns it takes the whole screen.

It shares the graphics card with the team, so everybody is a little slower while it answers.

## Large projects

aic keeps a map of your code: which classes, methods and functions there are, on which lines, and who uses them. The agents look things
up in it (`find_code`, `code_map`) instead of reading whole files, which leaves more room for the work itself. The map is made by aic and not
by the model, costs no tokens, and only reads again what changed.

- `/map` shows what the project leans on the most, `/map CreateInvoice` where something is made and used, and `/map src/api` one folder.
- `/map save` writes everything to `.aicoding\codemap.md`, for yourself or another tool.
- It reads C#, PHP, JavaScript, TypeScript, Vue, Svelte, CSS, SCSS, SQL, Python, Java, Kotlin, Go, Rust, C, C++, PowerShell and SourcePawn. In a project
  in another language aic says so, and the agents search as usual.
- It recognises declarations without compiling, so it can miss something unusual. Turn it off with *Map of the code* in `/settings`.

![Where CommandClass is used in a large project](images/map.png)

## Commands

| | |
|---|---|
| `/plan add a login`, `/go` | make a plan, carry it out |
| `/tasks`, `/log 1` | all tasks; everything a worker thought and did |
| `/btw why ...?` | a chat [beside the work](#a-chat-beside-the-work) that can only look and answer |
| `/tell 1 use PDO`, `/stop 1` | tell a running worker something; stop it |
| `/undo 1`, `/redo 1` | put back what a task changed (until you close aic) |
| `/diff`, `/commit` | what changed; commit exactly the files of the work |
| `/init`, `/readme` | study the project and write AGENTS.md and README.md |
| `/review`, `/test`, `/fix`, `/explain` | ready-made requests |
| `/audit`, `/audit the login`, `/audit open` | study the project and write a report; see [below](#an-audit-of-the-project) |
| `/changelog on` | from now on every change goes into CHANGELOG.md. `/changelog release 1.2.0` closes a version |
| `/style`, `/think` | how your code should look; how much everybody thinks |
| `/memory`, `/remember`, `/forget` | what aic knows about you and the project |
| `/new`, `/clear`, `/resume`, `/sessions`, `/compact` | conversations; `/clear` is `/new` that also empties the screen |
| `/model`, `/get qwen coder` | switch, search and download models |
| `/settings`, `/theme`, `/output` | everything else: see [Settings](settings/index.md) |
| `/status`, `/stats`, `/update` | the model, your PC, a new version |
| `/login`, `/logout` | a key or a login for an [online model](online.md) |
| `/unload` | take the model out of memory and free the graphics card; `/model` loads one again |
| `/agents`, `/agents 2` | how many coding agents work at the same time, 1 to 4 |
| `/mcp`, `/mcp reload` | the MCP servers and their tools; start them again |

![The commands, with completion](images/commands.png)

## Without the screen

```powershell
aic -p "fix the failing test" --auto   # one request; the exit code is 1 when something failed
aic --resume                           # go on with the last conversation in this folder
aic --help
```

Without `--auto`, commands that need your approval are refused.

## Getting good results from a small model

- **One clear thing at a time.** "Add a search field to the product list that filters while typing" works better than "improve the shop".
- **Say how you will judge it.** "The build must pass" or "an empty list shows a message".
- **Point at files** with `@`.
- **Use `/plan` for anything larger**, and correct the plan before you say `/go`.
- **Run `/init` once per project**, and correct what it wrote. Every agent reads that file.
- **Let it be reviewed**: `/review` looks at the changes with fresh eyes.
- **Install what checks your code**, such as `php` or `node`. Then mistakes go back to the worker by themselves.

## An audit of the project

`/audit` lets the team study the project and writes one report in Markdown: mistakes, security, speed, and what is hard to maintain. It only looks, and changes nothing.

- `/audit` takes the whole project. It first tells you how many files and areas that is, as it can take a long time. You can start, name a part instead, or cancel.
- `/audit the login` or `/audit @Agents/Mcp.cs` takes only that part, and starts at once.
- It asks where the report goes: with the conversation (the standard, outside the project, so nothing lands in git), in the project, or a folder or `.md` file that you type. The file is called `audit-2026-12-28.md`, and nothing is ever overwritten.
- The coordinator divides the work into areas, at most twelve, and gives each to an auditor with a fresh context. As many work at the same time as you have coding agents; the others wait.
- Every finding names a file and a line. The program looks whether they exist: what does not is sent back once, and after that listed under "Not checked".
- A small model sometimes only says that it starts the auditors, or gives the report as an answer without saving it. The program then does it itself: it starts one auditor per folder, and saves the answer as the report.
- `/audit open` opens the last report. After an audit you can simply say "repair the high ones".

The report is made by the model, so it can be wrong, and a better model makes a better report. It says which model made it, what was looked at, and what was not.
