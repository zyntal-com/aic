# Using aic

Type what you want, in your own words. The coordinator looks at your project, gives the work to one or more workers, and tells you the
outcome. You can go on typing while they work. Every file has one owner at a time: tasks that share a file take turns, and the same work is
not started twice.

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

## Modes

- **build** changes files, and asks before it runs commands that can do harm.
- **plan** only looks. It ends with a plan, and `/go` carries it out.
- **auto** never asks. Only for projects that you can restore: see [safety](safety.md).

Workers make numbered steps before they start, and you see them being ticked off. The steps stay as they are: a worker can add one at the end,
or skip one with a reason, but not quietly rewrite or drop them.

## Commands

| | |
|---|---|
| `/plan add a login`, `/go` | make a plan, carry it out |
| `/tasks`, `/log 1` | all tasks; everything a worker thought and did |
| `/tell 1 use PDO`, `/stop 1` | tell a running worker something; stop it |
| `/undo 1`, `/redo 1` | put back what a task changed (until you close aic) |
| `/diff`, `/commit` | what changed; commit exactly the files of the work |
| `/init`, `/readme` | study the project and write AGENTS.md and README.md |
| `/review`, `/test`, `/fix`, `/explain` | ready-made requests |
| `/changelog on` | from now on every change goes into CHANGELOG.md. `/changelog release 1.2.0` closes a version |
| `/style`, `/think` | how your code should look; how much everybody thinks |
| `/memory`, `/remember`, `/forget` | what aic knows about you and the project |
| `/new`, `/resume`, `/sessions`, `/compact` | conversations |
| `/model`, `/get qwen coder` | switch, search and download models |
| `/settings`, `/theme`, `/output` | everything else |
| `/status`, `/stats`, `/update` | the model, your PC, a new version |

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
