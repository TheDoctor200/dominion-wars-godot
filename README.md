# Dominion Wars for Godot

**Unofficial, non-commercial fan project. It is not affiliated with, endorsed by or connected to Paramount, CBS, Gizmo Games, Simon & Schuster
or anybody else who holds rights in *Star Trek* or the game. All names and trademarks belong to their owners.**

A new engine for *Star Trek: Deep Space Nine – Dominion Wars* (2001), written in C# for Godot 4.8. **It contains no game data: you need your own
complete installation of the game.** Nothing in it is changed or copied.

**[Watch the trailer](https://github.com/TheDoctor200/dominion-wars-godot/releases/download/v0.9.0/DominionWars_Trailer_1080p.mp4)** (1:29) or the [short version](https://github.com/TheDoctor200/dominion-wars-godot/releases/download/v0.9.0/DominionWars_Short_1080x1920.mp4) (0:26).

## Install
1. Have the game installed completely. Needed: `ds9dw.exe`, `rs/Bolts/ds9blt.blt`, `rs/Bolts/ds9dat.blt` and `rs/Missions/shipcapt.mis`. Without
   `rs/Bolts/ds9media.blt` there is no music and no briefing voice; missing films in `rs/Video` are skipped. A small installation may have left them on the CD.
2. Download `DominionWars-<version>-windows-x64.zip` from the releases, unpack it into a folder of its own, not into the game's.
3. Start `DominionWars.exe` and choose the folder of your installation once; its `rs` folder or a folder above it works too. Later:
   Options > Game folder. The program is not signed, so Windows may warn.

Requirements: Windows 10 or 11, 64 bit, and a graphics card with a current Vulkan or Direct3D 12 driver. Nothing else has to be installed.
Settings and saved games are in `%APPDATA%\Godot\app_userdata\Dominion Wars`; to uninstall, delete both folders.

## Play
Everything comes from your installation: the icon of the running game, models, original textures, sound, films, texts, missions and the mission and AI scripts, which run
unchanged in a virtual machine.

| Input | |
|---|---|
| Left click | own ship: select (Shift: add); enemy: attack; dock: dock; space: fly there. Also on the map. The cursor shows which |
| Left drag | select the ships in the box (Shift: add them). Right click or Esc: cancel |
| Right or middle drag, wheel | turn the camera, zoom. Right click on the map: move the camera there |
| Arrows, J / M | move the camera, zoom |
| Space, F, H | far / near view, follow the selected ship, back to the first ship |
| A, Backspace | select all ships, cancel their orders |
| Z / X, P, L | friendly / enemy tactics, ship window, music |
| F1..F8 | camera distances |
| Esc, Alt+Enter | menu, full screen |

Options > Graphics: full screen or window, resolution, anti-aliasing, texture filter, VSync, frame limit, glow and brightness. In full screen the
resolution is that of the 3D picture; the interface always has the monitor's. If a choice goes wrong: Esc or Cancel takes it back, Alt+Enter changes
between full screen and window.

Playable: both campaigns (20 missions) with briefing, fleet setup and results, custom missions, skirmish against the computer, and LAN games.
Games can be saved between missions and, with Esc, during one; loading goes on at the same moment. `AutoSave` is written when a campaign
mission is won and when the full-screen game loses the focus, as in the original. An update of the port can make games saved during a
mission unreadable; games saved between missions stay.

## LAN games
Main menu > Multiplayer, enter a name. One player creates a game, the others see it in the list, choose it and join. If the list stays empty: LOCATE SESSION
and the host's address (`ipconfig` shows it, such as 192.168.0.10). The host sets the rules, everybody chooses race, team and fleet and switches the light at the
right on; then the host launches. Enter writes a message.

The host's firewall must allow `DominionWars.exe`, or **port 28400, TCP and UDP**, in private networks; Windows asks the first time. All players need the same
version of this program and the same ship, script and map files; the language may differ. Only for local networks. When the host leaves, the game ends for everybody.

## Known limits
- LAN games were only tested with several games on one PC, never between two physical PCs. No internet play, no joining a running battle.
- Only tested with the German version 1.03g. Other languages and versions should work. The game's program may have another name, but it must not be
  copy-protected or packed, because texts and effects are read from it.
- Missing: control groups, the wormhole, tractor beams, scrolling at the edges of the screen, ships from the Starship Creator.
- Some rules are guesses where the original's behaviour is not known, so battles can go differently in details.
- Only Windows x64 is built and tested.

## Build
Godot 4.8 .NET with its export templates, and the .NET 10 SDK. The tests and `shot.sh` need an installation of the game.

    dotnet build DominionWars.csproj
    mkdir -p build/DominionWars && godot --headless --path . --export-release Windows
    dotnet build tests/core -c Release && dotnet tests/core/bin/Release/net10.0/core.dll "<installation>" [filter]
    DW_DATA="<installation>" ./shot.sh out.png --ui=Mission --side=0 --mission=0       # picture of a screen without showing a window

`docs/` describes the original's formats and rules as found; places marked `guess:` in the source are not verified against it.

## Licence
The project's own code is under the MIT licence (`LICENSE`). It covers nothing that belongs to the game.

The Bink decoder (`src/Formats/BinkAudio.cs`, `BinkVideo.cs`) is ported from FFmpeg and stays under the LGPL 2.1 or later
(`LICENSE-LGPL-2.1.txt`). Whoever passes on the program has to pass on its source as well. Godot, .NET and their parts: `THIRD-PARTY.txt`.
