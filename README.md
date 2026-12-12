# Junimo Orchestra

17 instrument blocks for Stardew Valley that play every General MIDI instrument. Walk past a block and it plays;
right-click it to tune it in a strawberry-milk panel. Three kinds of Junimo can play them too. New in 1.0.2: the
[Conductor Stand](#the-conductor-stand-a-song-without-knowing-any-music-theory) lays a MIDI file out as blocks for you.

**[中文说明](README.zh.md)** · **[Download](https://github.com/link1412/JunimoStudio/releases)** · **[Nexus Mods](https://www.nexusmods.com/stardewvalley/mods/53635)**

![A row of all 17 blocks on the beach](JunimoOrchestra/docs/screenshots/blocks.png)

## Install

1. Install [SMAPI](https://smapi.io/) 4.0 or later (Stardew Valley 1.6).
2. Unzip the release into your game's `Mods` folder. You get two folders: `JunimoOrchestra`, the mod, and
   `[JO] Custom`, for your own SoundFonts and pictures (an update never touches it).
3. Start the game. You know the recipes right away: the 17 blocks (5 wood and 5 fiber make 100), the Junimo Track
   and the Conductor Stand.

**Example save:** [JunimoOrchestra-showcase-save.zip](https://github.com/link1412/JunimoStudio/releases/download/v1.0.0/JunimoOrchestra-showcase-save.zip)
is a farm with four rows of tunes below the house: *Für Elise* (two ways), Debussy's *First Arabesque* and Mozart's
*Eine kleine Nachtmusik*. Unzip it into your saves folder (`%AppData%\StardewValley\Saves` on Windows,
`~/.config/StardewValley/Saves` on macOS and Linux), load Maestro's farm and run along each path from left to right at 100% speed.

## Playing

| Action | What it does |
|---|---|
| Walk next to a block | Plays it (standing still doesn't repeat it) |
| Hover a block | Shows its instrument and notes, and the tiles that set it off |
| Hold left Alt (Option on a Mac) | Tags every block on screen with its notes |
| Right-click a block | Opens the tuner; Space plays the block |
| `[` / `]` / `\` | Walk slower / faster / back to 100% (25–200%; with Shift, 5% at a time) |

A row of blocks is a tune in time with your steps. Running at 100% takes 0.2 s a tile, so a tile is a sixteenth note
at 75 BPM or an eighth at 150; slow down for a ballad, and the tag over your head shows what a tile takes. A block can
also hold a whole bar at its own tempo: put the next block where the next bar starts.

Blocks keep their tune when you pick them up, and blocks with different setups don't stack. **Copy / Paste** in the
tuner copies a block's whole setup, also to the clipboard so you can send it to a friend.

## The tuner

| Sound | Notes |
|---|---|
| ![Sound tab](JunimoOrchestra/docs/screenshots/en-sound.png) | ![Notes tab](JunimoOrchestra/docs/screenshots/en-notes.png) |
| **Effects** | **Global** |
| ![Effects tab](JunimoOrchestra/docs/screenshots/en-effects.png) | ![Global tab](JunimoOrchestra/docs/screenshots/en-global.png) |

- **Sound**: 16 General MIDI families and a drum kit, 8 instruments each, and their variations. The built-in
  SoundFont (GeneralUser GS) has all 128 GM instruments, 133 variations and 13 drum kits. The dice picks one at random.
- **Notes**: the simple page picks each note's octave and name, and its length and delay the way a score writes them,
  so you can go along a score one block at a time. The full piano roll (switch it on in Global) has all 128 pitches,
  velocity and exact MIDI ticks, up to 64 notes per block.
- **Effects**: reverb, chorus, vibrato and pan; who sets the block off (you, villagers, animals) and from how far
  (up to 8 tiles in a straight line).
- **Global**: this save's tempo, reach, reverb space and key, which every block follows until you give it its own;
  your volume, display options and SoundFont.

<details>
<summary>Mouse and keys on the Notes pages</summary>

Simple page:

| Action | What it does |
|---|---|
| Click a note chip | Picks that note (and plays it) |
| Click an octave / a name | Moves the picked note there (C-1 to G9) |
| Click a length | Whole to sixteenth; the dot makes it half as long again |
| Click a delay | How long after the step it sounds (0: right away) |
| + / Bin | Adds a note at the same time (a chord) / removes the picked one |

Full page:

| Action | What it does |
|---|---|
| Click a key | Moves the selected note to that pitch (adds one if none is selected) |
| Right-click a key | Adds a note at the same time, or removes it if it's there |
| Click an empty spot | Adds a note there |
| Drag a note / its top edge | Changes its delay and pitch / its length (snaps to other notes and every 120 ticks) |
| Right-click a note (or Delete) | Deletes it |
| ← → / ↑ ↓ | Moves the selected note a semitone / an octave |
| Hold Shift | ± and dragging move by 1 tick |
| Click a number | Type a value, Enter to confirm |

</details>

## The Conductor Stand: a song without knowing any music theory

![A Conductor Stand, its Junimo Track and the blocks it laid, mid-run](JunimoOrchestra/docs/screenshots/conductor.png)

1. Craft **Junimo Track** (5 wood + 5 fiber makes 100 tiles) and a **Conductor Stand** (20 wood + 20 fiber).
2. Lay a track one tile wide, any shape with bends but no forks, and put the stand at one end.
3. Right-click the stand: pick a MIDI file, switch parts on or off (▶ plays a part on its own), **Preview** where the blocks go, then **Build**.
4. Run along the track from the stand's end. On the track you run at the song's own speed.

![Running along the track: each block hops as it plays](JunimoOrchestra/docs/screenshots/conductor-run.gif)

![The Conductor Stand's panel](JunimoOrchestra/docs/screenshots/en-conductor.png)

- Four public-domain songs come with it. Put your own `.mid` files in `[JO] Custom/midi/` (updates leave it alone) or `JunimoOrchestra/midi/`.
- Before you lay any track, the panel says how many tiles the song takes. On a shorter track you run slower (down to 50%), and past that only the start fits.
- The track is a mossy path with flowers and Junimo prints. Tick **Hide track** on the panel and it isn't drawn but still works; it shows faintly while you hold a track tile, a pickaxe or an axe, so you can change the route.
- **Blocks** on the panel: **Fine** (the default) aims for one note a block, with a chord standing in a column out from the track (up to 4 tiles) so it hops all at once; notes share a block only where there's no room. **Mid** is about a beat a block and **Big** a bar a block. Build again after changing it.
- **Speed** belongs to the stand and its track: set it with − + on the panel, or with `[` `]` while on the track, and the whole song follows. **Reset speed** (or `\`) goes back to the track's own speed. Off the track you walk as usual.
- A laid block answers to its own track tile only (hover it to see which), so stretches of track can lie close without setting off each other's blocks. Three tiles between them gives chords the most room.
- On **Build**, Junimos in hard hats pop up along the track and put the blocks up in a few seconds. The blocks look like the game's own Flute Block (Drum Block for drum parts) and sound as their part's instrument.
- What it lays are instrument blocks: right-click to change them. Knock one loose and place it again and it plays like any other, when you step next to it. Building costs no materials; **Clear** takes away only that stand's blocks and gives nothing back.
- Knock the stand down and its blocks go with it. It remembers its song: set it down again and press **Build**.
- You do the steering: turning a corner can shift the beat by a tenth of a second or two.

## Junimos

Restore the Community Center and the Junimos leave you three recipes (free, 100 at a time):

- **Classical Junimo**: in concert dress, with a grand instrument (harp, grand piano, double bass, timpani…)
- **Junimo Musician**: really bows, plucks and drums
- **Band Junimo**: the Junimo from the hut, with its family's instrument (keyboard, keytar, electric guitar, mic,
  drum kit…)

They play like any block and take up whatever instrument you tune them to.

## Your own SoundFonts and pictures

They go in `Mods/[JO] Custom` (its `README.txt` has the details):

- **`soundfonts/`**: put `.sf2` files here and pick one with ‹ › in the Global tab. Instrument names, variations and
  drum kits follow the SoundFont. One that can't be loaded leaves the built-in one playing, with a message saying
  why. Each player picks their own.
- **`textures/`**: a PNG with the same name and size as one in `JunimoOrchestra/assets/textures/` replaces it: the
  blocks, the Junimos, the item icons, the panel, the note particles. Content Patcher can edit them too, as
  `Mods/link1412.JunimoOrchestra/Blocks`, `Items`, `Classical`, `Band`, `Orchestra`, `UI`, `Fx`, `Track` and
  `Conductor`.
- **Sharing**: copy the folder and give the copy a name and UniqueID of its own. Any number of these can be installed
  side by side.

## Your own VST® 3 instruments (macOS and Windows, beta)

<img src="JunimoOrchestra/docs/vst-compatible.png" alt="VST Compatible" width="130" align="right">

In the 1.1.0 beta, the piano blocks (pianos, electric pianos, harpsichord, clavinet) and the drum kit blocks can play VST3
instruments installed on your computer instead of the SoundFont: one instrument for all the piano blocks, one for all the
drum kits.

1. From the same [release](https://github.com/link1412/JunimoStudio/releases) as the mod, also download
   `JunimoOrchestra-VST3-macOS` or `JunimoOrchestra-VST3-Windows` and unzip it into `Mods`. You get a folder called
   `[JO] VST3`, next to `JunimoOrchestra`.
2. Right-click a piano or drum kit block, open **Global** and pick the instrument with ‹ › on the last line.
3. Only on a Mac: the first time, macOS stops `junimo-vst3`, the program that runs the instrument, because Apple hasn't
   notarized it. Close the message, open System Settings > Privacy & Security, click **Allow Anyway** (or **Open Anyway**)
   next to `junimo-vst3`, then click **!** in the Global tab. If macOS asks once more, let it open.
4. No sound? Many instruments start without a patch: click **…** to open the instrument's window and pick one. Closing the
   window keeps it.

<img src="JunimoOrchestra/docs/screenshots/en-vst3.png" alt="The Global tab, with Keyscape picked on the last line" width="470">

A block's volume and its distance become how hard it strikes the notes. If the instrument crashes or can't be loaded, the
blocks go back to the SoundFont. In multiplayer, the others hear their own sounds.

Tried so far: on a Mac, Keyscape and sfizz in the game, and Pianoteq 9 and Surge outside it. On Windows, only automatic
tests have been run, with Surge and sfizz: nobody has tried it in the game there yet.

## Settings

In the Global tab, in [Generic Mod Config Menu](https://www.nexusmods.com/stardewvalley/mods/5098) (optional), and in
`config.json`:

| Setting | Default | What it does |
|---|---|---|
| `MasterVolume` | 100 | Volume of all blocks, 0–127 |
| `SpatialAudio` | true | Quieter with distance, panned by position |
| `ShowLabels` | true | The instrument and notes over a hovered block |
| `NoteParticles` | true | Little notes float up as a block plays |
| `HideTrack` | false | Don't draw the Junimo Track (it still works) |
| `ShowNotes` | left Alt | Hold to tag every block with its notes |
| `SimpleNotes` | true | The simple Notes page; off for the full piano roll |
| `AutoLearnRecipes` | true | Learn the recipes automatically |
| `SpeedSlower` / `SpeedFaster` / `SpeedReset` | `[` / `]` / `\` | Walking speed keys |
| `SoundFont` | `""` | Empty for the built-in one; `<pack's UniqueID>/<file>` or a full path |
| `FastAudio` | true | macOS: blocks sound sooner after your step. Turn it off if the sound crackles |
| `KeyboardPlugin` / `DrumPlugin` | `""` | macOS and Windows: the VST3 instrument for the piano / drum kit blocks (full path); empty for the SoundFont |

The save's tempo, reach, reverb space and key are stored in the save.

<details>
<summary>How it maps to MIDI</summary>

| In the mod | MIDI |
|---|---|
| Pitch / delay / length | Note number, position and duration of Note On/Off (480 ticks per quarter note) |
| Velocity | Note On velocity |
| Instrument | Bank Select (CC0) + Program Change; drum kits are bank 128 |
| Volume / reverb / chorus / vibrato / pan | CC7 / CC91 / CC93 / CC1 / CC10 |
| Tempo | Set Tempo, one per block |

</details>

## Compatibility

- Stardew Valley 1.6 with SMAPI 4.0+, mouse and keyboard, English and Chinese. Tested on macOS. On Windows and Linux the
  sound goes through the game's own audio output and should work the same; VST3 instruments are for macOS and Windows.
- Multiplayer hasn't been tested much yet, and the Conductor Stand not at all. A block keeps its setup on itself, so
  everyone with the mod hears the same tune; the save's tempo, reach, space and key are the host's for now.
- No gamepad controls in the tuner or the Conductor Stand's panel yet.

## Credits and licenses

- SoundFont: **GeneralUser GS v2.0.3** by S. Christian Collins, free to use and to ship with software
  (`assets/licenses/GeneralUser-GS-LICENSE.txt`).
- Synthesizer: **MeltySynth 2.4.1** by Nobuaki Tanaka, MIT license (`assets/licenses/MeltySynth-LICENSE.txt`), with a
  few changes, built into `Junimo.Engine.dll` under our own assembly name so it never clashes with another mod's copy.
- VST3 instruments: run by our own `junimo-vst3`, built with Steinberg's VST 3 SDK 3.8.1, MIT license
  (`LICENSE-VST3-SDK.txt` in `[JO] VST3`). VST is a registered trademark of Steinberg Media Technologies GmbH.
- All the art is drawn by code (`art/`). The mod's own code: MIT license (`LICENSE`). Stardew Valley and its Junimos
  belong to ConcernedApe.

Building from source: [docs/DEVELOPMENT.md](JunimoOrchestra/docs/DEVELOPMENT.md).
