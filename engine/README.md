# Engine

The 65816 runtime engine and the SPC700 sound driver. This code is assembled with ca65/ld65 and
linked into every game built with RetroForge Studio.

License: **Zlib** (see [`LICENSE`](LICENSE)). Games may be sold, released on cartridges and kept
closed source; no notice is required inside the ROM.

## Layout

| Folder | Purpose | Status |
|---|---|---|
| `include/` | hardware register names, width macros, core API declarations, asset descriptor layout (`assets.inc`) | Phase 1 |
| `core/` | hardware core, always on the S-CPU: vectors, boot, NMI/IRQ, DMA queue (incl. tilemap column uploads), WRAM copy, input, crash handler, ROM header defaults, debug font | Phase 1 |
| `logic/` | CPU-neutral game logic: map loading and streaming (`map.s`), player movement and collision (`player.s`), game screen and HUD (`main.s`); later event VM, text, menus, battle | Phase 1 |
| `profiles/std/` | standard profiles: `lorom.cfg.template` (LoROM + FastROM, banks filled in per build); HiROM/ExHiROM later | Phase 1 |
| `profiles/sa1/` | SA-1 profile: SA-1 init, I-RAM command window, accelerator routines | Phase 8 |
| `spc/` | own SPC700 sound driver (`driver.s`, registers `spc.inc`), assembled by the editor's SPC700 assembler; the command protocol is shared with the S-CPU in `include/apu_protocol.inc` | Phase 3 |

The editor's build pipeline compiles the project's assets into an `assets.s` module (graphics,
map layers, collision, descriptors `AssetMapInfo`, `AssetTilesetInfo`, `AssetPlayerInfo`),
assembles the sound driver in `spc/` with its own SPC700 assembler, assembles everything
together with every `.s` file in `core/` and `logic/`, links with a linker config
generated from the profile template, then pads the image and writes header and checksum.
