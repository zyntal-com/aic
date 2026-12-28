# Safety

A language model makes mistakes, and texts that it reads can mislead it. aic limits what can go wrong, but it is not a locked box.

## What aic does

- **Files** are only read and changed inside the project folder, also when a link points elsewhere, and never changed in a `.git` or `.aicoding` folder.
- **Every file has one owner at a time.** Tasks that share a file take turns, and a file that somebody else changed after a worker read it is not overwritten.
- **`/undo`** puts back what a task changed, until you close aic.
- **Commands** are shown to you first, in full: a long one can only be approved after you scrolled to its end. Without asking go only a few exact forms of building, testing, checking a file and looking at git. The whole list is in [`SafeCommands.cs`](https://github.com/zyntal-com/aic/blob/main/Agents/SafeCommands.cs).
- **"Always"** covers one kind of command, such as `dotnet run`, or else only exactly this command. The question says which.
- **Plan mode** runs nothing of the project, so also no builds and tests.
- **A repository that would start programs** through its own git settings cannot do that while the agents look at it. A commit does run its hooks.
- **Commands that come with a project** (`.aicoding\commands`) can never loosen the mode that you chose.
- **Some commands are always refused**, also in auto mode, such as `git push` and `git reset --hard`. You decide which, in `/settings`.
- **Installing something on your PC** always asks, also in auto mode, as a small model sometimes guesses names of packages.
- **The web** is only read, searched or used for a download after you said yes. Programs are never downloaded. What stands on them is given to the model as information, not as an instruction.
- **An online model** gets nothing before you agreed to it for this project. Your keys are kept by Windows and never shown, and only go to the service they belong to. See [online models](online.md).
- **Commands end completely**, with everything they started, when they are done or take too long.

![A question before a command runs](images/ask.png)

## What aic cannot do

- **A command that you allow can do everything that you can do**, outside the project folder too. Read it before you say yes.
- **Building and testing run code of the project**, and go without asking. In a project from somebody you do not trust, set *Run commands* to `deny`.
- **The list of refused commands is a safety net and not a wall.** The same thing can be written in another way.
- **Auto mode does not ask.** Use it only in a project that you can restore, or in a virtual machine.
- **Models and MCP servers are made by others.** We do not check them.

## Found a hole?

Please tell us in private: see [SECURITY.md](https://github.com/zyntal-com/aic/blob/main/SECURITY.md).
