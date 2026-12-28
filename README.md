<p align="center"><img src="docs/images/logo.svg" width="104" alt=""></p>
<h1 align="center">aic</h1>

<p align="center"><b>A team of AI programmers in your console, running on your own graphics card.</b></p>

<p align="center">
  <a href="https://github.com/zyntal-com/aic/releases/latest"><img src="https://img.shields.io/github/v/release/zyntal-com/aic?label=release&color=blue" alt="Release"></a>
  <a href="https://github.com/zyntal-com/aic/actions/workflows/ci.yml"><img src="https://github.com/zyntal-com/aic/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green.svg" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/status-highly%20experimental-orange.svg" alt="Status: highly experimental">
</p>

You say what you want. A **coordinator** divides the work, and up to four **workers** carry it out at the same time: they read your
project, plan, write code, run it, and repair their mistakes. The language model runs inside the app, on your graphics card.

> [!WARNING]
> **Highly experimental.** This was built in a very short time, and is tested on one PC. It uses small models, and those make mistakes:
> look at what they write, above all where security matters. Use it in projects that you can restore, such as a git repository.

<p align="center"><img src="docs/images/start.gif" width="720" alt="The start of aic: the logo falls into place while the model loads"></p>

![Three workers at the same time](docs/images/work.png)

<p align="center"><em>Three workers at the same time, each with a plan of its own. See <a href="docs/results.md">what came out of it</a>, and try the screen without a model: <code>aic --demo</code>.</em></p>

## Private and open

- **100% open source**, under the MIT license.
- **No telemetry, no tracking, no account.** With a model on your own card, your code, your questions and the answers stay on your PC.
- **No cloud, unless you choose it.** Without internet everything works, except what needs it by nature. You can use an [online model](docs/online.md) of Claude, OpenAI or Gemini; aic asks for every project before anything goes there.

These are all the connections that aic makes itself:

| When | With | What for |
|---|---|---|
| once a day | GitHub | asks for the number of the newest version. Turn it off with `updates: off` in `/settings` |
| when you update | GitHub | downloads the new version |
| when you search for a model or download one | Hugging Face | your search words, and the model |
| only when you chose an online model | Anthropic, OpenAI, Google or your own server | everything the model reads: your messages, files and what commands print. aic asks once per project |
| when an agent wants to read a web page or download a file | that website | only after you said yes |
| when an agent wants to search the web | DuckDuckGo | its search words, only after you said yes |

Commands that you let the agents run, and MCP servers that you add, can make connections of their own.

## What you need

- **Windows 10 or 11**, 64-bit
- **A graphics card with 12 GB of memory or more**, and about 10 GB of free disk space for a model. With 8 GB a smaller model works, or a part of it in
  [normal memory](docs/settings/model.md#part-in-normal-memory).
- **An AMD card, for now.** aic is made for AMD and tested on one card only: a **Radeon RX 9070 XT (16 GB)** with the normal driver.
  It uses Vulkan, which NVIDIA and Intel cards also have, so it may well work there, but nobody has tried. [Tell us](https://github.com/zyntal-com/aic/issues) if you do.

## Install

In PowerShell:

```powershell
irm https://raw.githubusercontent.com/zyntal-com/aic/main/install.ps1 | iex
```

This needs no administrator rights and no .NET. Open a new terminal, go to a project, and start:

```powershell
cd C:\Projects\my-site
aic
```

The first time, aic helps you to download a model. [More about installing, updating and removing](docs/installing.md)

## What it can do

- **Work at the same time.** Up to four workers, each with its own conversation. `Tab` looks into them live, while they write.
- **Stick to a plan.** Workers make numbered steps and are held to them. `/plan` studies first and changes nothing until you say `/go`.
- **Find the way in large projects.** aic keeps a map of the code: where every class and function is, and who uses it. In a project with 1,165 code files
  the right method was found [in 10 seconds](docs/results.md).
- **Remember a lot.** 256k of context within 12 GB of graphics memory. Long conversations are compressed by themselves.
- **Learn how you like it.** Say "from now on always ..." once. `/style` has choices per language, such as XML comments in C#, and aic
  checks many of them itself on every new line.
- **Know the good habits.** Best practices for C#, PHP, Python, JavaScript, TypeScript, CSS, HTML, SQL, PowerShell and more, as text files that you can change.
- **Work with git.** The agents know what changed and why. `/diff` and `/commit`, and `/undo` for everything a task did. Nothing is ever pushed.
- **Write it down.** `/init` studies a project and writes `AGENTS.md` and `README.md`, and `/changelog on` keeps a changelog.
- **Go on later.** Conversations are kept per folder: `/resume`, and the up arrow brings back what you typed.
- **Switch models easily.** `/model` shows what you have and what fits, searches Hugging Face and downloads.
- **Look good.** Eight themes, frames, meters for your PC, and an input that stays where it is.

| ![An agent at work](docs/images/agent.png) | ![A question before a command runs](docs/images/ask.png) |
|:---:|:---:|
| `Tab`: look into an agent while it writes | You see every command before it runs |
| ![The map of the code](docs/images/map.png) | ![The outcome](docs/images/done.png) |
| `/map`: where something is, and who uses it | Afterwards: what was done, and what was tested |
| ![The model guide](docs/images/models.png) | ![The settings](docs/images/settings.png) |
| `/model`: what you have, and what fits | `/settings`: everything on one screen |

## Documentation

All of it is also on [zyntal-com.github.io/aic](https://zyntal-com.github.io/aic/), with a search.

| | |
|---|---|
| [Installing](docs/installing.md) | install, update, remove, and where everything is |
| [Using aic](docs/using.md) | the keys, the commands, and how to get good results |
| [Models](docs/models.md) | which models work, how much memory they need, and what we measured |
| [Test results](docs/results.md) | what it really did, how fast, and what went wrong |
| [Settings](docs/settings/index.md) | every setting explained, in the same groups as the settings screen |
| [Making it yours](docs/customising.md) | style, best practices, roles, commands, skills, checks and MCP |
| [Safety](docs/safety.md) | what the agents may do, and what aic cannot protect you from |
| [How it works](docs/architecture.md) | for those who want to read or change the code |
| [Changelog](CHANGELOG.md) | what is new |

## Building it yourself

Needs the .NET 11 SDK.

```powershell
git clone https://github.com/zyntal-com/aic
cd aic
.\setup.ps1 -NoModel      # gets the engine and builds
dotnet test tests
```

See [CONTRIBUTING.md](CONTRIBUTING.md).

## Thanks to

aic stands on the work of others, above all [**llama.cpp** and **ggml**](https://github.com/ggml-org/llama.cpp), the engine that runs the
models, and [**LLamaSharp**](https://github.com/SciSharp/LLamaSharp), which connects it with .NET. Also the
[.NET runtime and libraries](https://github.com/dotnet), the [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet),
[Reactive Extensions](https://github.com/dotnet/reactive), the [LLVM OpenMP runtime](https://openmp.llvm.org) and [xUnit](https://xunit.net).
Everybody's copyright and license is in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

And thanks to the makers of the models: [OpenBMB](https://huggingface.co/openbmb) (MiniCPM), [Google](https://huggingface.co/google) (Gemma) and
[Qwen](https://huggingface.co/Qwen), and to those who make them small enough for a normal PC. Models are not part of aic and have licenses of their own.

## License

[MIT](LICENSE). Copyright (c) 2026 Zyntal.com
