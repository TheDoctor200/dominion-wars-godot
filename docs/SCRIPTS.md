# Mission scripts and ship brains

201 compiled scripts (`*.pod`, groups with entry type 0x1d in `ds9dat.blt`): 55 missions (module `Control`) and 146 ship
brains (module `MakeItSo`). Code: `src/Formats/Pod.cs` (file, disassembler), `src/Sim/Script/ScriptVm.cs` (interpreter),
`ScriptRuntime.cs` (scheduling, shared memory, intrinsics), `IScriptHost.cs` (what the simulation has to provide).
Addresses are those of `ds9dw.exe` (1.03g).

## File

`POD\0`, module name at 4, entry word at 0x18, number of code words at 0x1c, number of cells at 0x20, then the cells (float,
initial values), the code (u16), u32 number of source lines, u16 source line per code word, u32 n, n + 1 symbols of 0x44 bytes
(kind, value, size, ..., name at 0x24). Kinds: 0 function, 1 label, 2 literal, 3 variable, 4 parameter, 5 return slot,
6 constant. Locals follow their function; their value is 0x8000 | frame slot. The file name is in the archive entry (type 0x1e) behind the POD.

## Machine (0x493b10)

Everything is a float. Conversion to int truncates. Memory = cells of the instance (kept between ticks); 0x8000 | n = stack cell n.
`a`, `b` = second and top of stack. Operands are code words.

| op | name | effect |
|---|---|---|
| 0 / 1 | load / store | b = mem[b] / mem[a] = b, both popped |
| 2-6 | add sub mul div neg | div: result +inf or NaN is error -4 (-1/0 is not) |
| 7 / 8 | int / round | truncate / truncate(b + 0.5) |
| 9-16 | and or eq gt lt ge le ne | 1 or 0 |
| 17 n | addsp | sp += n |
| 18 n | ret | n = argument count; the return value replaces the first argument |
| 19 / 20 / 21 / 22 t | jmp / call / jz / jnz | call pushes return word and frame; frame: arguments, return word, old frame, argument count, locals |
| 23 x | lea | push address, local x becomes absolute |
| 24 n / 28 x | push / pushv | signed constant / variable |
| 25 | sys | pop number, call intrinsic |
| 26 x n / 27 x y | movi / mov | x = constant / x = cell y |
| 29 / 30 x l t | forup / fordown | jump to t when x > l / x < l |
| 31 x s t | next | x += s, jump |
| 32 x t | case | pop; jump to t unless (int) equal to local x |

30 does not occur. When main returns it starts again at the entry point with its cells unchanged, in the same tick while budget is left: scripts
are endless loops, "wait" is a comparison with the cell GameTime.

### Scheduling

- 60 ticks per second (0x494a80). Order per tick (0x4020f0): player orders, network, visibility, contact lists (0x414500), mission
  script (0x45aa50), then ship by ship: script, physics, autopilot (0x480a60, 0x413450).
- Budget per tick: mission 75 instructions, ship 200, ship without bridge crew 50. Every intrinsic costs 20 more. The script stops
  in the middle of its loop and goes on there in the next tick. One pass of a mission's loop therefore takes many ticks.
- A ship script runs when the ship is alive and either hidden or operational (visibility bit 0x100000 of its own team) and not
  disabled (+0x470). Hidden and withdrawn ships think on.
- Error: a brain restarts with initial memory, a mission script stops for good.
- A powered-off ship that may not power up yet (120 ticks) skips intrinsics 3, 37, 38, 47, 63, 68, 70, 77 and loses the rest of
  the tick. Otherwise 37, 38, 47 always, and 3, 68, 70, 77, 89 on success, power it up.
  A ship switched off with a timer (+0x3c8) powers up by itself before its script runs once +0x3cc is reached; that is left to the simulation.
- `TargetId` is checked at every intrinsic of a ship: hidden, dead or missing object = no target; not targetable any more
  (visibility bit 0x400) = also TargetId -1, State 1, CurrentOrder -1, stop.

### Which script

- Mission: `[MISSION NAME]` of the layout. Brain: "Ship Object Brainname"; unknown name and player ships: `psb`. The exe looks in
  the archive first, then for a file in `rs/missions`, `rs/brains` (second step not implemented, the retail game has no such files).
- Captured ship (not bases, 0x424db0): new instance of the capturing ship's brain. Player leaves a network game: `fight`.
  Respawn: same brain with initial memory.
- Names are compared without case. `E3_Mis.pod` (default.lay, a trade show left-over) does not exist, nor do the brains it names.

### Shared memory

Cells 0-510 are the same in all scripts (`Cell`). Engine to script before every run of a ship (0x412f50): 0 TeamId, 1 ShipId, 2 StarDate and 18 GameTime
(tick), 3 ShieldsLevel and 4 HullIntegrity (percent), 5-7 position, 8-10 velocity, 11 AbsoluteSpeed, 12 FacingSpeed (units per
tick), 13 ShieldActiveStat, 14 BrakeActiveStat, 15 Yaw (degrees), 16 LastHitBy (object), 17 TimeLastHit (tick), 19 MaxWorkingWeaponRange,
20 BestWeaponRange (smallest range of the normal weapons, as 1000 / 5000 / 10000 / 15000 / 25000), 491 / 492 visual and sensor range,
493 NumPlayerControl (living player ships; the scripts fail all open objectives when it is 0 later than 5 seconds after the start), 498 AmCloaked, 500 AmDockingWithShipId.
Missions get 2, 18, 493 and, every tick, 153 TeamSize[8], 161 TeamIds[8][32] (-1 = empty), 417 TeamSides[8][8] (1 = enemy);
ships get these arrays at start and when ships appear or change sides.

At start (0x414ae0): AimAtSystem = PursuitRange = 0, 152 MaxImpulseSpd, 481 CaptainTraits[10] from shipcapt.mis, ShipStatus 2 for hidden ships.

Read and written by both (`ScriptCells`): 49 State (1 idle, 10 attack approach, 11 moving, 12 attacking), 494 TargetId, 495-497
TargetX/Y/Z, 48 CurrentOrder, 51 AttackRangeInit (raised to BestWeaponRange by the autopilot of computer ships), 52 GetToSpeed, 53 AttackSpeed,
54 ShipStatus (-4 dead, -3 disabled, -2 withdrawn, -1 critical, 0 nominal, 1 dormant, 2 hidden), 57 FireRule, 58 aiAltitude, 59 Tactic (0 ranged, 1 joust, 2 port,
3 starboard, 4 circle, 5 aft, 6 hit and run, 7 flank, 8 fore, 9 commandeer, 10 bomb), 60 AlertStage, 61 GuardObject, 150 AimAtSystem, 151 PursuitRange.

Intrinsic interface: 35-40 Param1-6 (in and out), 32 ReturnVal, 41-46 InputX/Z, OutputX/Z, ParamAngle, ParamDist, 27-31 RecvMessage*,
64-149 contact list. The rest up to 510 is private to the scripts although the names are shared.

### Contacts

One list per team, rebuilt every tick (0x414500), all ships and seen planets in object order, at most 256. Type: 0 seen (visibility 0x10 or
0x10000), 4 sweep (8), 3 warp (1), 2 energy (4), 6 none, also friends and dead or hidden ships. Type 1 (mass) is never made.
MyContactTargetId is the target of a seen ship, else -1. RANGE_SORT leaves out type 6 and ships on the other side of object flag 2
(guess: at warp), except the own target when flag 4 / 8 allows it.

## Intrinsics

Parameter numbers are Param1-6. "-" in the return column: ReturnVal keeps its old value. Uses: call sites in all PODs / PODs that can reach one / reachable call
sites (every POD carries the whole library, most of it unused). `pushi N; sys` is the only form, there are no computed numbers.

| no. | name | address | parameters | returns | effect | uses |
|---|---|---|---|---|---|---|
| 7 | RADIO | 4108e4 | 1 ship, 2 type, 3-5 values | - | message to one ship; 16 bit values, queue of 10 per ship, the oldest is dropped | 58 / 2 / 3 |
| 8 | RADIOTEAM | 41088d | 1 team, 2 type, 3-5 values | - | same message to every living ship that does not have team 1 as enemy, except the sender | 147 / 8 / 8 |
| 9 | LISTEN | 41093b | - | 1 / 0 empty | takes the oldest message into RecvMessageType, From, Val1-3 | 2 / 2 / 2 |
| 10 | RANDOM | 4109b4 | 1 n | 0..n-1 | x = x * 0x4471 + 1, bits 8.. masked and rejected; n < 2 gives 0 | 201 / 141 / 141 |
| 17 | DISTANCE | 4107b3 | 1-3 point, 4-6 point | distance | 3-D | 201 / 148 / 148 |
| 18 | SQRT | 4107fa | 1 | root |  | 402 / 150 / 286 |
| 21 | SELFDESTRUCT | 41087b | - | - | caller explodes: radius 7 ship radii, damage = hull sum x (1 - d / r) to all other ships | 4 / 4 / 4 |
| 28 | PRINT | 410e49 | 1 value, 2 x, 3 y | - | debug number on screen | 402 / 134 / 268 |
| 29 | GETORDER | 410f19 | - | order code / 0 | next of the 5 queued player orders becomes the current one, cell CurrentOrder. psb only | 1 / 1 / 1 |
| 30 | DOORDER | 410f3a | - | - | executes the current player order (codes below). psb only | 1 / 1 / 1 |
| 37 | MOVE_TO_COORD | 411204 | cells TargetX, TargetZ, GetToSpeed | 1 / 0 when GetToSpeed is 0 | desired speed = GetToSpeed limited to full impulse (6900 = full impulse, 6901 = warp); path planning (0x40ab90), State 11; no new path within sqrt(radius² + 500²) | 146 / 140 / 140 |
| 38 | ATTACK_INIT | 411051 | cells AttackRangeInit, AttackSpeed | - | no target: TargetId = -1; else approach to AttackRangeInit, State 10. Desired speed = AttackSpeed limited to 1.5..full impulse, not changed on player ships | 1168 / 133 / 1064 |
| 39 | GET_STATUS | 4112af | 1 object | STATUS_* | -4 when id <= 0, missing or dying; ship: its ShipStatus cell; others 2 when hidden, else 0 | 1005 / 181 / 288 |
| 40 | GET_OBJ_TO_OBJ_DIST | 411506 | 1 ship, 2 ship | distance / 0 | XZ only | 201 / 0 / 0 |
| 42 | GET_BATTLE_VAL | 411649 | 1 ship | value / 0 | ship type +0x24 | 1537 / 136 / 903 |
| 43 | GET_OBJ_ANGLE_TO_OBJ | 41157b | 1 ship, 2 ship | -180..180 / 360 | bearing of ship 2 relative to the heading of ship 1, positive = starboard | 201 / 136 / 136 |
| 44 | GET_OBJ_ANGLE_TO_PT | 4115d2 | 1 ship, 2 x, 3 z | -180..180 / 360 | same to a point | 201 / 0 / 0 |
| 46 | GET_CONTACT_INFO | 4116b9 | 1 contact index | index / -1 | MyContactId, Range (XZ), Type, TargetId of an entry of the last RANGE_SORT; not in there: only Type | 584 / 135 / 534 |
| 47 | MOVE_TO_OFFBORE_PT | 411165 | 1 ship, 2 bearing, 3 distance | as 37; 0 no ship | TargetX/Z = point at the bearing relative to that ship's heading, inside the map, then MOVE_TO_COORD | 201 / 133 / 133 |
| 48 | GET_COORD | 4116e5 | 1 object | 1 / 0 | out: 5 x, 6 z (-99999 when missing) | 1006 / 156 / 580 |
| 50 | PLAY_AUDIO | 4118be | 1-6 ids | - | played one after the other; string id < 0x641 = its voice, 0x15xx = effect. Scripts end the list with -1 but the engine only skips it, so old values in the later parameters count when their string has a voice | 246 / 70 / 242 |
| 51 | SET_FIRE_RULE | 41196c | cell FireRule | - | 0 hold, 1 at will, 2 on MARK, 3 alpha strike, 4 in sight; other values ignored | 1753 / 144 / 1438 |
| 52 | DAMAGE_SHIP | 4119aa | 1 ship, 2 section, 3 damage | - | section 0 command, 1 hull, 2 / 3 engines | 402 / 0 / 0 |
| 53 | SET_MISSION_STATUS | 411a1f | 1 status | - | 1 failed, 2 aborted, 3 complete | 55 / 54 / 54 |
| 54 | HALT | 411b3a | - | - | State = 1, desired speed 0, no turning | 438 / 133 / 171 |
| 55 | SET_OBJECTIVE | 411a45 | 1 slot 0-9, 2 string, 3 status, 4 credits, 5 type | - | status 0 none, 1 incomplete, 2 success, 3 failed; type 0 = primary | 165 / 55 / 163 |
| 56 | DISPLAY_MESSAGE | 411a97 | 1 string, 2 x, 3 y, 4 font | - | shown 900 + 7 x length ticks, last 10; parameter 5 (duration) is ignored | 270 / 57 / 69 |
| 57 | FORE_WEAPONS_READY | 411b60 | - | 1 / 0 | all working fore / aft weapons charged | 146 / 133 / 133 |
| 58 | GET_OBJ_INFO | 411760 | 1 object | (int) size / 0 | out: 2 better shield half as 0..1 of the maximum of both, 3 / 4 screen x, y, 5 x, 6 z | 900 / 142 / 406 |
| 59 | GET_PT_OFFSET_FROM_PT | 411c0e | cells InputX/Z, ParamAngle, ParamDist | 1 | OutputX/Z, absolute bearing, pulled onto the map circle | 201 / 134 / 134 |
| 61 | ATAN | 41080d | 1 | degrees |  | 603 / 134 / 402 |
| 62 | GET_ALERT_STATUS | 411c69 | - | 0-3 | alert of the caller | 292 / 1 / 1 |
| 63 | SET_ALERT_STATUS | 411c7e | cell AlertStage | - | only power matters: 3 = power off (shields down, uncloak, stop, undock, 120 ticks locked), leaving 3 = power up | 440 / 141 / 145 |
| 65 | GET_MOD | 4109e5 | 1, 2 | (int) 1 % (int) 2 | sign of the first; second 0 returns the first | 201 / 133 / 133 |
| 66 | GET_TARGET | 410a58 | 1 ship | its TargetId / -1 |  | 146 / 136 / 136 |
| 67 | SET_STATUS | 41133a | 1 object, 2 status | status / -4 | ship: writes its ShipStatus cell; 2 and -2 hide the object, everything else shows it | 417 / 78 / 89 |
| 68 | SENSOR_SWEEP | 411e0f | - | 1 / 0 | when visibility bit 0x80000 allows it | 294 / 132 / 161 |
| 69 | GET_INTEGER | 410a3a | 1 | truncated |  | 201 / 0 / 0 |
| 70 | TRANSPORT_TO | 411e40 | 1 crew type, 2 object, 3 count | 1 / 0 | starts beaming; missing object cancels a running transport | 592 / 133 / 407 |
| 71 | GET_CREW_COUNT | 411fa6 | 1 object, 2 crew type, 3 team | count / -1 | type 5 bridge, 6 repair, 7 security, -1 all; team -1 all | 463 / 137 / 424 |
| 72 | RANGE_SORT_MY_CONTACTS | 411686 | 1 range, 2 = 1 from point 3 x, 4 z | - | contact indices by XZ distance into MyContactIndexOrderAscRange (max. 81), number in MyContactedNum | 146 / 135 / 135 |
| 73 | HIDE_OBJECT | 4113d5 | 1 object, 2 hide | 1 / 0 | state bit 0x4000 | 402 / 11 / 15 |
| 74 | MOVE_OBJECT | 41146b | 1 object, 2-4 position | 1 / 0 |  | 201 / 3 / 3 |
| 76 | REMOVE_COMPONENT_ON_SHIP | 4121b0 | 1 ship, 2 component, 3 count, 4 = 1 by index, 5 team | - | removes up to count of the type; crews (5-7) only of the team; team outside 0-7 = ship's | 201 / 8 / 8 |
| 77 | CLOAK_OBJECT | 4123ca | 1 ship | 1 / 0 | takes 210 ticks, target lost | 292 / 144 / 277 |
| 78 | DECLOAK_OBJECT | 4123f1 | 1 ship | 1 / 0 |  | 292 / 144 / 277 |
| 80 | MARK | 411997 | - | - | fire order for fire rules 2 and 3 | 438 / 133 / 399 |
| 81 | GET_SHIP_SPEED | 411b82 | 1 ship | +0x7bb / -1 | out: 2 desired speed, 3 +0x39c, 4 can warp | 201 / 11 / 11 |
| 82 | ADD_COMPONENT_TO_OBJECT | 4122a5 | 1 object, 2 component, 3 = 1 by index, 4 team, 5 count, 6 check space | - | by type: first component of that type for the race of the ship / team | 402 / 57 / 60 |
| 83 | SHIP_HAS_WPN_LOS_TO_TARG | 41243f | 1 ship | 1 / 0 | no planet and no friend between it and its target | 146 / 133 / 133 |
| 85 | ADJUST_SHIELDS | 4106a5 | 1 up, 2 = 1 even, 3 = 1 fore / 2 aft, 4 = 1 reinforce | - | up / down like SHIELD; share of the front half 0.5 / 0.75 / 0.25; 4 sets +0x2a4 | 146 / 137 / 137 |
| 86 | NEW_MARKER | 411ce0 | 1 type, 2-4 position | id / -1 | first free id from 101; when the object table is full the call costs nothing and ReturnVal stays | 203 / 2 / 2 |
| 87 | CHANGE_MARKER | 411dd7 | 1 object, 2 type | - | -1 hides | 216 / 5 / 15 |
| 89 | DOCK_SHIP1_TO_SHIP2 | 4124e3 | 1 ship, 2 ship | 1 / 0 | a ship that is docking is released instead | 148 / 2 / 2 |
| 90 | GET_DOCK_STATUS_OF_SHIP | 412562 | 1 ship | 0-4 | 0 none, 1 en route, 2 automatic, 3 waits for a ship, 4 receives one | 146 / 0 / 0 |
| 92 | DISPLAY_TIME | 411ae9 | 1 = 1 on, 2 limit in ticks | - | mission clock | 55 / 0 / 0 |
| 93 | GET_PLANET_TEAM | 41262f | 1 planet | team / -2 |  | 201 / 2 / 2 |
| 94 | SPAWN_MINEFIELD | 41215b | 1-3 position, 4 count, 5 radius, 6 | id |  | 146 / 0 / 0 |
| 95 | GET_COMPONENT_COUNT | 41206a | 1 object, 2 = 1 by index, 3 component | count / 0 | on intact sections | 348 / 137 / 140 |
| 96 | GET_OBJECT_TEAM | 412667 | 1 object | team / -1 | ships and planets | 365 / 154 / 243 |
| 97 | SET_RESPAWN_OPTIONS | 412771 | 1 bits, 2 on | - | 1 players, 2 last ship of players, 4 NPCs, 8 OWPs, 16 in docks, 32 bases | 21 / 21 / 21 |
| 98 | GET_BATTLEVALUE | 412822 | 1 ship | sum | values of all working weapons | 2 / 1 / 2 |
| 99 | TRANSPORT_FROM | 411efa | 1 crew type, 2 object, 3 count | 1 / 0 |  | 3 / 3 / 3 |
| 100 | GET_OBJCATEGORY | 41285c | 1 object | -1..4 | 0 ship, 1 star base, 2 space dock, 3 weapon platform, 4 sensor array | 405 / 5 / 7 |
| 101 | ACTIVATE_SCORE | 41294d | - | - | shows the scores | 19 / 19 / 19 |
| 102 | SET_SCORE | 412957 | 1 team, 2 score | - |  | 19 / 19 / 19 |
| 106 | FIND_OBJECT_WITH_COMP | 41297b | 1 component index | id / -1 | last ship that has it, else last planet | 6 / 6 / 6 |
| 107 | GET_PLAYER_KILLS | 412a40 | 1 team | kills / -1 |  | 4 / 4 / 4 |
| 108 | GET_VICTORY_POINTS | 412aa8 | - | goal | table 0x4e0068 by game mode and chosen option | 21 / 21 / 21 |
| 109 | GET_PLAYER_STATUS | 412ac0 | 1 team | 0-4 | 0 not used, 1 closed, 2 computer, 3 player, 4 dead | 55 / 0 / 0 |
| 110 | PLAY_RAND_AUDIO | 411913 | 1-6 ids | - | one of the ids > 0 | 10 / 5 / 10 |
| 112 | GET_NTH_TEAM_OBJECT | 4126d6 | 1 n (from 1), 2 team | id / -1 | ships and planets in list order | 3 / 3 / 3 |
| 113 | GET_PLAYER_TEAM | 412ae6 | - | team | local player | 55 / 55 / 55 |
| 114 | SET_SELFDESTRUCT_OPTIONS | 4127b4 | 1 bits, 2 on | - | 1 all ships, 2 bases: blow up instead of being captured | 5 / 5 / 5 |
| 115 | SET_COMBAT_SPEEDUP | 4127f7 | 1 on | - |  | 5 / 5 / 5 |

SHIELD 3 is in no POD but part of ADJUST_SHIELDS and implemented. In the exe but in no POD, not implemented (the runtime throws): 2 BRAKE, 4 TURN, 13 TURNDONE, 14 RANGE,
22 TARGETVALID, 23-26 TURNHORIZ, TURNVERT, SIDETHRUST, VERTTHRUST, 27 RELANGLE, 34 RANGETO, 35 RELPOS, 64 DEBUGPAUSE, 75 CHART_OBJECT_FOR_TEAM,
79 IS_OBJECT_CLOAKED, 88 GO_EVASIVE, 91 STOP_AND_CLEAR_ORDER, 111 GET_PLAYER_CLASSKILLS, 116 MAKE_TEAMS_ENEMIES. Empty in the exe: all other numbers below 117.

Player order codes of DOORDER (0x4813b0): 1 speed, 2 full impulse, 3 warp, 6 attack, 7 guard, 9 dock, 10-12 move, 14 stop, 15 shields, 16 fire rule,
17 turn, 18 (0x45a7f0, guess: warp or tractor), 19 sweep, 20 transport target, 21-24 crews, 25 tactic, 26 PursuitRange, 27 AimAtSystem, 28 alert, 29 shield split,
30 cloak, 31 / 32 weapon groups, 33 reinforce shields, 34 evasive. 35 and 36 were not analysed.

## Layouts and missions

`MissionLayout` reads the 42 layouts of group 2 and `rs/missions/*.lay`. The number of objects in the header is wrong in some files (the engine ignores it).

Some object ids are used twice: planets in F4, F5, D18 and **two weapon platforms with id 115 in F6**. In the original both exist, lookups by id find the
last one. `ScriptRuntime` has one brain per id, so the simulation must give the first of them a free id.

| | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |
|---|---|---|---|---|---|---|---|---|---|---|
| Federation layout | F1 | F3 | F5 | F2 | F6 | F4 | F8 | F7 | F9 | F10 |
| entry in group 2 / briefing in group 4 | 0 / 12 | 2 / 14 | 4 / 16 | 1 / 13 | 5 / 17 | 3 / 15 | 7 / 19 | 6 / 18 | 8 / 20 | 9 / 11 |
| Dominion layout | D11 | D14 | D13 | D15 | D16 | D17 | D18 | D19 | D12 | D20 |
| entry in group 2 / briefing in group 4 | 10 / 0 | 13 / 3 | 12 / 2 | 14 / 4 | 15 / 5 | 16 / 6 | 17 / 7 | 18 / 8 | 11 / 1 | 19 / 9 |

From the table 0x4c9870 (campaigns: read from the exe, `Strings.Campaigns`; the rest: `MissionTable`). Multiplayer: free for all 20-23, conquest 24-28, domination 29-33, founder 34-38, platforms 39, DS9 40, all with briefing 10.
Custom missions: `rs/missions/CustomN.lay` with `rs/Briefings/CustomN.txt`.
