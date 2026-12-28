# Online

aic runs on your own graphics card. When you want more than that card can do, an online model can take over: for everybody, or only for some roles.
`/model`, tab **Online**, chooses one, and `/settings`, tab **Online**, holds these settings. [Using online models](../online.md) explains the rest.

**With an online model, your code goes to that company.** aic asks once for every project, and the line below the input always shows it.

## Who uses what

### Coordinator, Coder, Explorer, Reviewer, Tester, Auditor

`modelPerRole` · a model per role · default: `{"coordinator":"same","coder":"same","explorer":"same","reviewer":"same","tester":"same","auditor":"same"}`

`same` is the [model](model.md#model) that everybody uses. Otherwise the name of an online model, such as `claude:claude-opus-5-6`. A good mix is a strong online model as
coordinator, and your own card for the workers. Notes and `/btw` always use the model of everybody.

## Use

### How much they think

`onlineEffort` · `auto`, `low`, `medium`, `high`, `xhigh` or `max` · default: `auto`

More thinking helps with difficult work, and costs more. `auto` is `medium`, and `high` for roles that you let think the most in [Thinking](agents.md). A model that does not
know a level takes the nearest one below it.

### Summarise from

`onlineCompressAt` · 20000 to 900000 tokens · default: `150000`

From this length on, a conversation is replaced by a summary that the model writes itself: what you want, what is done, what it learned, and what is left. The coordinator and every worker
have a conversation of their own. Lower is cheaper, as every step pays for reading everything again. Higher remembers more details. It is never beyond the length from which a model
costs more (Claude Haiku 5.5: 85k), and at most 70% of what a model can read. [Compression](model.md#way) `off` waits until 85% of what it can read.

### Ask at this many dollars

`spendingLimit` · a number · default: `2`

What one conversation may cost. At this limit aic stops and asks whether it may go on for as much again. With `aic -p` nobody can answer, so then it ends. `0` is no limit.
aic counts with the prices in `online-models.json`, so the bill can be a little different, and a request that is already on its way is finished. Set a limit at the service too.

### Your own server

`onlineServer` · an address · default: `http://localhost:1234/v1`

LM Studio (`http://localhost:1234/v1`; its screen Developer shows the number when it is another one), Ollama (`http://localhost:11434/v1`), llama-server or vLLM. On another computer
of yours works too, and then aic asks whether your code may go there.

### Use keys from

`keysFromEnvironment` · names, with a `;` between them · default: `[]`

Environment variables with a key that aic may use, such as `OPENAI_API_KEY`. `/login` offers one when it finds it. A key that you enter with `/login` is not here and in no file:
the Credential Manager of Windows keeps it.
