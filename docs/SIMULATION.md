# Battle simulation (`src/Sim`)

Plain C#, no Godot. `ShipData` (`src/Formats/ShipData.cs`) reads `rs/Missions/shipcapt.mis` and the names from the string table in
`ds9dw.exe`; `World` runs the battle. Facts come from the exe (addresses in the comments); assumptions are marked `// guess:`.

## Units

- One `Tick()` = 1/60 s (0x494a80). `TickCount` is the original's `GameTime`/`StarDate`.
- World units, y up. The map is a disc of `World.Radius` around (500000, 500000, 500000). Ships fly in the plane y = 500000.
- Yaw in degrees: 0 = +z, 90 = +x. Ship-local points: x starboard, y up, z forward. Pitch stays 0.
- Set speeds (`SetSpeed`, `MaxImpulseSpd`, class values) x 4.5 = units per tick (`AbsoluteSpeed`, `DesiredSpeed`).
- Weapon times are seconds, everything else ticks.

## Use

```csharp
var data = new ShipData(gameData);
var world = new World(data, seed: 1) { PlayerTeam = 0, Difficulty = 0.5f };
var a = world.AddShip(data.Class("Galaxy"), team: 0, pos, yaw, data.Captains[1]);
a.Attack(b); a.Order(OrderCode.SetTactic, (int)Tactic.Circle);
world.Tick();
foreach (var e in world.Events) ...   // cleared by the next Tick
```

Orders go into the ship's queue of five and use the exe's codes (0x4813b0), **not** the `O_*` numbers of the PODs, which differ from
0x15 on. Without `Ship.Script` one order is carried out per tick, and an attack is repeated until the target is dead. With a script,
the script runs instead (every tick, while a bridge crew lives) and must call `GetOrder()` / `DoOrder()`.

An approach ends, in the engine, just outside weapon range with `State = Idle` and the ship still moving. The original's scripts
attack again from there; `KeepAttacking` does it for ships without one. Guarding (following, defending) is entirely script work.

## Saving

`BattleSave.Save` / `Load` (`src/Sim/BattleSave.cs`) store a `Battle` as the graph of its objects, found by reflection: a new field is saved
by itself. What to observe in `src/Sim`:

- State belongs into fields of types in this assembly, `List`, `Queue`, `Dictionary`, arrays, strings and numbers. Anything else (`Random`,
  `HashSet`, a list behind `IReadOnlyList`) makes `Save` throw; `BattleSaveTests` notices.
- Delegates are not stored. `Battle.Bind` sets them for new and loaded battles.
- `ShipData`, its records and the PODs are stored as an index. A changed copy of a record is stored whole, and so is the layout.
- No state in static fields.
- A file starts with a fingerprint of all fields and the game data; with another one it is refused. So is a damaged one (SHA-256), or one
  whose battle does not survive a tick.

On disk (`Saves`, `MissionSave.cs`) it is a section `[battle]` in the campaign's `user://saves/NAME.cfg`, with the camera and selection in `[view]`.

The original (0x44e890, load 0x44ea20) writes the screen number, the campaign, and in a mission a memory dump (0x450e30) to `NAME.sav`.
`AutoSave` has two callers: the first button of the victory window in a campaign (0x435ad2), and WM_ACTIVATE on losing the focus in full
screen, in a mission, its Esc menu, briefing or fleet setup (0x433744). It never asks before overwriting.

## Script globals

Same names on `Ship`: `ShieldsLevel` and `HullIntegrity` (percent), `AbsoluteSpeed`, `FacingSpeed`, `ShieldActiveStat`, `LastHitBy`,
`TimeLastHit`, `MaxWorkingWeaponRange`, `BestWeaponRange`, `CurrentOrder`, `State`, `AttackRangeInit`, `ShipStatus`, `BattleVal`,
`FireRule`, `Tactic`, `AlertStage`, `GuardObject`, `AimAtSystem`, `PursuitRange`, `MaxImpulseSpd`, `CurrentVisualRange`,
`CurrentSensorRange`, `TargetId`, `AmCloaked`, `AmEvading`, `AmDockingWithShipId`, `PermitExitDock`, `AmDocked`. Captain traits:
`Captain.Def.Traits`. Loaded by 0x412f50.

`BestWeaponRange` is the *shortest* range of the working forward weapons, rounded down to 25000/15000/10000/5000/1000.

## Rules worth knowing

- Tick order: sight, attack bearings, ships, map objects, beams, torpedoes (0x4020f0).
- Shields: fore and aft pools split by `ShieldRatio`; damage goes to the pool facing the shooter, the rest to one of four sections
  (command, hull, engines) and, every second hit, to components. Hull section gone = ship gone.
- There is no energy pool. "Power" is only on/off, beam and torpedo banks, and reinforced shields (+50 % recharge, weapons at half).
- Which section a shot hits comes from the ship model: box per section, coarsest mesh where boxes overlap (`HitShape`, 0x4759c0). Ship
  types without such a model use a sphere and a random section. Shots that miss may still graze.
- A beam is a line from the emitter, taken anew from the ship in every tick, to a tip that advances 300 units a tick; it ends when the tip arrives
  (0x49c750). One that strikes something else than it was aimed at comes to nothing if the shooter closes in on that (0x49ca0c). Pulse phasers and
  disruptor cannons count as beams for range, bank and damage but fly as bolts and home like torpedoes (0x4020c4 -> 0x49cd00).
- Transporters (0x4962e0): one team every 100 / working pads ticks, shields of both sides down, in range. `SelectForRetrieval` fetches own people and
  cargo from the transport target one by one (0x4955f0, 0x496180). Boarding a ship of a team without enemies takes it over at once; a starbase keeps
  its captain (0x424db0). Planets are boarded like ships (`World.Grounds`), without the bonuses of a ship's own crew.
- Hits are decided at launch: weapon accuracy by distance + captain (tactic skill table) + devices - crossing speed.
- Quirks kept: shields lowered by order, cloak or warp come back in the same tick (0x4967f0); asteroid fields never slow ships
  (0x413be0); ships turn a little faster to starboard; evasive climbing is flattened again; MOD_TORPEDO_RANGE and MOD_WARP_SPEED
  do nothing.
- Hidden ships travel (0x480a60): F1, F3, F6, F9, D19 and D20 send ships on their way before they show them.
- Formation (`World.MoveFormation`, 0x482260): a move order to several ships puts them side by side, 4000 apart across the course. The original has nothing
  else: no types, no holding, no common heading, no use by scripts or computer sides. Added here: courses that do not cross, slots clear of bodies, ships and the
  edge of the map, and a common arrival (each ship slows down to the time of the slowest, not at warp; a new speed order ends that).
- Docking (0x40dbe0): a ship's centre stays one radius + 100 beside the points of the station, at the entry, in the ring and at the exit.
- Repaired: 0x413450 leaves a ship that reaches its attack point just short of its range idle but at speed, and it circles. Here it goes on until it is in range.
- Section armour is stored in the data but no damage code reads it. Tractor beams have a component and no behaviour.

## Captains after a mission (`Roster.Reward`, 0x41b450)

- 17 kinds of experience (`Xp`) are counted per captain and mission (0x41b220) with the points and maximum counts of `shipcapt.mis`.
  "Ship disabled", "evaded hit", "returned intact" and "team rescued" have points but no battle code that gives them. "Fought race X" comes from
  the script command ATTACK_INIT (0x4110f2).
- Ship back: the points are added. Ship lost: 100/300/600/1000/1500 off by ship class instead, never below 0. The rank follows the total
  (0, 750, 1650, 3000, 4000), so it can also fall. Tactic skill + 0.5 per hit counted (at most 20), without an upper limit.
- Commendations (0x41b2a0): at most two per mission, in the order of the table, never the same twice. Conditions: race (10 = any), experience earned in
  this mission, points of two kinds. Those that want 100 or 750 points for hits (Weapons Expert, Command Star, Founders Eyes, ...) can't be earned: 20 hits
  of 2 points are the maximum.
- Effect: tactic skill -> accuracy (0x40b840), commendations -> modifiers (0x41b6e0), rank -> largest ship class, rank and experience -> price.
- A lost mission gives nothing. After a won one, the captain of a lost ship is paid back at the new price and leaves the slot (0x473510).

## Guesses

- Docking ships steer to the ring point if it is not straight ahead on the slot axis; the original drives on along the axis.
- Hidden ships do not collide.

## Missing

- Mission layer: buying ships, research. `Team.Credits` is only a store.
