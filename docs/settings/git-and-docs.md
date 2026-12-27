# Git and documents

`/settings`, tab **Git & docs**.

![The tab Git & docs in the settings](../images/settings-git.png)

## Git

### Commit after the work

`gitCommits` · choice · default: `off`

When the work on your request is done:

| Choice | What it does |
|---|---|
| `off` | nothing, until you say `/commit` |
| `ask` | proposes a commit, with its message and files |
| `auto` | commits by itself |

Only the files of the work are committed, and **nothing is ever pushed**.

## Documents

### Always write the changelog

`changelog` · choice · default: `off`

A worker cannot finish before it has said what changed, and aic writes it to `CHANGELOG.md`.

| Choice | What it does |
|---|---|
| `off` | no |
| `keep` | as on [keepachangelog.com](https://keepachangelog.com), with *Added*, *Changed*, *Fixed* and so on below *Unreleased* |
| `dated` | a list for every day |

`/changelog on` does the same, and `/changelog release 1.2.0` closes a version.

### Style of README.md

Opens your own copy of `skills\readme.md` in Notepad. `/init` and `/readme` write a README the way it says. This is a file, not a line in
`options.json`.
