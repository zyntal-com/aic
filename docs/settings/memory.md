# Memory

What aic remembers of you and your conversations. `/settings`, tab **Memory**. All of it stays on your PC.

![The tab Memory in the settings](../images/settings-memory.png)

## Learning

### Learn from what you say

`learnPreferences` · on or off · default: `true`

Say "from now on always ..." once, and aic remembers it and shows you what it learned. When this is off, it only remembers what you give it with
`/remember`.

### Remember something

Type one clear wish for all your projects. Begin with `project:` for only this one. The same as `/remember`.

## Conversations

### Go on with the last one at start

`resumeAtStart` · on or off · default: `false`

Goes on with the last conversation in the folder. For one time: `aic --resume`, or `/resume`.

### Kept in

`sessionFolder` · folder · default: `%LOCALAPPDATA%\\AIC\\conversations`

Where conversations and what you typed are kept, for every project folder. Counts after a restart.

## What is remembered

Every wish that aic knows, with *keep* or *forget*. The same as `/memory` and `/forget`.
