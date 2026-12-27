# Installing

## Install

```powershell
irm https://raw.githubusercontent.com/zyntal-com/aic/main/install.ps1 | iex
```

This downloads the newest release from GitHub, compares it with its checksum, unpacks it and puts `aic` on your PATH. It is for your
Windows account only, so it needs no administrator rights. .NET is included.

You would rather look first? Download [install.ps1](https://github.com/zyntal-com/aic/blob/main/install.ps1), read it, and run it. It has some options:

```powershell
.\install.ps1 -Version 0.1.0        # another version
.\install.ps1 -Folder D:\Tools\aic  # another place
```

aic is **not code-signed yet**, so Windows may warn. Every release has `SHA256SUMS`, and GitHub signs where the files come from:
`gh attestation verify aic-win-x64.zip --repo zyntal-com/aic`.

## The first start

Open a **new** terminal, go to the folder of a project, and type `aic`. The agents work in that folder, and cannot read or change files
outside of it (commands that you allow can).

There is no model yet, so aic shows the ones we advise. Press Enter on one. The first is about 7.5 GB. Closing aic pauses the download, and
it goes on the next time.

You have models in LM Studio? They are found by themselves. Other folders can be added in `/settings`, tab Model.

## Update

aic looks once a day whether there is a new version, and tells you. Then:

```powershell
aic --update      # or /update in aic itself
```

The new version is checked and tried before it takes over, and is used from the next start. In `/settings`, tab Tools, updates can go by
themselves (`auto`) or not be looked for at all (`off`).

## Remove

Through *Installed apps* in the settings of Windows, or:

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\aic\current\uninstall.ps1"
```

It asks whether your models, your conversations and your settings have to go too, and says how large they are. Without questions: `-All` removes
everything, and `-Keep` keeps your own things. Files in your projects, and folders that you chose yourself, are never removed.

## Where everything is

| Where | What |
|---|---|
| `%LOCALAPPDATA%\Programs\aic` | the program: `versions\...`, and `current`, a link to the one in use |
| `%APPDATA%\AIC` | your settings (`options.json`), memory (`data`), logs, and your own versions of texts |
| `%LOCALAPPDATA%\AIC\models` | the models that you downloaded |
| `%LOCALAPPDATA%\AIC\conversations` | conversations and what you typed, per project folder |
| `.aicoding` in a project | what belongs to that project: its memory, style and plans |

Other folders can be chosen in `/settings`: tab Model, "Downloads go to", and tab Memory, "Kept in". Version 0.1.0 kept models and conversations in
`%TEMP%\AIC`; they are moved by themselves.

## When something does not work

- **"The Vulkan engine is missing"**: run the installer again.
- **It is very slow**: the model does not fit on the graphics card. `/status` shows what it needs. Close other AI programs and games, or
  choose a smaller context in `/settings`, tab Model.
- **It says that it uses the processor**: no graphics card with Vulkan was found. Install the newest driver from AMD.
- **Anything else**: look in `%APPDATA%\AIC\logs\engine.log`, and [tell us](https://github.com/zyntal-com/aic/issues).
