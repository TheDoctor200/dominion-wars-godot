# Sound, music, voices, films

Everything is decoded from the player's files at run time. Addresses are ds9dw.exe (German 1.03g, base 0x400000).

## Licence
`src/Formats/BinkAudio.cs` and `src/Formats/BinkVideo.cs` are C# ports of FFmpeg n7.1 (`libavcodec/binkaudio.c`, `bink.c`,
`binkdata.h`, `binkdsp.c`; (c) Peter Ross, Daniel Verkamp, Konstantin Shishkov) and stay under the **GNU LGPL 2.1 or later**
(https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html). Keep their file headers, and ship the licence text and the source of
these two files with any release.

## Formats
- **PCM (0x1a)**, `0x4a4340`, `0x4a3fc0`: u8 flags (1 = stereo, 2 = packed 4:1, unused), u8 bits, u16 rate, u32 bytes, u32 0, data.
  16-bit samples are **big-endian**, 8-bit ones unsigned. All 53 entries are 22050 Hz.
- **Bink (0x0b)**: u32 prefix, then a `BIKi` file with a 4x4 dummy picture. 256 entries: 244 at 22050 Hz, 11 at 44100, 1 at 48000.
- **Films**: `BIKi`, 15 / 29.97 / 30 fps, RDFT audio at 44100 Hz. No DCT audio, alpha or other revisions anywhere: they throw.
- Music `1/4` and `1/9` of ds9media.blt are over 16 MB. `Pcm.ReadFrom` takes the size from the PCM header.

## Sound ids
There is no static sound table. `0x453800` clears it (0x735ce8, 0x113 records of 0x11d bytes: +0 data, +4 category, +8 entry,
+0xc 1 PCM / 2 Bink / 3 CD, +0x10 volume, +0x14 last played, +0x18 file name) and the map id -> record (0x749020, 0x641 ids);
code then registers each sound. Ids below 0x641 are also **string ids**: `0x42c4a0` returns the text at `0x4d1098 + 4 * id`, which
says what the voice speaks. Every volume is 0.8, only the briefing's is 1.0.

| Ids | Category | Registered by | What |
|---|---|---|---|
| 58b..59e | 2 briefing | 0x415550 | ds9media 0000..0013: 10 Federation, then 10 Dominion missions. The exe puts the current one on 58b; the port gives each its string's id (MISSIONn_VOBJ) |
| 59f..5ac | 4 music | 0x453910 | ds9media 0100..010d, MUSICTRACK_01..14. The only category that repeats |
| 5c5..5d0 | 5 film | 0x453910 | see Films |
| 5d1, 5d2, 5d3, 5d6, 5d7 | 3 effect | both voice loaders | ds9blt 1700 CHATOPEN, 1701 CHATCLOSE, 1702 COMM01 (chat message), 1705 BEEP03 (order given), 1706 BEEP04 |
| 1500..1518 | 3 effect | 0x457d30 | the ds9blt entry of the same number |
| the rest | 1 voice | 0x456dc0 Federation (group 18), 0x4560f0 Dominion (group 16) | computer voice |

Played by the exe but never registered, so **silent in the original** (and here): 49d Warp, 5bf Shields Damaged, 5d5 BEEP01
(ship selected), 5dc Enemy Detected, 5dd Safety Protocols Engaged. Never referenced: ds9blt 1703, 1704, group 19 (a copy of 17),
1653, 1824, 1826, 1856, 185e, 1860, 1876.

### Effects 0x15xx
Weapon types are the numbers in the weapon data (switch in 0x49aea0).

| Id | Played when | From |
|---|---|---|
| 1500 | an enemy beams crew or a device onto a ship of yours (at most every 8 s) | 0x4962e0 |
| 1501 | the current ship's transporter starts | 0x495ff0, 0x496100 |
| 1502 | weapon 11, 22 | 0x49aea0 |
| 1503 | weapon 12, 23 | |
| 1504 / 1505 | the current ship cloaks / decloaks; 1505 then 150a also by the script of mission D14 | 0x41bf60, 0x41bfe0 |
| 1506 | weapon 10, 1c | |
| 1507 | weapon 14, 2c | |
| 1508 | a wreck finally explodes | 0x4806f0 |
| 1509 | ship destroyed; section lost; collision faster than 1; self-destruction | 0x4869d0, 0x486d40, 0x47fd20, 0x487070 |
| 150a | a torpedo hits its victim, shield or hull alike | 0x49cb90 |
| 150c | weapon 16, 1d | |
| 150d / 150e | the wormhole opens / closes (sprites 0x76, 0x77 of 0x48a340); the port has no wormhole yet | 0x48a2e0 |
| 1510 | a ship starts going to warp (the voice 49d "WARP" with it is silent) | 0x499900 |
| 1511 | warp flash (effect 28): a ship is at warp / starts leaving it | 0x499900, 0x499a50 |
| 1512 | weapon 13, 18, 19, 1a | |
| 1513 | weapon 1b, 1e, 1f, 20 | |
| 1514 | weapon f, 15, 21 | |
| 1515 | weapon 17 | |
| 1516 | a line of ticker text starts to appear | 0x494fc0 |
| 1517 | main menu buttons (3f3..3f8), "Launch fleet" (417) | 0x46af70, 0x46cc40 |
| 1518 | campaign map buttons (440..446) | 0x4729b0 |
| 150b, 150f | never | |

### Computer voice
Ids and entries of both sides: `SoundTable.Voices`. The text of each is the string with the same id in the player's own exe (`Strings`).

## How the exe plays them
- `0x454fe0(id, up to 5 more)`: speaks a list one after the other. `0x455ba0` / `0x455b50` put the ship class's name first: the id is
  the float at +0x2c of the class record.
- `0x455530(group, seconds, ids)`: only if the group (or, for -1, the first id) has been quiet that long. `0x4557f0`: a random
  one of the rested ids.
- `0x455300(id, x, y, z)`: volume 1 up to 5000 units from the camera, then ((d - 4000) / 1000)^-1/4, below 1/8 not at all.
  Only volume: there is no panning.
- PCM volume v (sound * category * distance) becomes trunc(33.3 * log10 v) dB (`0x4a4730`); Bink gets BinkSetVolume(32768 v),
  taken as linear in the port (guess).
- If the first id was never registered, nothing of the call is heard. No sound asks whether the player can see its source.
- 10 slots, stolen in turn unless the slot repeats, so effects used to cut voices off. The port has 10 slots for effects and as
  many as needed for voices, and a limiter on the master bus (a big battle at full volume adds up to 1.5 times full scale).
- Options (`0x437ee0`): music (cat. 4, 6) default 0.5, effects (3) 0.7, voice (1, 2) 0.7. Films ignore the options.

## Music per screen
- Entering the title screen (`0x46ab90`) starts 59f, from its beginning even if it is running. Map, options, credits leave it alone.
- Every mission, campaign or skirmish (`0x42b040` -> `0x45c9c0`): **a random one of all 14** (59f..5ac). The call passes campaign
  and mission, the function ignores them: no mission has its own music. It repeats for the whole mission; victory and defeat don't change it.
- End of a mission (`0x42b4a0`): everything stops, 59f starts and stays through results, the next briefing (under the voice) and fleet.
- A film, a new campaign, the skirmish button and loading a game stop the music, and nothing starts it before the next mission: the
  first briefing and fleet setup, the skirmish setup and the map after a tutorial film are silent.
- L stops the music and starts the same track over (`0x45c900`).
- Another window gets the focus (WndProc `0x433620` -> `0x434040`): the whole game stands still, voices wait, effects end, the music
  stops. Back (`0x434000`) the voices go on and the music starts over. A dialog over a mission stops only the simulation; the Esc
  dialog over a briefing makes the voice wait (`0x4157c0`, `0x4156fb`).

## When each sound is played
All callers of the play functions in the exe, and all PLAY_AUDIO (50) / PLAY_RAND_AUDIO (110) calls of the mission scripts. "Every n"
is the least time between two. The port does the same unless it says so.

| Moment | Sound | From |
|---|---|---|
| ship destroyed: own / enemy / other | [class] 5c2 / 5de / 5f1; own ones of a class without a recorded name are silent | 0x4869d0 |
| ship is yours now (captured) | [class] 5e7 | 0x424db0 |
| any ship disabled | [class] 5ec | 0x49d270 |
| enemy decloaks | 5ed, every 5 s | 0x41bfe0 |
| current ship enters a nebula that announces itself | 5e5, every 5 s | 0x413be0 |
| anti-matter bomb planted on a ship of yours | 62e, every 2 s | 0x4962e0 |
| one ship selected | [class] 605, every 0.75 s | 0x43b430 |
| several selected (box, A) | 605, every 0.75 s | 0x4825a0 |
| course set by a click (view, map) | one of 5e1 5e0 5ea 601, every 3 s | 0x482420 |
| place outside the map, in a body or a ship | 614 or 5e4, every 3 s | 0x426bd0, 0x43a250 |
| attack by a click in the view or map / on a tab | 5e2 / 5e2 or 5e3, every 3 s | 0x43a250, 0x45a105 / 0x438c30 |
| docking ordered while docking | 5e4, every 3 s | 0x43a250 |
| full impulse / stop | 5f2 / 5f3, every 1 s; no other speed, warp, guard, tactic or weapon order is answered | 0x4813b0 |
| Backspace | 5e1 | 0x4391e0 |
| scan target chosen / wrong | 5d6 / 5e4, every 3 s | 0x45a8a0 |
| sensor sweep, stances, shields to the front or rear, double click on a tab | 5d6, 5d7, 604 / 603, 5d3 | HUD |
| fleet setup: too expensive / not possible | 5b4 / 5e4 | 0x46d9e0 |
| briefing | 58b.. | 0x415550 |
| scripts | 27b, 27c, 5f0, 5fb, 5fc, 5ff, 602, 617, 61c, 61d, 625, 626, 628, 62d; domination: one of 62c 62b 62a 629; silent: 279, 27a, 627 | |

- Recorded but never played: 45a / 45b mission failed / successful, 5c1 systems critical, 5ee energizing, 606 ship docked, 607 ship under
  attack, 60a..611 team under attack, 615 warp drive engaged, 5d9 5e8 5e9 5ef 5fa 5fd 5fe 600 608 609 612 613 616 618 619 61b. There is no sound for
  red alert, low shields or a ship under attack, no hover sound, no engine or ambient loop.
- 5eb "detected" (0x480a60) needs an object flag (0x800000) nothing was found to set.
- Not in the port: control groups (5f4..5f9 selected, 61e..623 set: 0x43b430, 0x439400), the wormhole (150d, 150e).

## Films
| Id | File | Shown |
|---|---|---|
| 5c5 | Paramount | 1st at start (`0x46aa40`) |
| 5c6 | GizmoLogo | 3rd |
| 5c7 | SSLogo1 | 2nd |
| 5c8 | PanLogo | never (in this installation the file is identical to Paramount.bik) |
| 5c9 | IntroDS9 | 4th, then the title screen |
| 5ca / 5cc | FedIntro / DomIntro | campaign chosen, before the first briefing (`0x472ac6`, `0x472ba2`) |
| 5cb / 5cd | FedEnd / DomEnd | after the campaign's last mission (`0x473690`) |
| 5ce..5d0 | Tut1..Tut3 | tutorial menu (`0x4722f0`) |

The original draws 640x480 films at (80,60) and 800x364 ones at (0,118) of its 800x600 screen, i.e. centred with square pixels.

## Checking
In the game `--soundlog=PATH` (with `./shot.sh`, whose Dummy driver mixes without a loudspeaker, a little slower than the clock) writes every
sound with its time, tick, id, category and volume to PATH.txt and what the buses played to PATH-Master.wav, PATH-Sfx.wav ... The
bus files are before the bus's volume, the master's is what would reach the loudspeaker.

The recordings of 1502, 1512 and 1514 end abruptly; that is in the player's files.

`dotnet run --project tests/core -c Release -- <installation> Media`. The decoders were compared with FFmpeg once during development:
all 27427 pictures of the 12 films identical in every sample, all film sound and all 256 voice entries within rounding (0.51 of a 16-bit step).
