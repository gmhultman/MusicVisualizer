# Contributing

Bug reports, ideas and pull requests are welcome. You're also free to fork the project and take it your own way; see [License](README.md#license).

## Bugs and ideas

[Open an issue](https://github.com/gmhultman/MusicVisualizer/issues). For a bug, include the app version (**Settings → About**), your Windows version, what you did and what happened. Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## Pull requests

For anything bigger than a small fix, please open an issue first, so you don't spend time on something that won't fit.

1. Fork the repo and create a branch from `main`.
2. Make your change, following the style of the code around it. [Project layout](docs/development.md#project-layout) shows where things are.
3. Run the app and the tests (you need Windows and the .NET 8 SDK):

   ```powershell
   dotnet run --project src/MusicVisualizer.App
   dotnet test MusicVisualizer.slnx
   ```

4. Open a pull request that says what changed and why. Include a screenshot if it changes how something looks.

**New visualizers** implement `IVisualizer` and are registered in `src/MusicVisualizer.App/Visuals/VisualizerCatalog.cs`. To render one to PNGs without running the app:

```powershell
dotnet run -c Release --project tools/Preview -- out/preview Highway
```

**New libraries** need a license that allows them to be shipped with an MIT app, and an entry in `THIRD-PARTY-NOTICES.txt`.

## License of contributions

By contributing, you agree that your contribution is released under the project's [MIT License](LICENSE), and that you have the right to submit it. You keep the copyright to your own work.
