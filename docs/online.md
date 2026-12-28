# Online models

aic is made for your own graphics card, and nothing leaves your PC. But you can choose to use a model of somebody else: when your card is too small, or for work that is too hard for it.

## Begin

1. `/login` and choose a service. A key is not shown while you paste it, is tried at once, and is kept by the Credential Manager of Windows.
2. `/model`, tab **Online**, Enter on a model, and choose who uses it: everybody, the coordinator, or the workers.
3. aic asks whether this project may go to that company. It asks once for every project.

| Service | You need | Paid |
|---|---|---|
| Claude | a key from [Anthropic](https://platform.claude.com/settings/keys) | for what you use |
| OpenAI | a key from [OpenAI](https://platform.openai.com/api-keys) | for what you use |
| ChatGPT plan | your ChatGPT account; the browser opens | from your plan |
| Gemini | a key from [Google](https://aistudio.google.com/apikey) | for what you use, some models have a free tier |
| Your own server | LM Studio, Ollama, llama-server or vLLM | nothing |

A **Claude Pro or Max** plan does not work: Anthropic does not allow that in other apps. **Codex** is not a service of its own: its models are those of OpenAI, with a key or with your ChatGPT plan.
"Sign in with ChatGPT" for open-source apps is new, and OpenAI can change its rules.

## What goes there

Everything the model reads: your messages, the files it opens, and what commands print. aic asks the services not to keep it where they offer that, but their terms decide, and some keep it for a while.
With a free tier, Google uses it to improve its products.

`↑ Anthropic $0.42` below the input means that a model of Anthropic is in use, and what this conversation cost so far.

## Your rules

Everything counts online too: your [style](settings/style.md) per language, the best practices, what aic remembers, and the `AGENTS.md` of the project. Workers get the rules of their task and of all
languages in the project. An online coordinator gets them as well, and hears it when you change your style. The rules stand at the beginning of every conversation, also after a summary, so the services keep them
and read them again for a small part of the price. Every line that is written is checked against your style by aic itself.

## What it costs

- `/model` shows the price of every model, and `/status` what this conversation cost.
- At [2 dollars](settings/online.md#ask-at-this-many-dollars) aic stops and asks.
- Long conversations are summarised earlier than needed, as every step pays for reading all of it again. The services keep the beginning for a while, which makes that much cheaper.

## Newer models

The list is in `online-models.json`, beside the program. For a newer model, choose *Another model* and type its name; its price is then not known. Or put a file with the same name in `%APPDATA%\AIC`:
what is in there is added, and replaces ours.

## What was tested

Claude, OpenAI and Gemini were used with a real account, and your own server with LM Studio. The login with a ChatGPT plan is written after the documentation of December 2026 and tested against a pretend server.
[Tell us](https://github.com/zyntal-com/aic/issues) how it goes.
