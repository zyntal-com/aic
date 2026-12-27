# Test results

What aic really did, on a real graphics card, with real work. Failures are here too.

Everything on this page: Radeon RX 9070 XT (16 GB), Windows 11, Vulkan, context in 8 bits, thinking off unless it says otherwise. December 2026,
with aic 0.2.0 while it was being finished.

> [!NOTE]
> These are single runs, by the makers of aic, and a model does not do the same thing twice. Take them as a first impression and not as a
> ranking. [Try it on your own card](#try-it-yourself), and [tell us](https://github.com/zyntal-com/aic/issues) what you get.

## Which model should I take?

| Your graphics card | Take | Why |
|---|---|---|
| **12 GB or more** | **MiniCPM5 15B IQ3_M** | The best and the fastest in our tests. 11.3 GB with 256k of context |
| **16 GB**, and you want to try another one | Gemma 4 12B QAT Q4_0, with thinking on | Did well with thinking in an older version of aic. 10.5 GB |
| **10 GB** | MiniCPM5 15B IQ3_M with 32k of context | 8.0 GB, at full speed. Good for small tasks, one at a time |
| **8 GB** | MiniCPM5 15B IQ3_M with its experts in [normal memory](#part-of-the-model-in-normal-memory) | 5.2 GB with 256k of context, but it writes about six times slower. We measured this on a larger card |

`/model`, tab *Recommended*, downloads them for you.

In `aic --bench`, four small programming tasks at once and judged by running the result, MiniCPM5 15B IQ3_M passed 3 of 4 with this version, in 4:35 and with 151
tokens per second in total. The new class in C# was too much for it: it was not ready after 80 steps. In two earlier runs it passed all four.

> [!NOTE]
> **A comparison of more models with this version comes later.** Until then there are the [earlier measurements](models.md#what-we-measured).

## Work in real projects

With MiniCPM5 15B IQ3_M and 256k of context. We compared every answer with the code itself.

| What we asked | Time | Result |
|---|---|---|
| **Three tasks at once** in a small shop: a search method in C#, dark mode in CSS, a search field in HTML and JavaScript | 2:25 | ✓ All three work. The CSS has one rule too many, which never does anything, and two test files were left behind |
| **Find a method in a large project** (zwave-js, 1,165 code files): where is a node pinged, and where does the driver call it? | 0:10 | ✓ The right method and both places, with the right lines. It missed one of three calls elsewhere, which it mentioned as an extra |
| **Explain a class in that project**, and which classes for switches inherit from it | 0:24 | ✓ All four, with the right files. Also a list of the other classes, which was right as well |
| **`/compact`**, and then ask what the work was about | 0:02 | ✓ From 8,300 to 2,200 tokens, and it still knew all three requests and the name of the new method |
| **A file larger than the memory**: a class of 4,634 lines, with only 32k of context | 1:04 | ✓ It read in parts and made notes in between. Every method that it named exists. We did not check every description |

### What went wrong first

The first runs showed mistakes that were repaired in the same version:

- Asked to "only look", the coordinator still started four workers, and one wanted to write a report into the project. After more than 2½ minutes we
  stopped it. Now aic itself refuses such tasks, and the same question took 24 seconds.
- Workers wrote commands for Linux, such as `head` and `&&`, and you had to approve them although they cannot work. Now they are sent back with
  the right way for PowerShell.
- With only 32k of context, three workers at the same time all failed. Now fewer work at once and read smaller parts. Three files of 4,600 lines and more in
  one request are still too much for 32k: after 8 minutes the first one was going round in circles, and we stopped it.
- A drawing mistake in the meter of the context stopped a task that was working well.

## Part of the model in normal memory

What [*Part in normal memory*](settings/model.md#part-in-normal-memory) costs, with 256k of context. Reading and writing is in tokens per second, for one
conversation with 6,000 tokens in it. The PC has DDR5 memory; with slower memory it costs more.

| Model | In normal memory | Graphics memory | Reads | Writes |
|---|---|---|---|---|
| **MiniCPM5 15B IQ3_M** (made of experts) | 0% | 11.3 GB | 4,223 | 179 |
| | 10% | 10.6 GB | 4,147 | 114 |
| | 25% | 9.6 GB | 3,424 | 69 |
| | 50% | 8.2 GB | 2,948 | 45 |
| | 100% | 5.2 GB | 2,116 | 28 |
| **Qwen 3.5 9B Q4_K_M** | 0% | 10.1 GB | 3,087 | 92 |
| | 25% | 8.1 GB | 2,170 | 28 |

It found all three facts in the text every time with MiniCPM5. When a model already fits, there is no reason to use this. For a smaller card, a smaller
context comes first, as that costs no speed: MiniCPM5 with 32k takes 8.0 GB.

## Try it yourself

```powershell
aic --bench                 # your models, with four small programming tasks at once
aic --needle 240000         # does it still find a detail in a very full context?
```

The [comparison of the models](models.md#what-we-measured) was made this way.
