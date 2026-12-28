# Changelog

All notable changes to this project are written down in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.3.2] - 2026-12-28

### Added
- "All at once" in the style settings sets every choice of a language, or of all languages: to what is recommended, only the ones that are still free, or all free.

### Fixed
- The report of an audit says itself how many files were opened, which ones were not, and which tasks did not end well. Before, it believed a model that said it had looked at everything.
- A worker whose searches find nothing several times in a row is told to read the file instead.
- A task that did not end well says why. One that was stopped after it had made its files is called "stopped early", and the coordinator tells you so instead of calling it finished.
- A worker that writes a file twice with the same content is told that it is done with that file. Before, it was told to look at its last test, which sent small models round in circles.

## [0.3.1] - 2026-12-28

### Fixed
- The coordinator gets the reports of the workers whole. Longer ones, such as those of an audit, were cut in the middle, and it had to read the code again or missed what was in there.
- The report of `/audit` no longer says that the model ran on this PC when it was an online one.

## [0.3.0] - 2026-12-28

aic can now also work with online models, for everybody or only for some roles. It still runs on your own graphics card unless you choose otherwise, and asks before your code goes anywhere.
And local models get stuck less often, more of them work well, and `/audit` studies a whole project.

### Added
- `/btw`: a chat beside the work, in a window on the left. Ask about the code or about what the team is doing, while the team goes on. It can look into the project, but it can change nothing. `Esc` or a click on ✕ closes it.
- **Starters**: tested beginnings that a worker builds on, instead of beginning from nothing. The first one is a game in a maze with pygame, such as Pac-Man. You can add [your own](https://zyntal-com.github.io/aic/customising.html#starters-starters).
- The workers can search the web and download files into the project, such as the newest Bootstrap. Both ask first, and programs are never downloaded.
- When Docker runs, the workers know how to test with it, also when it is on another machine.
- aic asks at the start which model to begin with: the one of the last time, another one, or a new one to download first. With "Load it at start" in the settings, at Model, it loads the last one without asking, as before.
- `/audit` studies the whole project, or the part you name, and writes a report in Markdown with what to repair first. It changes nothing. It asks where the report goes, and warns before it takes the whole project. Places in the report that do not exist are sent back or marked.
- The search for models shows how large the files of every model are, and says at once when even the smallest is too big for your graphics memory. Before, it showed the number of parameters, which says little about that.
- The workers can test a website: `start_server` runs it in the background without a window, they look at its pages, and it is stopped when the task ends. A server started as an ordinary command is recognised and stopped within seconds, instead of waiting three minutes for it.
- A download of a model can be cancelled where you started it: Enter on the same row pauses or cancels it. Before, that was only in the tab Downloads, as "stop and remove".
- `/unload` takes the model out of memory and frees the graphics card, for a game or another program. The conversation is kept, and `/model` loads one again. The same is in the list of models, at the model in use.
- Every model in the list can be deleted, also one that is in use (it is unloaded first) and one that aic did not download itself (it says so).
- Many more families of models are spoken to in the way they learned: Nemotron 3, GLM, gpt-oss, MiniMax M2, DeepSeek, Kimi K2, Seed-OSS, Granite 4, LFM 2, Llama 3, Step, MiMo, Qwen 2.5 and the Qwen 3 models that write JSON. Only Nemotron 3 was tried with a real model; of the others the form was compared with the templates of their makers. "Way of calling tools" in the settings chooses another way.
- Very large models that come in parts can be downloaded, and count as one model: one size, one download to pause or cancel, and deleted together.
- Every family gets the sampling that its makers advise, when the model file does not say it. The estimate of the memory is better for gpt-oss and for models such as Granite 4.
- A worker is asked once more before it deletes the file that its assignment is about.
- A worker only gets the tools that its task can need, so that a small model chooses better. A value that must be one of a few is checked, and an answer that only promises the next step is sent back.
- `aic --bench` counts steps, wrong calls and promises, keeps every run, and has two more tasks. `--only` does some of them.
- **Online models**, for who wants them: Claude, OpenAI, Gemini, your ChatGPT plan, or your own server such as LM Studio or Ollama. For everybody or per role, so an online model can lead while your own card does the work. `/login` keeps your key in the Credential Manager of Windows. aic asks for every project before anything goes there, shows what it costs, and stops at your limit. Your style, best practices and remembered wishes count there too. Used for real with Claude, OpenAI, Gemini and LM Studio.
- `setup.ps1 -Backend cuda` gets the engine for NVIDIA cards, for who builds aic from the source. Not tested by us.
- `/clear` empties the screen and starts a new conversation. The one before stays, for `/resume`.
- `/agents` chooses how many coding agents work at the same time, from 1 to 4, and says how many fit in your context. The frame around the input shows the number, and it can be chosen at the start, before the model loads.
- Ctrl+C empties the input, and the frame then says that one more closes aic.
- `/mcp` shows the MCP servers and their tools, and `/mcp reload` starts them again without loading the model again.
- The coordinator knows which MCP servers are connected. Tools that a server marks as only looking can also be used by the coordinator and by workers that only read.
- Good habits for games: speed that does not depend on the computer, a safe start, levels that can be won, and testing the play itself.

### Fixed
- A worker that writes the same file with the same content again and again is told so, and stopped. Before, every write counted as progress.
- MCP servers of the usual kind work: `npx` in a folder with spaces, `args` and `env` in the settings, parameters that may be empty or have a dash in their name, objects and lists as arguments, and answers given as data or as a resource. When a server does not start, you see what it said itself. The servers start at the same time.
- A file that a worker wrote can no longer end a turn of the conversation when an old step is shortened.
- A slow download or web page gets the time it was promised, instead of stopping after a minute.
- A command in Docker is no longer refused because its language is not installed on the PC.
- `/status` without a model, `aic --resume folder`, the graphics memory with some drivers, `edit_file` with `replace_all` when the indentation differs, a formatter in a folder with spaces, and two windows of aic that save at the same moment.
- `.git.` and `.git ` are protected like `.git`, a link that leads out of the project is refused also when its end does not exist yet, and `findstr` with a dash is no longer taken for harmless.
- With PowerShell 7, workers were told that `&&` does not exist.
- The coordinator knows what is installed, and no longer starts tasks to find out.
- When the coordinator asks again for work that is being done, it now waits for the report instead of getting stuck.
- Installing something on the PC, such as with `pip install`, always asks you, also in auto mode. A small model sometimes guesses the names of packages.
- Commands that search through the whole PC are refused.
- You are no longer asked what you already said.
- A worker that keeps trying without finishing a step is told to take another way, instead of going round in circles until its steps are used up.
- "It does not work" goes straight to a coder who has to repair it and prove it, and not first to somebody who only looks.
- Test scripts such as `_check_levels2.py` are cleaned up, also when the worker forgot to say that they are temporary.
- Changing a file no longer touches a form feed or one of the rare line breaks of Unicode somewhere else in it.
- A file in an older encoding than UTF-8 no longer gets a `?` where a worker wrote a character that the encoding does not have. The worker is told instead.
- Files that a command made, such as with `dotnet new`, belong to the task: `/undo` removes them and `/commit` takes them along. Not what git ignores, and not the output of a build.
- A commit after the work, with `gitCommits` on `ask` or `auto`, only holds the files of the work. It no longer falls back on everything that is open.
- A worker that runs out of steps still reads the results of its last step before it writes its report.
- A website that answers very slowly, or a page that is built strangely, no longer keeps a worker waiting for ever.
- A downloaded model is compared with the fingerprint that Hugging Face keeps of it, so a download that went wrong after a pause is noticed.
- Pictures and fonts that a worker downloaded are no longer shown to it as text when it checks its own work.
- `look_in_git` accepts a commit written as `HEAD:file`, and an MCP server that asks something unusual no longer breaks the connection.
- A long dash, which PowerShell reads as the dash of an option, is no longer accepted in commands that run without asking.

### Changed
- Searching in a large project is faster: several files at the same time, and each opened once.
- Less waiting between the steps: programs on the PATH, the best practices and the map of the code are looked up less often, and the screen is drawn once for a block of lines.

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
