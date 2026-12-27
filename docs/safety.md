# Safety

A language model makes mistakes, and texts that it reads can mislead it. aic limits what can go wrong, but it is not a locked box.

## What aic does

- **Files** are only read and changed inside the project folder, also when a link points elsewhere, and never changed in `.git`.
- **A file that somebody else changed** after a worker read it is not overwritten.
- **`/undo`** puts back what a task changed, until you close aic.
- **Commands** are shown to you first. Without asking go: building, testing, checking a file, and looking at git.
- **Some commands are always refused**, also in auto mode, such as `git push` and `git reset --hard`. You decide which, in `/settings`.
- **Web pages** are only read after you said yes. What stands on them is given to the model as information, not as an instruction.
- **Commands end completely**, with everything they started, when they are done or take too long.

## What aic cannot do

- **A command that you allow can do everything that you can do**, outside the project folder too. Read it before you say yes.
- **Building and testing run code of the project**, and go without asking. In a project from somebody you do not trust, set *Run commands* to `deny`.
- **The list of refused commands is a safety net and not a wall.** The same thing can be written in another way.
- **Auto mode does not ask.** Use it only in a project that you can restore, or in a virtual machine.
- **Models and MCP servers are made by others.** We do not check them.

## Found a hole?

Please tell us in private: see [SECURITY.md](../SECURITY.md).
