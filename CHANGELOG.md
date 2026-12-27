# Changelog

All notable changes to this project are written down in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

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
