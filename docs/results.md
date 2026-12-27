# Test results

What aic really did, on a real graphics card, with real work. Failures are here too.

Everything on this page: Radeon RX 9070 XT (16 GB), Windows 11, Vulkan, context in 8 bits, thinking off unless it says otherwise. December 2026,
with the version that becomes 0.2.0.

> [!NOTE]
> These are single runs, by the makers of aic, and a model does not do the same thing twice. Take them as a first impression and not as a
> ranking. [Try it on your own card](#try-it-yourself), and [tell us](https://github.com/zyntal-com/aic/issues) what you get.

## Work in real projects

With MiniCPM5 15B IQ3_M and 256k of context. We compared every answer with the code itself.

| What we asked | Time | Result |
|---|---|---|
| **Three tasks at once** in a small shop: a search method in C#, dark mode in CSS, a search field in HTML and JavaScript | 2:25 | ✓ All three work. The CSS has one rule too many, which never does anything, and two test files were left behind |
| **Find a method in a large project** (zwave-js, 1,165 code files): where is a node pinged, and where does the driver call it? | 0:10 | ✓ The right method and both places, with the right lines. It missed one of three calls elsewhere, which it mentioned as an extra |
| **Explain a class in that project**, and which classes for switches inherit from it | 0:24 | ✓ All four, with the right files. Also a list of the other classes, which was right as well |
| **`/compact`**, and then ask what the work was about | 0:02 | ✓ From 8,300 to 2,200 tokens, and it still knew all three requests and the name of the new method |

### What went wrong first

The first runs showed mistakes that were repaired in the same version:

- Asked to "only look", the coordinator still started four workers, and one wanted to write a report into the project. After more than 2½ minutes we
  stopped it. Now aic itself refuses such tasks, and the same question took 24 seconds.
- Workers wrote commands for Linux, such as `head` and `&&`, and you had to approve them although they cannot work. Now they are sent back with
  the right way for PowerShell.
