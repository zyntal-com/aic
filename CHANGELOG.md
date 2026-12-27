# Changelog

All notable changes to this project are written down in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- `/btw`: a chat beside the work, in a window on the left. Ask about the code or about what the team is doing, while the team goes on. It can look into the project, but it can change nothing. `Esc` or a click on ✕ closes it.
- **Starters**: tested beginnings that a worker builds on, instead of beginning from nothing. The first one is a game in a maze with pygame, such as Pac-Man. You can add [your own](https://zyntal-com.github.io/aic/customising.html#starters-starters).
- Good habits for games: speed that does not depend on the computer, a safe start, levels that can be won, and testing the play itself.

### Fixed
- With PowerShell 7, workers were told that `&&` does not exist.
- You are no longer asked what you already said.
- A worker that keeps trying without finishing a step is told to take another way, instead of going round in circles until its steps are used up.
- "It does not work" goes straight to a coder who has to repair it and prove it, and not first to somebody who only looks.
- Test scripts such as `_check_levels2.py` are cleaned up, also when the worker forgot to say that they are temporary.

## [0.2.0] - 2026-12-27

Checked from top to bottom, and tried with real work in a large project. [See what it did](https://github.com/zyntal-com/aic/blob/main/docs/results.md), also where it failed.

- **Finds its way in large projects.** A map of your code tells the agents where everything is. In a project with 1,165 code files it found the right method
  in 10 seconds.
- **Safer.** Only a short list of exact commands runs without asking, and "only look" now really means that nothing is changed.
- **Does not freeze or forget.** Several ways to get stuck are gone, and `/compact` summarises instead of forgetting everything.
- **Smaller cards.** A part of the model can live in normal memory, and a small context no longer makes all tasks fail.
- **A face.** A logo, a start screen in large pixels, and [documentation of every setting](https://zyntal-com.github.io/aic/settings/).

### Added
- Every file has one owner at a time: tasks that share a file take turns, and the same work is not started twice.
- The steps of a plan are fixed. A worker can add one, or skip one with a reason, but not quietly drop them.
- **A map of the code** for large projects. The agents find classes, methods and who uses them without reading whole files, and so can you with `/map`. It keeps itself up to date, and can be turned off.
- The logo in large pixels while the model loads. Any key skips it, and `/settings` turns it off.
- A logo, the same in the app, on its icon and in the documentation.
- A part of the model can be kept in normal memory, for a larger model or a smaller graphics card. Off by default, as it is slower.
- A page with [test results](https://github.com/zyntal-com/aic/blob/main/docs/results.md).
- Documentation of every setting, in the same groups as the settings screen.
- `!command` runs in the background, and `Esc` stops it.
- `aic --resume <name>` goes on with a certain conversation.

### Changed
- Models and conversations are now in `%LOCALAPPDATA%\AIC`, and no longer in `%TEMP%`, where Windows may clean them up. What is there already is moved by itself.
- The uninstaller asks whether your models, conversations and settings have to go too.
- What you approve with "always" is now said in the question, and covers less.
- `/undo` and `/commit` still know the tasks from before `/new`, `/resume` or another model.
- Git is asked much less, and the live view of an agent costs hardly any processor time.
- While one task makes room in a full context, the others wait instead of stopping too.

### Fixed
- When you ask to only look, nothing can be changed any more, and no workers are started to write reports.
- With a nearly full context, the meter in the status line could stop a task.
- With a small context fewer tasks work at the same time and files are read in smaller parts, instead of all tasks failing.
- Commands for Linux are sent back to the worker, instead of asking you to approve something that cannot work here.
- The screen and the agents could wait for each other for ever when a task failed on which another one waited.
- `/compact` made the coordinator forget everything instead of summarising it.
- A long list from Gemma, or many parameters from MiniCPM, could stop everything for minutes.
- A file that holds marks such as `<think>`, or an example of a tool call, was damaged or misunderstood.
- A model or context that does not load no longer ends aic: it goes back to the settings that worked.
- Settings changed in Notepad or by another aic are no longer overwritten, and `null` in `options.json` does no harm.
- Code in a folder named `packages` was skipped, although many projects keep everything there. Copies made with `git worktree` are now skipped instead.
- Downloads go on after a broken connection, and work with a folder on another PC.
- Pasting a long text, and signs such as ✅, no longer upset the screen.
- A slow website or a locked file no longer fails a task.

### Security
- Some commands ran without asking although they could run other code, write files or read outside the project. Now only exact, known forms do.
- Checking a Python file could run a file named `ast.py` of the project.
- The approval of a long command did not show its end.
- Settings inside a repository could start programs when the agents only looked at it.
- `.git` and `.aicoding` could be written to through nested folders and special names.
- A malicious model file could end aic, and texts of a project could send codes to the terminal.
- Publishing a release is now separated from building it, with fixed versions of all tools.

## [0.1.0] - 2026-12-27

The first release. Highly experimental: tested on one PC, with a Radeon RX 9070 XT.

### Added
- A coordinator and up to four workers that program at the same time, on your own graphics card.
- 256k of context within 12 GB of graphics memory, with automatic compression of long conversations.
- Build, plan and auto mode, numbered plans, guided questions, and undo per task.
- Memory for your wishes, and a style menu per language that aic checks itself.
- Best practices, roles, skills and commands as text files.
- Git: looking into the history, `/diff` and `/commit`.
- `/init` writes AGENTS.md and README.md, and `/changelog` keeps a changelog.
- Conversations per folder with `/resume`, and what you typed with the up arrow.
- A model screen with a search on Hugging Face, downloads, and a check whether a model fits.
- Eight themes, a live view of every agent, and meters for your PC.
- An installer, updates with `/update`, and removal through Windows.
