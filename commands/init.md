---
description: Study the project, and write AGENTS.md (which every agent always reads) and README.md
mode: build
---
Do not study the project yourself. Give this at once to one coder, with these instructions in full:

Write or improve two files in the root of the project: AGENTS.md for the AI and programmers who work on it, and README.md for people who want to use it. If a file exists, keep what the user wrote, correct what is wrong and add what is missing. If there is a CLAUDE.md or .editorconfig, use what is in it.

Study first: list the files, read the project files (such as .csproj, composer.json, package.json), the entry point, and at least one typical file of every kind. Run the build and the tests to be sure that the commands work.

AGENTS.md, in at most 60 lines:
1. What it is, in one or two sentences.
2. Commands: build, run, test, one single test. Only commands that you tried or that are defined in the project.
3. Structure: which folder or file does what, and how a request or action travels through it.
4. Conventions that the code really follows, each with a file as an example.
5. Pitfalls: what is easily done wrong here.
Leave out what is obvious, general advice, and everything you did not see for yourself.

README.md: first read the skill "readme" with read_skill, and follow that style.

$ARGUMENTS
