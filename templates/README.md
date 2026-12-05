# Templates

Starter projects and original assets (graphics, music, samples, fonts) for new games.

License: **CC0-1.0** (see [`LICENSE`](LICENSE)). Everything in this folder can be used in any game,
commercial or not, without credits.

Only original, self-made content is accepted here. No third-party or ripped assets.

## Starter (`starter/`)

The template behind *File > New Project*: a 128×128 meadow map with paths, trees, water, a
house and fences, a 17-metatile tileset (`assets/graphics/starter_tiles.png`, 16×16 metatiles)
a hero charset (`assets/graphics/hero.png`, 48×128: three 16×32 frames per direction, rows
down, left, right, up), more charsets for events (`villager.png`, `elder.png`, `miner.png`,
`merchant.png`, `innkeeper.png`; objects that use one picture for all frames: `chest.png` with
the open chest in the "up" row, `gate.png`, `cave.png`, `savepoint.png`), the title picture
(`assets/graphics/title.png`, 256×224), the message font (`assets/fonts/font.png`, 128×144:
16×12 cells of 8×12 pixels for the codes $20-$7F and $A0-$FF, white glyphs up to 7 pixels wide;
the build adds the shadow) and the window skin (`assets/system/window.png`, 32×24: 3×3 frame
tiles, "next" arrow and cursor; three colors: text/border, shadow, background). Build it from
the command line with

```powershell
dotnet run --project editor/RetroForge.Cli -- build templates/starter/Starter.rfproj
```

### The game: "The Lost Crystal"

The starter is a short, complete game that shows the event system, the database, the menus
and saving; every part can be opened and changed in the editor. It starts at the title screen
(*New Game* / *Continue*, music "meadow"; the Game tab can skip it for testing) and saves in
8 KB of battery-backed SRAM (3 files).

* **Meadow** (`map001`): Mia (north-east of the start) points the way and, once you carry
  Bram's key (switch 2), joins the party (*Change party*, switch 4 hides her); Tom walks a
  route; a locked gate (page 2 opens when switch 2 is on) guards the cave entrance north of the
  path; the door of the small house south of the path leads to Bram, the wide house east of it
  is the village inn; a save crystal next to the start opens the save screen.
* **Bram's house** (`map002`): Bram asks for help with a choice (yes: switch 2 and the *Cave
  Key*); his chest gives 50 G and a Potion once (self switch A shows it open). When you bring the
  crystal back (switch 3) he takes it and the key and gives 200 G and a Hi-Potion, once.
* **Cave** (`map003`): falling rocks hurt the party once (*Change HP*); the crystal chest gives
  the *Ancient Crystal* and sets switch 3; a chest beyond the water holds a Broadsword; a miner
  walks a route; an invisible parallel event counts water drips (variable 1).
* **Village inn** (`map004`): the merchant's shop (potions, an ether, a picnic basket and
  equipment), the innkeeper (*Inn*, 20 G a night), a save crystal and a traveler with a hint.

The **database** (*Database* tab) has two actors, Aren (the hero) and Mia, and 16 items:
medicine (Potion, Hi-Potion, Ether, Picnic Basket for the whole party), weapons, a shield, a
helmet, armor, a ring and the two key items. A new game starts with Aren and 100 G.

Switches and variables have names (*Edit > Switches and variables*). The headless test
`Starter_game_plays_through_in_mesen` plays it in Mesen 2 from the title screen to the end:
shopping, the main menu, the inn, saving at the inn's crystal, a console reset and continuing;
it compares the game state at every stage with the C# reference and checks which song plays
on each map.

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

Songs (`data/songs`), each map plays its own (*Map > Edit…*): **meadow** (the title screen and
the meadow: G major, 108 BPM, 16 bars: flute melody, harp arpeggios, bass, string pad, drums),
**house** (Bram's house and the inn: F major waltz, 88 BPM) and **cave** (A minor, 62 BPM,
sparse bell notes with a long echo). The echo memory is 6 steps (96 ms, 12 KB).

Sound effects (`data/sfx`): **cursor**, **confirm** and **cancel** are the system sounds of
choices and menus (*Sound settings* in the Audio tab); **door** plays at the doors, the cave
entrance and the exits; **chest** plays when a chest opens.
