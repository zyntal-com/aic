# How it works

C# and .NET 11, for Windows, in one process. There is no server and no Python. The only package is LLamaSharp; the screen, the tools, the
updater and the meters use Windows directly.

```
 you ── Screen ── App ── Team ─┬─ coordinator (lane 0) ─┐
                               ├─ workers (lanes 1-4) ──┼── ModelEngine ── llama.cpp ── Vulkan ── your card
                               └─ note taker (lane 5) ──┘
```

| Folder | What is in it |
|---|---|
| `Online` | the models of Claude, OpenAI, Gemini and own servers: `Wire` is how each wants its requests, `OnlineClient` sends them, `Ledger` counts the costs, `Access` holds keys and what the user agreed to |
| `Engine` | `ModelEngine` runs the model, `ChatFormat` speaks the language of each family, `Gguf` reads what a model says about itself, `Downloads` |
| `Agents` | `Agent` is the loop of one mind, `Team` the coordinator and its workers, `Toolbox` their tools; also permissions, shell, git, changelog, MCP |
| `Memory` | wishes, style, sessions, and the library of texts |
| `Ui` | the screen, the settings panel, themes, the live view |
| `practices`, `roles`, `skills`, `commands`, `styles` | the texts and choices that shape the agents |

## A few decisions

**One model, several lanes.** All conversations share one context window and go through the graphics card in shared batches. That is much
faster than taking turns, and one task may use the whole window. The context is stored in 8 bits, which is how 256k fits.

**Conversations only grow.** Then the card never reads anything twice. When one becomes long, old results of tools are shortened first, and
then the agent writes a summary for itself. What you asked is kept word for word.

**Do not ask a small model to behave; check it.** It overlooks its own habits, says that work is done when it is not, and invents wishes that
you never had. So the program itself checks style in new lines, holds workers to their plan, sends syntax errors back, and only remembers
wishes that you really said.

**Only our own markup may contain control tokens.** A file that happens to contain the end mark of a conversation is read as plain text.

**Every file has one owner.** A task says which files are its own, and tasks that would meet take turns. That is simpler and safer than
putting changes together afterwards.

**What runs without asking is a short list of exact forms**, and everything else asks. A pattern that tries to recognise what is dangerous
always forgets something.

**The screen writes only what changed**, in one piece. That is why it does not flicker.

## The engine

`setup.ps1` downloads one exact build of llama.cpp and compares its checksum. It must be the build that LLamaSharp was made for: change the
two together, and the checksum with them.

## Releasing

1. Write what is new in `CHANGELOG.md`, below `## [x.y.z] - date`.
2. Put `x.y.z` in `version.txt`.
3. Push to `main`.

`.github/workflows/release.yml` sees that the version is new, runs the tests, builds and tries the installer in a job that may
not write anything. A second job signs where the files come from, and publishes. Every installed aic hears about it within a day.
