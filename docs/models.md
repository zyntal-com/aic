# Models

`/model` opens a screen with everything about models: what is on your PC and whether it fits, what we advise, a search on Hugging Face,
which kinds work, and the downloads.

![The models on this PC, and whether they fit](images/models.png)

## What we measured

On a Radeon RX 9070 XT (16 GB), with 256k of context in 8 bits, December 2026:

| Model | Graphics memory | Programming tasks passed, of 4 | Facts found in 240,000 tokens |
|---|---|---|---|
| **MiniCPM5 15B IQ3_M** (advised) | 11.3 GB | without thinking 4 and 4, with thinking 3 | 3 of 3 |
| MiniCPM5 15B Q4_K_M | 12.5 GB | without thinking 2 | not tested |
| Gemma 4 12B QAT Q4_0 | 10.5 GB | without thinking 1, with thinking 3 (older version of aic) | 3 of 3 |
| Qwen 3.5 9B Q4_K_M | 10.1 GB | without thinking 1, with thinking 1 (older version of aic) | not tested |

**These are only a few runs, and the results differ from run to run.** Take them as a first impression and not as a ranking.

Reading becomes slower as the context fills: 240,000 tokens at once take about five minutes. That is one reason why aic compresses long
conversations by itself.

Try it on your own PC:

```powershell
aic --bench                       # all your models: four small programming tasks at once, judged by running the result
aic --bench minicpm5,gemma        # only these
aic --needle 240000 --model gemma # does it still find a detail in a very full context?
```

## Which models work

A model has to be a `.gguf` file in one piece, of a kind that the engine knows, and it has to know how to use tools.

| | |
|---|---|
| ★ | aic speaks its language: MiniCPM5, Qwen 3 and 3.5, Gemma 4 |
| ✓ | should work, not tested: Devstral, Llama, gpt-oss, GLM, Nemotron, Granite and others |
| ? | cannot use tools, so it can talk but not program |
| ✗ | does not work: another kind of model, or one that the engine does not know |

The search hides the last two, unless you want to see everything. Models that make pictures, understand speech or only compare texts do not work.

## Which size

The model and its context both have to fit. aic reads the beginning of a model on the internet, so it can say what it needs before you download it.

- **Q4** is a good balance. Q2 and Q3 are smaller and make more mistakes, Q5 to Q8 are larger and a little more precise.
- **All tasks share one context.** One task may use all of it.
- **Too large?** Choose a smaller context in `/settings`. The memory for it is reserved at the start.
- **More than 16 GB?** Raise "Memory limit in GB" and try a larger model. We could not test that.

Some models ask for an account on Hugging Face. Accept their terms there, make a token, and put it in the environment variable `HF_TOKEN`.
