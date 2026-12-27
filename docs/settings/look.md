# Look

`/settings`, tab **Look**. Changes are seen at once.

![The tab Look in the settings](../images/settings-look.png)

## Colours and movement

### Theme

`theme` · choice · default: `ember`

| Choice | What it does |
|---|---|
| `ember` | warm orange, like glowing coals |
| `ocean` | calm blue and green |
| `forest` | green and earth |
| `neon` | bright lights at night |
| `dracula` | purple and pink |
| `nordic` | cool and quiet |
| `daylight` | for a terminal with a light background |
| `mono` | no colours, only grey |

`/theme` shows them while you choose.

### Logo at the start

`splash` · on or off · default: `true`

Shows the logo in large pixels while the model loads. Any key goes on to the app right away, and what you type is kept.

### Animations

`animations` · on or off · default: `true`

Moving signs and travelling light while work is going on. Turn it off for a calmer screen, or over a slow remote connection.

## Screen

### Header and input

`layout` · choice · default: `fixed`

| Choice | What it does |
|---|---|
| `fixed` | the header stays at the top and the input at the bottom. Scroll with `PgUp`, `PgDn` or the mouse wheel |
| `flowing` | everything moves down with the text, as in an ordinary terminal |

## This PC

### Meters in the status line

`systemStats` · on or off · default: `true`

Processor, memory, graphics card and disk: green is fine, yellow is getting full, red is almost full.

### Warn when almost full

`systemWarnings` · on or off · default: `true`

Says so in the conversation, with advice, when the memory, the graphics memory or a disk is almost full.

### Red from percent

`redFrom` · 30 to 98 · default: `90`

From where memory counts as almost full. Yellow begins 15 lower. The graphics memory gets 5 more, as the model fills a large part of it on
purpose. A disk is red below 15 GB of free space.

## Work

### How much you see

`output` · choice · default: `normal`

| Choice | What it does |
|---|---|
| `quiet` | only answers, results and problems |
| `normal` | also every step of the workers |
| `detailed` | also the changes in the code and the output of commands |

`/output` changes it too. Whatever you choose, `Tab` shows everything of one agent.
