# 2D: menus, dialogs, HUD

Everything is drawn from the player's own files: pictures from `ds9blt`, briefings from `ds9dat`, texts from the string table in
`ds9dw.exe`. Coordinates are the original's 800x600. The picture is scaled with its aspect kept; a wide window makes the pages wider (next section).

## Wide windows
The canvas is 600 high and `UiCanvas.Wide` wide (800 at 4:3, 1067 at 16:9, 1400 at 21:9). A page is still written in the original's coordinates; its
`Bands` say where it opens. Each band of rows has cuts: what is right of a cut moves by its share of the width gained, and the cut's column of pixels is
repeated in the gap, so a cut belongs where only straight bars or nothing cross it. Everything goes through it: `Pic` and widgets move as a whole with
their middle, `Spread` (and `Widget.Spread`) opens a picture at the cuts it crosses, `Text` moves with its anchor, `Box` gets wider when a cut is inside
it, `Fix` moves a group together. `Row` and `Column` of a widget say which place it follows. At 4:3 nothing moves. Dialogs stay 800 wide in the middle.

- Briefing: mission text and objectives get the width. Fleet setup: longer tabs, more ships, captains and devices at once, slots spread.
  Results: wider objectives and ship columns. Skirmish: longer lists. Score: wider cells.
- Main menu: more sky, the galaxy enlarged evenly at the bottom. Map: the picture stays as it is, the galaxy goes on beside it (`MapPage.Widen`).
  Credits: pictures enlarged evenly and cut off above or below. Films keep their shape: the story's are 800x364 and fill the width.

## Parts

| File | Content |
|---|---|
| `src/Formats/Strings.cs` | string table (0x42c4a0 / 0x4d1098), mission table and widget labels, found by their structure (see PORTING.md, Installations) |
| `src/Formats/GameFont.cs`, `src/Game/Ui/UiFont.cs` | bitmap fonts of group 20, layout as in 0x4a2650 |
| `src/Formats/Briefing.cs`, `Roster.cs` | briefing texts; ships, captains, devices from `shipcapt.mis` |
| `src/Game/Ui/UiArt.cs` | picture by 16-bit engine id (`group << 8 \| entry`) |
| `src/Game/Ui/Page.cs` | a screen: list of `Widget`s, repainted every frame, own hit test, tooltips |
| `src/Game/Ui/Pointer.cs` | the cursors of 0x43ad30, animated and scaled with the window |
| `src/Game/Ui/Screens.cs` | navigation, campaign state, events for the mission, `UiCanvas` (scaling) |
| `src/Game/Ui/*Page.cs`, `Dialogs.cs` | the screens and dialogs |
| `src/Game/Graphics.cs` | the graphics options |
| `src/Game/Ui/Hud.cs`, `IHudModel.cs`, `DummyHudModel.cs` | command panel, its input, invented input |

**Two sets of pictures.** Groups 175..191 are the Federation's, 192..208 the same pictures for the Dominion. The engine adds 0x1100 to every
id from 0xaf00 on when flag 0x71386c is set (`UiArt.Dominion`): by the campaign, or by the player's side in other missions.

## Starting a mission

```csharp
Screens.MissionRequested += start => { /* build start.LayoutName with start.Fleet */ };   // Fleet: indices into Roster.Ships / Captains
Screens.MissionClosed    += () => { /* tear it down: quit, restart, load */ };
Screens.PauseChanged     += paused => { };
Screens.PlayMovie = (id, then) => { ... then(); };      // optional; without it movies are skipped
Screens.PlaySound = id => { };                          // engine sound ids

UiArt.Dominion = side == 1;                             // campaign missions: already set
var hud = Hud.Create(missionNode, model);               // must be in the tree before (below) Screens
hud.Ordered     += order => { };                        // for all selected ships
hud.ShipClicked += (id, shift) => { };                  // while hud.Picking it may be the target, like MapClicked
hud.PickChanged += pick => { };                         // next click: hud.PickTarget(id) or hud.CancelPick()
hud.MapClicked  += (world, id, button) => { };
hud.View = shipViewport.GetTexture();                   // WindowWidth x 103 (160 at 4:3), the ship window's own camera; follow hud.Resized

ObjectivesDialog.States = [...];
Screens.Open(new VictoryDialog());                      // or DefeatDialog
Screens.Finish(new MissionResult(states, ships));       // results, credits, next mission
```

`IHudModel` is read every frame. Records are immutable; build new ones when something changes.

## Mouse
`MissionView.Deed` decides what a click would do; `Click` does it and `Pointer` shows it, so they cannot disagree. Pictures are group 0xaf (0xc0 for the Dominion),
chosen by number in 0x43ad30, one step every ticks + 1 of the 60 per second (0x43b162).

| Number | Pictures | Hot spot | Ticks | When |
|---|---|---|---|---|
| 0 | 87 | 0,0 | - | menus, panel, sky, while a box is drawn |
| 1 | 89 | 0,11 (Dominion 3,4) | - | fly there (0x4389b0, map 0x45a210) |
| 2 | 8b | 0,11 | - | enemy that can be attacked (0x43a810) |
| 3 | 8a | 0,11 | - | own ship, also on its tab |
| 0xc / 0xd / 0xe | 94..97 / 94..97, 96, 95 / 98..9b | 0,0 | 8 / 4 / 6 | scan: pick / valid target / over the panel (0x438e40) |
| 0x12 / 0x10 / 0x13 | a0 / a0..a2 / a3..a5 | 0,0 | 6 | transporter: the same |
| 0x14 / 0x15 / 0x16 | a7 / a6..ac / ad, ae | 0,0 | 4 | guard: the same |
| 0x18 | 9c, 9d | 11,11 | 4 | dock (0x43a869) |

Not used here: 4..0xb (8c..93), arrows for scrolling at the edges of the screen (0x4175fa), which the port does not have; 0xf, 0x17 and 0x19 (88 "prohibited", 9c, 9e and 9f)
are in the table, but no caller with a fixed number asks for them.

**Selection box.** The original has one too: four plain lines (0x4381f0), from four pixels on (0x43a308), the pointer kept inside the view; 0x4385f0 takes the ships
whose middle is inside. Different here, on purpose: the outline counts instead of the middle; Shift adds, there it turns each ship over; a box with nothing in it changes nothing,
there it clears the selection; a box with only enemies does nothing, there the nearest is attacked; the camera stays, there it follows a single ship.

While the camera turns, the mouse is captured and returns to its place afterwards. With `--shot` the real mouse is never touched; the cursor is drawn into the picture.

## Skirmish
Map -> `SkirmishPage` (screen 0x1b) -> fleet setup and back -> `Screens.Launch` -> victory or defeat -> `ScorePage` (screen 0xe) -> main menu.
The choices are `CampaignState.Skirmish` (plain data), the player's ships are `CampaignState.Fleet`; `Side` follows the player's race. The rules are in
`src/Sim/Skirmish.cs`; `Battle` takes the state as its last parameter.

- Slot i is team i of the layout. Slots above the layout's `team Count` are closed; a slot the player closes loses its ships.
- Independent slots fight everybody, teams each other (0x468ba0).
- The computer's ships are bought at once at every change that matters (0x45af50), always with captain 0. **Its money is what the player has left at
  that moment**, a quirk of the original. A computer without ships gets those of the layout.
- Instant action buys the player's fleet too (0x45b180), fleet setup is closed.
- The goal goes to the mission script (GET_VICTORY_POINTS); for attack/defend it is the respawn rule. The script keeps the points and ends the match.
- Score (0x45c4dd): 100 x size of what was destroyed (docks too) - 20 x min(destroyed, lost) x mean size lost + 50 x captured x mean size captured.
  Every captured ship counts twice, as in the original.
- Not there: ships from the Starship Creator. A skirmish can be saved during the battle, its setup can't.
- Find the Founder: the Founder is a passenger (component 102). Fly near, mark its holder as transport target and click its picture in the cargo page's
  right box (0x499670; needs lowered shields on an enemy), then fly within 30000 of the own base. A holder that is destroyed or scores puts it back on a random place.
- Conquest 3 and 5: the layout gives the computer brains that only fight, so nobody but a player takes the places there. In Domination 5 the computer beams people over
  only where somebody has shot the shields down. Both are the original's data. `SkirmishTests.MatchesEnd` wins and loses every mode, map and goal.

Try it: `--ui=Map "--click=400,160;300,350;300,480;350,575"` starts an instant death match (add `--auto=1 --skip=900` for its end).

## Graphics options
`GraphicsDialog` (Options > Graphics, not in the original) changes `Graphics.Now`; `Graphics.Apply` puts everything into effect at once. OK writes section
`graphics` of `user://settings.cfg`, also when the options dialog below is cancelled afterwards; Cancel goes back to what was there before. Values the
dialog does not offer, such as a resolution larger than the screen, are replaced by the defaults when the file is read.

| Option | Default | |
|---|---|---|
| Display | full screen | the same setting as Alt+Enter, which does not save it |
| Resolution | native | window: its size, native = maximized. Full screen: `Scaling3DScale` of the main view, by the height; Godot leaves the monitor's mode alone |
| Anti-aliasing | 4x MSAA | main view and ship window |
| Texture filter | 4x | anisotropic; ships, planets and sky |
| VSync, frame limit | on, off | the simulation keeps its 60 ticks per second |
| Glow | off | makes weapons, explosions and engines brighter than any hull (`Effects.Shine`), so that only they pass the threshold |
| Brightness | middle | gamma 0.5 to 1.5 with the original's curve (0x436400), over the whole picture; in the middle nothing is drawn |

With `--shot` the window is never touched, and its size stands for the screen's. `--settings=FILE` uses another file: necessary for tests that press OK.

## Orders (`HudOrder`: code and values of 0x4824e0)

| Code | Values | Button |
|---|---|---|
| 1 / 2 / 3 | 0, 1.5, 3, 4.5 / - / - | stop, 1/4, 1/2, 3/4 / full / warp |
| 7, 0x12, 0x14 | target id | guard, scan, beam: after picking a target; beaming starts at once (0x495ff0) |
| 0xe | - | cancel the current orders (with stop and power down) |
| 0x10 | 0..3 | hold fire, at will, on mark, alpha strike |
| 0x13 | - | sweep |
| 0x15 | 0, 5..7, +-1 / 2, item | load crew (command, engineering, security) / cargo for beaming |
| 0x16 | 0, 5..7, 1 / 2, item | fetch own crew / cargo from the target |
| 0x18 | 0, 5..7, +-1 / 2, item | take crew / cargo off the pads |
| 0x19 | 1..6, 8 | manoeuvre against the enemy (see `HudShip.Attack`) |
| 0x1a | 0, 5000, 10000, 15000 | range |
| 0x1b | 0..4 | aim at shields, weapons, engines, transporters |
| 0x1c | 0, 3 | power up, down |
| 0x1d | 0.25, 0.5, 0.75 | share of the front shield |
| 0x1e, 0x1f, 0x20, 0x21 | 0, 1 | cloak, torpedoes, phasers, shield boost |
| 0x22, 0x23, 0x24 | - / - / item | evade / energize / use cargo |

Meanings of 0xe, 0x15, 0x18, 0x23 and 0x24 are read from the buttons, not from the code that carries them out.

## Trying it

`./shot.sh "$(pwd -W)/shots/x.png" --ui=NAME [--side=1] [--mission=N] [--custom=FILE.lay] [--click=x,y;x,y] [--shot-after=SECONDS]`

NAME: a `ScreenId`, a dialog class, `Results` (invented result) or `Hud` (invented ships). Actions go through the real window input, one every 0.2 s:
`x,y` click, `x,y>x,y` drag, `x,y>x,y>` drag with the button still down at the end, `~x,y` only move, `esc`. `+` before it: with Shift, `r`: right button.
The camera needs two seconds to settle after `--cam`: start with a few `~`.
Their coordinates are the original's 800x600 at every window size; the page's bands move them like its widgets.

## Not like the original

- In wide windows the menus fill the width (see above); the original is 4:3 only.
- Saved games keep the campaign's progress (captains: section `captains`, only changed ones) and a running battle (SIMULATION.md).
- Results: "replay" takes back credits and captain progress; the original keeps both (0x473690). The big commendation follows the mouse; in the original
  the drawing always sets it back to the last one (0x473e92). A ship the mission had no place for changes nothing for its captain.
- Multiplayer is for local networks only, see LAN.md; its Esc menu has no saving, loading or restart.
- The gamma slider of the options stands in the graphics dialog (next section) and works in a window too.
- German briefings mark secondary and special objectives; the original recognises only the English words and calls them all primary.
- HUD: in windows wider than 4:3 the panel fills the whole width instead of standing in the middle: map at the left edge, speed, weapons and ring
  at the right, the tabs spread between them. The added width goes to the ship window (rendered at its new shape) and, up to 100 units, to the
  transporter. Frames grow by repeating one plain column (`Hud.Wider`). 4:3 is unchanged.
- HUD, transporter panel: no fleet letter, no shield arcs of the target, no faces of the ships that board; two arrows instead of its slider.
- Own people aboard an enemy ship can't be called back by a button: the original draws the box for it (0x24) and gives it no handler.
- Failed objectives are red and tooltips white; the original's palette makes both a dark green that is hard to read.
- Credits: the original's up/down keys for the speed are missing, and any key leaves.
- Lines with `guess:` in the code are not confirmed.
