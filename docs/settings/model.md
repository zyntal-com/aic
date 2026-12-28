# Model

Which language model aic uses, how much it can remember, and how much memory it takes. `/settings`, tab **Model**.

These settings load the model again, which takes a moment. If the new choice does not work, aic goes back to the one before.

![The tab Model in the settings](../images/settings-model.png)

## The model

### Model

`model` · text · default: `MiniCPM5-15B-A2.5B-IQ3_M`

The model to start with: a file name, or a part of it. Empty takes the first model that is found. `/model` changes it too, and also searches
and downloads. See [which models work](../models.md). `aic --model name` uses another one just this time.

### Load it at start

`loadModelAtStart` · on or off · default: `false`

When aic starts, it asks which model to begin with: the one of the last time, another one on your PC, or a new one to download first. You can also start without a model, and load one later with `/model`. Switch this on when you always use the same model: aic then loads it without asking.

### Way of calling tools

`toolCalls` · `auto`, `own` or `common` · default: `auto`

Every family of models learned to call tools in its own way. `own` always uses that way. `common` uses the way of Qwen, and explains it to the model; code needs no escaping there. `auto` takes what did best in our tests, and otherwise the model's own way. Try another one when a model talks well but does not use its tools. It counts when the model is loaded again.

### Folders with models

`modelFolders` · list of folders · default: `["models", "%USERPROFILE%\\.lmstudio\\models"]`

Where aic looks for `.gguf` files. Models of LM Studio are found by themselves. In the settings screen, put `;` between folders. A relative
path starts at the folder of `options.json`.

### Downloads go to

`downloadFolder` · folder · default: `%LOCALAPPDATA%\\AIC\\models`

Where models from Hugging Face are kept.

One model is several GB, so choose another disk when this one is full, such as `D:\Models`. Models that
are there already are not moved.

### Creativity

`temperature` · 0 to 2 · default: `0`

`0` uses what the makers of the model advise, which is nearly always best. Lower is more predictable, higher is more varied.

## Context

The context is everything the model has in mind: your request, the files it read, and what it did. **All tasks share it**, and one task may use
all of it.

### Size

`contextSize` · tokens, 16384 or more · default: `262144`

In the settings screen: 32k, 64k, 128k, 256k or 512k. A model that supports less gets its own maximum. The memory is reserved at the start, so
**a smaller context is the first thing to try when a model does not fit**.

### Precision

`contextPrecision` · choice · default: `q8`

| Choice | What it does |
|---|---|
| `q8` | half the memory, with practically no loss |
| `f16` | exact, twice the memory |

### Read step

`readStep` · 128 to 2048 · default: `512`

How many tokens the graphics card reads in one go. `1024` reads long texts about 20 percent faster, but takes almost 1 GB more memory.
`256` takes the least.

### Part in normal memory

`inNormalMemory` · 0 to 100 percent · default: `0`

How much of the model is kept in the normal memory of the PC instead of on the graphics card. `0` is the fastest. Raise it a little at a time for a
model that just does not fit, or for a smaller card. It costs the least with models made of experts, such as MiniCPM5, as only the experts move.
With other models whole layers move, together with their part of the context. See [what it costs](../results.md).

### Memory limit in GB

`maxVramGb` · 1 to 1000 · default: `12`

Set this to what your graphics card can spare. aic warns when a model needs more, and the model screen shows what fits. It is a warning, and
does not stop you.

## Compression of long conversations

### Way

`compression` · choice · default: `smart`

| Choice | What it does |
|---|---|
| `smart` | first shortens old results and thoughts, and summarises when that is not enough |
| `summary` | only summarises |
| `off` | only when the whole context is full |

`/compact` compresses the conversation with the coordinator right away.

### Begins at percent of the context

`compressAt` · 5 to 95 · default: `40`

How much of the context one conversation may fill before it is compressed. Lower is faster, as reading slows down with everything that is
already there. Higher remembers more details.
