# Agents

How the team works. `/settings`, tab **Agents**.

![The tab Agents in the settings](../images/settings.png)

## Team

### Coding agents at the same time

`parallelTasks` · 1 to 4 · default: `4`

How many coding agents work at the same time. `/agents 2` sets it directly, `/agents` shows a list, and the frame around the input shows how many there are. More tasks than this wait their turn. With a small context fewer work at the same time, so that each has enough room: one with 32k, two with
64k, and four from 96k. They share the graphics card, so four tasks are each slower than one alone. Changing this loads the
model again.

### When in doubt

`questions` · choice · default: `ask`

| Choice | What it does |
|---|---|
| `ask` | you get a question with choices when something important is open |
| `auto` | aic decides by itself, and tells you what it chose |

### Map of the code

`codeMap` · on or off · default: `true`

Keeps a map of the code: which classes, methods and functions there are, on which lines, and who uses them. The agents look things up in it
instead of reading whole files, which helps most in [large projects](../using.md#large-projects). It keeps itself up to date and costs no
tokens. In a project whose language it cannot read, it turns itself off.

### Check own work at the end

`selfCheck` · on or off · default: `true`

Every worker compares its finished files with your request and your wishes before it may stop. Takes a little longer and catches many
mistakes.

### Most steps per task

`maxSteps` · 5 to 1000 · default: `80`

A step is one reply with tool calls. This stops a worker that goes round in circles.

## Thinking

### Everybody

`thinking` · choice · default: `off`

How much the workers think before they act.

| Choice | What it does |
|---|---|
| `auto` | decided for every task, by how difficult it is |
| `off` | the fastest |
| `minimum` | a short thought, up to 500 tokens for every step |
| `medium` | up to 3,000 tokens |
| `max` | up to 10,000 tokens: for difficult problems, and slow |

More is not always better: MiniCPM5 did better with `off` in [our tests](../models.md#what-we-measured). `/think` changes it quickly.

### Per role

`thinkingPerRole` · one choice for every role · default: `{"coordinator":"off","coder":"same","explorer":"same","reviewer":"max","tester":"same"}`

Goes before *Everybody*. `same` follows it. The coordinator talks with you, so `off` lets it answer quickly. Your own
[roles](../customising.md#roles-roles) get a line in the settings screen as well.
