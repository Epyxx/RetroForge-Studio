# Tools

Build tooling and helpers.

License: GPL-3.0-or-later (see [`/LICENSES`](../LICENSES)). Third-party tools keep their own licenses
and are fetched by setup scripts instead of being committed.

## setup-tools.ps1

```powershell
powershell -ExecutionPolicy Bypass -File tools/setup-tools.ps1 [-Force]
```

Downloads into ignored folders:

| Tool | Source | Target | Used for |
|---|---|---|---|
| cc65 snapshot (ca65/ld65) | sourceforge.net/projects/cc65 | `tools/cc65/` | assembling and linking the engine |
| Mesen 2.1.1 | github.com/SourMesen/Mesen2 | `tools/mesen/` | playtesting and headless engine tests |

The script prints the SHA-256 of every download and verifies it for pinned releases (Mesen 2).
The cc65 snapshot is rebuilt upstream from time to time, so its hash is only printed.
Alternatively, set `RETROFORGE_CC65` to an existing cc65 installation.

CI runs the same script and caches `tools/cc65` and `tools/mesen` (key: hash of this script).

### Mesen 2 notes

* **Portable mode:** the script writes a minimal `tools/mesen/settings.json`. With it, Mesen keeps
  all of its data in `tools/mesen` instead of `Documents/Mesen2`, so RetroForge never touches a
  personal Mesen setup. Without it, a fresh machine (such as a CI runner) shows Mesen's first-run
  setup wizard, which blocks even headless runs.
* Headless runs: `Mesen.exe --testrunner <rom> <script.lua>`. The script ends with `emu.stop(code)`.
  RetroForge adds `--noaudio --novideo --audio.enableAudio=false` because CI machines have no sound card.
* Settings can be overridden on the command line. RetroForge always passes
  `--snes.ramPowerOnState=Random` (catches uninitialized memory) and
  `--snes.port1.type=SnesController` (headless runs have no controller otherwise).
