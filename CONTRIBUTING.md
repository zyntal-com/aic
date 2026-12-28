# Contributing

Thank you! aic is young, so every report helps. Above all: does it work on **your graphics card**?

- **Something goes wrong or is missing?** [Open an issue](https://github.com/zyntal-com/aic/issues).
- **A change of your own?** For something large, open an issue first.

```powershell
.\setup.ps1 -NoModel
dotnet test tests
dotnet run -c Release -- --demo     # the screen, without a model
.\build\install-dev.ps1             # put this code in the place of your installed aic, as a developer release
.\build\install-dev.ps1 -Back       # and go back to the newest release
```

- Read [how it works](docs/architecture.md) first.
- Keep it small and simple. No new packages: aic uses Windows directly.
- Something that a model must do is checked by the program, and not only asked for.
- Add a test for what you change, and a line in `CHANGELOG.md`.

By contributing you agree that your work is published under the [MIT license](LICENSE).

## Getting it into main

Nobody pushes to `main` directly. Make a branch and open a pull request: it can be merged when the tests have passed.
