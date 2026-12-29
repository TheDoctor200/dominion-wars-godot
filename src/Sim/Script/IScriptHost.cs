using System;
using System.Collections.Generic;

namespace DW.Sim.Script;

public enum ObjectClass { Planet = 1, Ship = 2, Light = 12, Marker = 14 }

/// <summary>Object state word (+0x10).</summary>
[Flags]
public enum ObjectState
{
    Exists = 1, Removed = 8,
    /// <summary>Hidden or withdrawn: not simulated for others, but its script runs.</summary>
    Hidden = 0x4000,
    /// <summary>0x10000 wreck of a station that stays (0x4869d0), 0x20000 drifting, 0x40000 gone (0x4806f0).</summary>
    DeadMask = 0x70000,
}

/// <summary>Per team visibility word of an object (+0x38 + team * 8).</summary>
[Flags]
public enum Visibility
{
    None = 0, Warp = 1, Energy = 4, Sweep = 8, Visual = 0x10, Targetable = 0x400, Charted = 0x8000, Visual2 = 0x10000,
    /// <summary>Own ship may start a sensor sweep.</summary>
    CanSweep = 0x80000,
    /// <summary>Own ship is operational; its script only runs then.</summary>
    Operational = 0x100000,
}

/// <summary>What the script engine asks about any object. Angles in degrees, positions in world units (map centre 500000).</summary>
/// <param name="Flags">+0x4; bits 2, 4, 8 decide which ships see each other in contact lists (0x499800).</param>
/// <param name="Type">+0x234, object type number of the layout.</param>
/// <param name="ScreenX">+0x1d4, projected position; used by the debug prints only.</param>
public readonly record struct ScriptObject(ObjectClass Class, ObjectState State, int Flags, int Team, int Type,
    float X, float Y, float Z, float Heading, float Size, int ScreenX = 0, int ScreenY = 0);

/// <summary>Ship values copied into the script memory before every run (0x412f50), plus what decides whether and how long it runs.</summary>
public struct ScriptShip
{
    public float VelocityX, VelocityY, VelocityZ;   // +0x9c.. units per tick
    public float AbsoluteSpeed, FacingSpeed;        // +0x414, +0x418
    public float ShieldFore, ShieldAft, ShieldMax;  // +0x294, +0x298, +0x28c
    public float Hull, HullMax;                     // sums over all sections
    public bool ShieldsUp;                          // +0x2a8
    public int Brake, Cloak;                        // +0x454, +0x47e
    public int LastHitBy, TimeLastHit;              // +0x45c object id, +0x458 tick
    public float MaxWeaponRange, BestWeaponRange;   // 0x40ad20, 0x40ad80
    public float VisualRange, SensorRange;          // +0x30c, +0x310
    public int DockingWith;                         // +0x8c4 object id, 0 = none
    public float MaxImpulse;                        // ship type +0x64
    public float BattleValue;                       // ship type +0x24
    public int Alert;                               // +0x248: 0 red, 1 yellow, 2 stand down, 3 power off
    public bool PowerLocked;                        // 0x480f60 == 0: +0x3cc not reached yet, no power-up
    public bool SweepActive;                        // +0x318
    public bool BridgeCrewed;                       // +0x3c4: has bridge crew or needs none
    public int DisabledTicks;                       // +0x470
}

/// <summary>
/// World side of the script intrinsics. One method per intrinsic that needs the simulation; everything that follows from
/// object data alone is done in <see cref="ScriptRuntime"/> (docs/SCRIPTS.md lists all). "ship" is the calling ship, ids are
/// object ids (0..2000), teams 0..7, times ticks of 1/60 s. Addresses are the case labels in the handler 0x410530 of ds9dw.exe.
/// </summary>
public interface IScriptHost
{
    // --- world queries used by many intrinsics

    /// <summary>Game tick, 0xa36e4c.</summary>
    int Tick { get; }
    /// <summary>Cell NumPlayerControl, 0xa35bf8.</summary>
    int PlayerControlledShips { get; }
    /// <summary>GET_PLAYER_TEAM (0x412ae6): team of the local player.</summary>
    int LocalTeam { get; }
    /// <summary>Map radius in world units: layout bounds in km * 1000 (0x5f83d8).</summary>
    float MapRadius { get; }
    /// <summary>Ids of all objects in object table order (0x763218); that order numbers contacts and GET_NTH_TEAM_OBJECT.</summary>
    IReadOnlyList<int> Objects { get; }
    /// <summary>False for an id without object (table 0x7612d0).</summary>
    bool TryGetObject(int id, out ScriptObject o);
    ScriptShip GetShip(int id);
    Visibility GetVisibility(int team, int id);
    /// <summary>Whether <paramref name="team"/> has <paramref name="other"/> as enemy (0x5f8030); not necessarily symmetric.</summary>
    bool IsEnemy(int team, int other);
    /// <summary>Captain record +0x2c..+0x50 of the ship's captain: cells CaptainTraits.</summary>
    IReadOnlyList<float> CaptainTraits(int ship);

    // --- changes made by the engine around intrinsics

    /// <summary>The ship's target (+0x434) changed to the object, -1 = none. Clears +0x2e8 and +0x2ec.</summary>
    void SetTarget(int ship, int target);
    /// <summary>0x413860: desired speed 0, no turning. When the target got lost.</summary>
    void StopShip(int ship);
    /// <summary>0x480f80: power on, desired speed = full impulse, alert red, shields up unless cloaked.</summary>
    void PowerUp(int ship);

    // --- ship control (calling ship only)

    /// <summary>SHIELD 3 (0x41065a). Raising does nothing on a cloaked ship; the runtime has checked that.</summary>
    void SetShields(int ship, bool up);
    /// <summary>ADJUST_SHIELDS 85 (0x4106a5, 0x483aa0): redistribute the current total, front gets this share (0.5, 0.75, 0.25).</summary>
    void SplitShields(int ship, float foreShare);
    /// <summary>ADJUST_SHIELDS with Param4 = 1: sets +0x2a4: shields recharge half as fast again, weapons at half speed (0x483ad0, 0x49c430).</summary>
    void ReinforceShields(int ship);
    /// <summary>SELFDESTRUCT 21 (0x41087b, 0x487070): ship dies; others within 7 ship radii take hull sum * (1 - distance / radius).</summary>
    void SelfDestruct(int ship);
    /// <summary>MOVE_TO_COORD 37 (0x411204, 0x40ab90). speed is final (world units per tick). Nothing to plan when already within
    /// sqrt(radius² + 500²); otherwise plan the path around planets and set State = 11.</summary>
    void MoveTo(int ship, float x, float z, float speed);
    /// <summary>Warp speed of the ship type (+0x6c), for speed flag 6901.</summary>
    float WarpSpeed(int ship);
    /// <summary>ATTACK_INIT 38 (0x411051), target present: approach to attackRange, State = 10. Desired speed = attackSpeed limited to 1.5..full impulse; player ships keep theirs.</summary>
    void AttackInit(int ship, int target, float attackRange, float attackSpeed);
    /// <summary>HALT 54 (0x411b3a, 0x40ace0): desired speed 0, stop turning and path following. State = 1 is already set.</summary>
    void Halt(int ship);
    /// <summary>SET_FIRE_RULE 51 (0x41196c): 0 hold, 1 at will, 2 on MARK, 3 alpha strike, 4 in sight.</summary>
    void SetFireRule(int ship, int rule);
    /// <summary>MARK 80 (0x411997): fire order for rules 2 and 3 (+0x2d4 = 1).</summary>
    void Mark(int ship);
    /// <summary>FORE_WEAPONS_READY 57 (0x411b60, 0x49a9b0): all working fore/aft weapons are charged.</summary>
    bool ForeWeaponsReady(int ship);
    /// <summary>SET_ALERT_STATUS 63 (0x411c7e) on a powered-off ship with another stage: power up, then this alert.</summary>
    void SetAlert(int ship, int alert);
    /// <summary>SET_ALERT_STATUS 3 (0x481010): power off: shields down, uncloak, stop, undock, no power-up for 120 ticks.</summary>
    void PowerDown(int ship);
    /// <summary>SENSOR_SWEEP 68 (0x411e0f): start a sweep. The runtime has checked <see cref="Visibility.CanSweep"/>.</summary>
    void SensorSweep(int ship);
    /// <summary>TRANSPORT_TO 70 (0x411e40): beam count crews of the type (5 bridge, 6 repair, 7 security, -1 any) to the object. False = not possible (range, shields, visibility).</summary>
    bool TransportTo(int ship, int target, int crewType, int count);
    /// <summary>TRANSPORT_FROM 99 (0x411efa): beam own crews back from the object.</summary>
    bool TransportFrom(int ship, int target, int crewType, int count);
    /// <summary>Transport calls without valid target (0x496170): cancel the running transport.</summary>
    void CancelTransport(int ship);
    /// <summary>GETORDER 29 (0x410f19, 0x4812f0): take the next of the 5 queued player orders as current, return its code, 0 = none. Only psb.pod.</summary>
    int NextOrder(int ship);
    /// <summary>DOORDER 30 (0x410f3a, 0x4813b0): execute the current player order; writes State, TargetId, GetToSpeed... cells. Only psb.pod.</summary>
    void DoOrder(int ship);

    // --- objects by id (existence and class are checked by the runtime)

    /// <summary>HIDE_OBJECT 73 (0x4113d5), SET_STATUS 67 (0x41133a): set or clear <see cref="ObjectState.Hidden"/>.</summary>
    void SetHidden(int id, bool hidden);
    /// <summary>MOVE_OBJECT 74 (0x41146b): set the position, nothing else.</summary>
    void MoveObject(int id, float x, float y, float z);
    /// <summary>GET_CREW_COUNT 71 (0x411fa6, 0x425ec0): crews on ship or planet; type -1 = all, team -1 = all.</summary>
    int CrewCount(int id, int crewType, int team);
    /// <summary>GET_COMPONENT_COUNT 95 (0x41206a, 0x485590): components on intact sections; value is the CT_* type or, with byIndex, the component table index.</summary>
    int ComponentCount(int id, bool byIndex, int value);
    /// <summary>ADD_COMPONENT_TO_OBJECT 82 (0x4122a5): type: first table entry of the type for the ship's or team's race. team -1 (own) and 0..7 for crews.</summary>
    void AddComponent(int id, int component, bool byIndex, int team, int count, bool checkSpace);
    /// <summary>REMOVE_COMPONENT_ON_SHIP 76 (0x4121b0): remove up to count components of the type (byIndex: of that table entry's type); crews 5..7 only of the team.</summary>
    void RemoveComponent(int ship, int component, bool byIndex, int count, int team);
    /// <summary>CLOAK_OBJECT 77 (0x41c160): start cloaking (210 ticks). False when the ship cannot.</summary>
    bool Cloak(int ship);
    /// <summary>DECLOAK_OBJECT 78 (0x41c090).</summary>
    bool Decloak(int ship);
    /// <summary>SHIP_HAS_WPN_LOS_TO_TARG 83 (0x41243f): has a target and no planet (0x40cf00) or friendly ship (0x40d080) is in between.</summary>
    bool HasLineOfFire(int ship);
    /// <summary>GET_SHIP_SPEED 81 (0x411b82): returns +0x7bb; desired +0x41c, third value +0x39c, whether warp is possible.</summary>
    float ShipSpeed(int ship, out float desired, out float value39c, out bool canWarp);
    /// <summary>DOCK_SHIP1_TO_SHIP2 89 (0x4124e3): a ship already docking is released (false); else start docking.</summary>
    bool Dock(int ship, int target);
    /// <summary>GET_DOCK_STATUS_OF_SHIP 90 (0x412562): 0 none, 1 en route, 2 auto docking, 3 awaiting a ship, 4 receiving a ship.</summary>
    int DockStatus(int ship);
    /// <summary>DAMAGE_SHIP 52 (0x4119aa): damage to section 0 command, 1 hull, 2 / 3 engines; may destroy the ship.</summary>
    void DamageShip(int ship, int section, float damage);
    /// <summary>GET_BATTLEVALUE 98 (0x412822, 0x49abb0): sum of the values of all working weapons.</summary>
    float WeaponValue(int ship);
    /// <summary>NEW_MARKER 86 (0x411ce0): marker type MT_* at the position (Size 1, visible to all). Id of the new object, -1 = no free id, null = table full.</summary>
    int? NewMarker(int type, int x, int y, int z);
    /// <summary>CHANGE_MARKER 87 (0x411dd7): type MT_*, -1 = hide.</summary>
    void ChangeMarker(int id, int type);
    /// <summary>SPAWN_MINEFIELD 94 (0x41215b): id of the new field.</summary>
    int SpawnMinefield(float x, float y, float z, int count, int radius, int param6);

    // --- mission, user interface

    /// <summary>SET_MISSION_STATUS 53 (0x411a1f): 1 failed, 2 aborted, 3 complete; ends the mission.</summary>
    void SetMissionStatus(int status);
    /// <summary>SET_OBJECTIVE 55 (0x411a45, 0x474f70): slot 0..9, string table id, status 0 none, 1 incomplete, 2 success, 3 failed, credits, type 0 = primary (must be done to win).</summary>
    void SetObjective(int slot, int textId, int status, int credits, int type);
    /// <summary>DISPLAY_MESSAGE 56 (0x411a97, 0x494ee0): string table id at screen x, y in the font (DISPLAY_MESSAGE's fifth parameter, a duration, is ignored). Stays 900 + 7 * length ticks, at most 10.</summary>
    void DisplayMessage(int textId, int x, int y, int font);
    /// <summary>DISPLAY_TIME 92 (0x411ae9): mission clock counting to limit ticks; null hides it.</summary>
    void DisplayTime(int? limit);
    /// <summary>PLAY_AUDIO 50 (0x4118be, 0x454fe0): play the ids after each other: string table id &lt; 0x641 = its voice, 0x15xx = effect; negative ids and strings without voice are skipped, not the end.</summary>
    void PlayAudio(ReadOnlySpan<int> ids);
    /// <summary>PLAY_RAND_AUDIO 110 (0x411913, 0x4557f0): play one of the ids &gt; 0.</summary>
    void PlayRandomAudio(ReadOnlySpan<int> ids);
    /// <summary>PRINT 28 (0x410e49): debug number on the screen, drawn for this frame.</summary>
    void Print(float value, int x, int y);
    /// <summary>SET_RESPAWN_OPTIONS 97 (0x412771): RESPAWN_* bits 1 players, 2 players' last ship, 4 NPCs, 8 OWPs, 16 in docks, 32 bases.</summary>
    void SetRespawnOptions(int bits, bool on);
    /// <summary>SET_SELFDESTRUCT_OPTIONS 114 (0x4127b4): 1 = every ship, 2 = bases blow up on capture (0x424db0).</summary>
    void SetSelfDestructOptions(int bits, bool on);
    /// <summary>SET_COMBAT_SPEEDUP 115 (0x4127f7).</summary>
    void SetCombatSpeedup(bool on);
    /// <summary>ACTIVATE_SCORE 101 (0x41294d, 0x437d00): show the team scores.</summary>
    void ActivateScore();
    /// <summary>SET_SCORE 102 (0x412957).</summary>
    void SetScore(int team, int score);
    /// <summary>GET_PLAYER_KILLS 107 (0x412a40).</summary>
    int PlayerKills(int team);
    /// <summary>GET_VICTORY_POINTS 108 (0x412aa8, 0x45d500): goal chosen in the game setup, table 0x4e0068 by game mode.</summary>
    int VictoryPoints { get; }
    /// <summary>GET_PLAYER_STATUS 109 (0x412ac0): 0 not used, 1 closed, 2 computer, 3 player, 4 dead.</summary>
    int PlayerStatus(int team);
}
