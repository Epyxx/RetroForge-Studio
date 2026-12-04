# Templates

Starter projects and original assets (graphics, music, samples, fonts) for new games.

License: **CC0-1.0** (see [`LICENSE`](LICENSE)). Everything in this folder can be used in any game,
commercial or not, without credits.

Only original, self-made content is accepted here. No third-party or ripped assets.

## Starter (`starter/`)

The template behind *File > New Project*: a 128×128 meadow map with paths, trees, water, a
house and fences, a 17-metatile tileset (`assets/graphics/starter_tiles.png`, 16×16 metatiles)
a hero charset (`assets/graphics/hero.png`, 48×128: three 16×32 frames per direction, rows
down, left, right, up), more charsets for events (`villager.png`, `elder.png`, `miner.png`;
objects that use one picture for all frames: `chest.png` with the open chest in the "up" row,
`gate.png`, `cave.png`), the message font (`assets/fonts/font.png`, 128×144: 16×12 cells of 8×12
pixels for the codes $20-$7F and $A0-$FF, white glyphs up to 7 pixels wide; the build adds the
shadow) and the window skin (`assets/system/window.png`, 32×24: 3×3 frame tiles, "next" arrow
and cursor; three colors: text/border, shadow, background). Build it from the command line with

```powershell
dotnet run --project editor/RetroForge.Cli -- build templates/starter/Starter.rfproj
```

### Sample adventure

The starter contains a short adventure that shows the event system; every part can be opened
and changed in the editor (Events mode):

* **Meadow** (`map001`): Mia (north-east of the start) points the way; Tom walks a route; a
  locked gate (page 2 opens when switch 2 is on) guards the cave entrance north of the path;
  the door of the small house south of the path teleports inside.
* **Bram's house** (`map002`): Bram asks for help with a choice (yes: switch 2, the cave key);
  a chest gives 10 coins once (variable 1, self switch A shows it open).
* **Cave** (`map003`): the crystal chest sets switch 3, which changes what Mia and Bram say;
  a miner walks a route; an invisible parallel event counts water drips (variable 2).

Switches and variables have names (*Edit > Switches and variables*). The headless test
`Starter_adventure_plays_through_in_mesen` plays it from start to end in Mesen 2, including
which song plays on each map and which sound effects start.

### Sound

Everything was synthesized for this template (`assets/audio/*.wav`, 16-bit mono with root
note and loop in the `smpl` chunk; 11 KB of BRR in ARAM):

| Instrument | Sample | Envelope |
|---|---|---|
| 0 Flute | soft tone with breath noise in the attack, root A5 | gentle attack, slow fade |
| 1 Strings | two saw waves 13 cents apart (the chorus beat repeats with the loop), root A4 | slow attack, held |
| 2 Harp | bright pluck that settles into a softer loop, root A4 | plucked: decays while held |
| 3 Bass | round tone with a short bite, root A2 | plucked |
| 4 Bell | inharmonic partials that die away into a pure tone, root A5 | long ring |
| 5 Kick, 6 Snare, 7 Hat | one-shot drums (root C4 = recorded pitch) | – |

Songs (`data/songs`), each map plays its own (*Map > Edit…*): **meadow** (G major, 108 BPM,
16 bars: flute melody, harp arpeggios, bass, string pad, drums), **house** (Bram's house:
F major waltz, 88 BPM) and **cave** (A minor, 62 BPM, sparse bell notes with a long echo).
The echo memory is 6 steps (96 ms, 12 KB).

Sound effects (`data/sfx`): **cursor**, **confirm** and **cancel** are the system sounds of
choices (*Sound settings* in the Audio tab); **door** plays at the house door, the cave
entrance and both exits; **chest** plays when a chest opens.
