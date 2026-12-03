# Editor

Desktop editor and tooling of RetroForge Studio, written in C# / .NET 10 with Avalonia 12.

License: GPL-3.0-or-later (see [`/LICENSES`](../LICENSES)).

## Projects

| Project | Purpose | Status |
|---|---|---|
| `RetroForge.App` | GUI (`RetroForgeStudio.exe`): map editor (tileset palette, two layers, pencil/rectangle/fill/eraser, walls/above, start position, undo/redo), project settings, live ROM header preview, problems list, Build / Run in Mesen 2 | Phase 1 |
| `RetroForge.Core` | project model (`.rfproj`, tilesets, maps), project templates, PNG codec, map editing tools and undo, process helpers | Phase 1 |
| `RetroForge.Compiler` | build pipeline (assets → ca65/ld65), graphics conversion (4bpp tiles, palette packing, flip deduplication, charsets), asset compiler, bank allocator, linker config, ROM header, checksum (incl. mirroring rule), vectors, debug symbols, Mesen 2 runner | Phase 1 |
| `RetroForge.Asm` | 65816 opcode database with ca65 cross-check; later linter, cycle estimator, disassembler | Phase 0 |
| `RetroForge.Cli` | command-line tool (`retroforge`): `new` (from a template), `build`, `run`, `info`, `check-opcodes` | Phase 1 |
| `RetroForge.Tests` | xUnit v3 tests, including the headless Mesen 2 walk-and-scroll test of the starter ROM | Phase 1 |

## Build and test

```powershell
dotnet build RetroForge.sln
dotnet test --project RetroForge.Tests/RetroForge.Tests.csproj
```

`tools/setup-tools.ps1` must have been run once (cc65 and Mesen 2). Tests that need
a missing tool are skipped.

### GUI smoke test

```powershell
RetroForge.App/bin/Debug/net10.0/RetroForgeStudio.exe --smoke-test ../templates/starter/Starter.rfproj screenshot.png
```

Opens the project, draws on the start map and checks undo/redo (nothing is saved), builds it,
saves a screenshot of the window and exits with 0 on success.
