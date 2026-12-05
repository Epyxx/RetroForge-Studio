# RetroForge Studio

[![CI](https://github.com/Epyxx/RetroForge-Studio/actions/workflows/ci.yml/badge.svg)](https://github.com/Epyxx/RetroForge-Studio/actions/workflows/ci.yml)

**A game creation studio for the Super NES – in the spirit of RPG Maker 2000, built for real hardware.**

RetroForge Studio lets you build complete Super NES games with a graphical editor: draw maps,
place events, fill the database, compose music, and press *Build*. The result is a ROM that runs
in emulators, on flash carts and on real cartridges. Developers who want more control can drop
down to 65816 assembly at any time.

> **Status:** Phase 4 (database, menus, saving) complete, Phase 5 (battles) in progress – the
> editor has a map editor (tileset palette, two layers, drawing tools, walls and "above" flags,
> start position, several maps, undo/redo), an RPG-Maker-style event editor (pages with
> conditions, graphics, triggers and movement; messages with a live preview, choices, switches
> and variables, branches, loops, teleports, move routes, music and sound effects, party,
> items, gold, EXP, levels, HP/MP, equipment, names, menu access, shops, inns, saving, game
> over and the return to the title; messages can show variables, actor names and gold), an
> audio editor (WAV instruments with an encoder report and envelope curve, MML songs and sound
> effects with live errors and preview, MIDI import, WAV/SPC export, ARAM map) and a database
> (actors with level and parameter curves, initial equipment and the skills they learn, skills,
> items, states, enemies with their actions and rewards, troops placed on the battle screen, the
> start party and the terms). The map panel shows the estimated CPU time per frame and a sprites-per-line heatmap.
> *Build* turns the project into a ROM; the starter template is a short complete game, "The Lost
> Crystal" (title picture, four maps, a companion who joins, a village shop and inn, chests,
> save points, its own music and sound effects), that a headless Mesen 2 test plays through at
> 60 fps from the title screen to saving, a reset and continuing. In
> the game, X opens the main menu: items (medicine on one member or the whole party), equipment
> with a parameter preview and a status page; shops sell and buy items, inns let the party
> rest, and the game saves to battery-backed SRAM (1-8 files, each kept in two copies, so a
> save survives a power loss at any byte). The game starts at a title screen (picture and music
> from the game settings) with New game and Continue; game over, Quit and the soft reset lead
> back to it. The game settings choose the main menu's commands and their order, where the
> title's window is and the player's speed; messages and choices open at the top, in the middle
> or at the bottom, and characters walk at six speeds (1/4 to 8 pixels per frame) with a
> frequency for random movement. For battles, the rules are written down as a C# model that
> replays the engine's random numbers, and the battle screen is in place (background picture and
> music from the game settings, the troop's enemies, status and message windows, target cursor,
> damage numbers, enemies flashing and dissolving); the battle flow itself comes next.

## Getting started (developers)

Requirements: Windows (macOS/Linux support follows), [.NET 10 SDK](https://dotnet.microsoft.com/).

```powershell
# 1. Fetch cc65 (ca65/ld65) and Mesen 2 into tools/ (not committed)
powershell -ExecutionPolicy Bypass -File tools/setup-tools.ps1

# 2. Build and test everything (includes a headless Mesen 2 run of the engine)
cd editor
dotnet test --project RetroForge.Tests/RetroForge.Tests.csproj

# 3. Start the editor (File > New Project creates a project from the starter template)
dotnet run --project RetroForge.App

# or use the command line
dotnet run --project RetroForge.Cli -- build ../templates/starter/Starter.rfproj
dotnet run --project RetroForge.Cli -- run ../templates/starter/Starter.rfproj
```

## Goals

- **No assembly required.** Maps, events, database, menus, battles, text and music are all edited visually.
- **Glass box for developers.** Open, documented engine, ASM hooks with a defined ABI, and export to a plain ca65 project.
- **Hardware truth in the editor.** Live budgets and explanations for colors per tile, VRAM,
  sprites per scanline, DMA, ROM banks, audio RAM and CPU time.
- **Real hardware first.** A rule catalog, a validator and automated QA runs catch problems that emulators forgive.
- **Physical releases.** Every project targets a producible cartridge configuration.
  The studio exports chip-sized ROM images and a cartridge sheet for manufacturing.
- **Profiles.** Standard LoROM/HiROM, ExHiROM and SA-1 accelerated builds, all from the same project data.

## Planned feature overview

| Area | Highlights |
|---|---|
| Maps | 16×16 metatiles, two layers, autotiles, layer profiles (standard / panorama), sprite-per-line heatmap, safe-area overlay |
| Events | RPG Maker style command lists, pages and conditions, move routes, screen effects (fades, tint, mosaic, iris), custom ASM calls |
| Database | actors, classes, skills, items, enemies, troops, states, animations, common events |
| Text | variable-width font, dictionary compression, multiple languages |
| Audio | own SPC700 sound driver, WAV→BRR encoder, instruments, MIDI/MML import, clipping and mono checks |
| Build & test | one-click build, "test from here", Mesen 2 / bsnes / FXPak integration, debug and release builds |
| QA | hardware validator, reachability analysis, automated boot/stress/soak runs |
| Developer tools | opcode database, ASM linter (M/X width tracking, I/O rules), cycle estimator, disassembler view |

## Technology

- **Editor:** C# / .NET with Avalonia (Windows, macOS, Linux)
- **Engine:** hand-written 65816 assembly (ca65/ld65), own SPC700 sound driver
- **Playtest:** Mesen 2 and bsnes as external processes, FXPak Pro for hardware tests

## Repository layout

```
editor/      desktop editor (C#/Avalonia)                    GPL-3.0-or-later
engine/      65816 runtime engine + SPC700 sound driver      Zlib
tools/       build tooling and helpers                       GPL-3.0-or-later
templates/   starter projects and original assets            CC0-1.0
LICENSES/    full license texts
```

## Licensing

RetroForge Studio uses a split license model so that **games made with it belong entirely to their authors**:

| Part | License | What it means for you |
|---|---|---|
| Editor & tools | [GPL-3.0-or-later](LICENSES/GPL-3.0-or-later.txt) | The studio itself and its forks stay open source. |
| Engine runtime (`engine/`) | [Zlib](LICENSES/Zlib.txt) | This code is compiled into your ROM. You may sell your game, release it on cartridges and keep it closed source. No notice is required inside the ROM. |
| Templates & starter assets (`templates/`) | [CC0-1.0](LICENSES/CC0-1.0.txt) | Use them in any game, commercial or not, without credits. |

The GPL of the editor does **not** extend to your projects or ROMs. The only code that ends up in
a game is the Zlib-licensed engine. Per-path licensing is declared in [`REUSE.toml`](REUSE.toml).

## Contributing

Contribution guidelines will be published before the first public beta. Until then, issues and
discussions are welcome, but pull requests will not be merged yet.

## Disclaimer

RetroForge Studio is an independent project and is not affiliated with, endorsed or sponsored by
Nintendo. "Super Nintendo Entertainment System", "Super NES" and "SNES" are trademarks of Nintendo.
RetroForge Studio does not contain or distribute any Nintendo code, assets or confidential documents.
