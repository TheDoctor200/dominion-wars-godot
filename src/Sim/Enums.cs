using System;

namespace DW.Sim;

/// <summary>Order codes as the order handler 0x4813b0 reads them (the O_* constants in the PODs are an older numbering).</summary>
public enum OrderCode
{
    None = 0,
    SetSpeed = 1,           // a: speed in class units (0..MaxImpulse, above = warp)
    FullImpulse = 2,
    Warp = 3,
    Attack = 6,             // a: ship id, b: tactic or -1
    Guard = 7,              // a: ship id
    Dock = 9,               // a: ship id
    MoveTo = 10, MoveToFormation = 11, MoveToWay = 12, // a, b, c: x, y, z; d: scatter radius, in a formation the speed to arrive together
    Clear = 14,             // full stop
    ToggleShields = 15,     // a: 0 down
    SetFireMethod = 16,     // a: FireRule
    Rotate = 17,            // a: degrees
    SensorScan = 18,        // a: ship id, scanner screen target only
    SensorSweep = 19,
    SetTransportTarget = 20, // a: ship id
    SelectForTransport = 21, // a: 0 crew / 2 device, b: crew type / device index, c: count (-1 all)
    SelectForRetrieval = 22, // a: 0 crew / else device, b: as above
    CancelTransport = 23,
    DeselectForTransport = 24, // a: 2 device, b: type / index, c: count
    SetTactic = 25,         // a: Tactic (same again = off)
    SetPursuitRange = 26,   // a: range, 0 = own weapon range
    AimAtSystem = 27,       // a: AimAt
    SetAlertStatus = 28,    // a: Alert (PowerOff shuts the ship down)
    SetShieldRatio = 29,    // a: fore share 0..1
    SetCloaking = 30,       // a: 0 off
    TorpedoesOnOff = 31, BeamsOnOff = 32, // a: 0 off
    ReinforceShields = 33,  // a: 0 off
    GoEvasive = 34,
    BeginTransport = 35,
    UseDevice = 36,         // a: device index
}

/// <summary>Values of the State global (0x413450).</summary>
public enum ShipState { Null = 0, Idle = 1, Approaching = 10, Moving = 11, Attacking = 12 }

public enum FireRule { Hold = 0, AtWill = 1, OnMark = 2, Alpha = 3, InSight = 4 }
public enum Tactic { Ranged = 0, Joust = 1, Port = 2, Starboard = 3, Circle = 4, Aft = 5, HitAndRun = 6, Flank = 7, Fore = 8, Commandeer = 9, Bomb = 10 }
public enum AimAt { Ship = 0, Shields = 1, Weapons = 2, Engines = 3, Transporters = 4 }
public enum Alert { Red = 0, Yellow = 1, StandDown = 2, PowerOff = 3 }
public enum ShipStatus { Dead = -4, Disabled = -3, Withdrawn = -2, Critical = -1, Nominal = 0, Dormant = 1, Hidden = 2 }
public enum Section { Command = 0, Hull = 1, LeftEngine = 2, RightEngine = 3 }
public enum DockState { None = 0, Approach = 1, Align = 2, Rotate = 3, MoveIn = 4, Arrived = 5, Docked = 6, Leaving = 7, Release = 8 }
/// <summary>How a ship enters a docking ring (mount facing).</summary>
public enum DockMove { FlyTo = 0, NoseIn = 1, BackIn = 2, Right = 3, Left = 4, HoverUp = 5, HoverDown = 6 }
/// <summary>0x413b10.</summary>
public enum ObjCategory { Other = -1, Ship = 0, Starbase = 1, SpaceDock = 2, WeaponPlatform = 3, Sensor = 4 }
public enum TransportState { Idle = 0, Sending = 1, Retrieving = 2 }

/// <summary>MOD_* ids of devices and commendations (0x484190).</summary>
public enum Mod
{
    RepairTime = 1, Accuracy = 2, LongRangeSensor = 3, VisualRange = 4, CrewDefense = 5, CrewOffense = 6, CrewCombat = 7,
    CrewDamageTaken = 8, AccuracyVsCardassian = 9, AccuracyVsKlingon = 10, AccuracyVsJemHadar = 11, AccuracyVsFederation = 12,
    CombatVsCardassian = 13, CombatVsKlingon = 14, CombatVsJemHadar = 15, CombatVsFederation = 16, WarpSpeed = 17, ImpulseSpeed = 18,
    Acceleration = 19, ShieldRecycle = 20, ShieldHits = 21, ShieldComponentDamage = 22, BeamRange = 23, TorpedoRange = 24,
    RotationSpeed = 25, MedKit = 26, Rifle = 27, DetectCloak = 28, ShipHits = 29, Speed = 30,
}

/// <summary>XP_* ids. ShipDisabled, EvadedHit, ReturnedIntact and TeamRescued have points in the data, but no battle code of the exe gives them
/// (all calls of 0x41b220; ShipDisabled only where a boarded ship ends up without any crew).</summary>
public enum Xp
{
    ShotHit = 0, ComponentDestroyed = 1, ShipDisabled = 2, ShipDestroyed = 3, ShipCaptured = 4, HitTaken = 5, AwayTeamKilled = 6,
    DefendTeamKilled = 7, BoardersKilled = 8, EvadedHit = 9, RepairedComponent = 10, ReturnedIntact = 11, TeamRescued = 12,
    // the exe never gives 9, 11 or 12, and 2 only in a boarding fight nobody survives (callers of 0x41b220)
    FoughtCardassian = 13, FoughtKlingon = 14, FoughtFederation = 15, FoughtJemHadar = 16,
}

/// <summary>What a team knows about an object and may do with it (dword at object+0x38 + team*8).</summary>
[Flags]
public enum Sight : uint
{
    None = 0, WarpSignature = 1, SensorMass = 2, SensorEnergy = 4, Sweeping = 8, Visible = 0x10,
    CanScan = 0x200, CanAttack = 0x400, CanGuard = 0x800, CanTransport = 0x1000, CanTarget = 0x2000, CanWarp = 0x4000,
    Charted = 0x8000, SensorContact = 0x10000, InAsteroid = 0x20000, CanCloak = 0x40000, CanSweep = 0x80000, InControl = 0x100000,
}

/// <summary>Nebula effects (0x45d160, 0x45d200, 0x483d70).</summary>
[Flags]
public enum NebulaEffect
{
    None = 0, ShieldsOff = 1, NoWarp = 2, NoCloak = 4, Damages = 8, VisualTenth = 0x10, VisualThreeQuarter = 0x20, SensorsOff = 0x40,
    SensorsEqualVisual = 0x80, HidesFromSensors = 0x100, SlowImpulse = 0x400, Announced = 0x800,
}

/// <summary>Mission options for ships that return from the dead (SET_RESPAWN_OPTIONS).</summary>
[Flags]
public enum RespawnOptions { None = 0, Players = 1, PlayersLastShip = 2, Npcs = 4, WeaponPlatforms = 8, InDocks = 16, Bases = 32 }

public enum MapObjectKind { AsteroidField = 0, Asteroid = 1, Moon = 2, Planet = 3, Nebula = 4, Debris = 6, Mine = 7 }

public enum SimEventType
{
    WeaponFired, TorpedoLaunched, ShieldHit, HullHit, ProjectileEnded, ComponentDisabled, ComponentRepaired, SectionDestroyed,
    ShipDestroyed, ShipExploded, ShipRemoved, ShipRespawned, ShipDisabled, ShipRestored, ShipCaptured, SelfDestruct, Collision,
    CloakStarted, CloakChanged, ShieldsChanged, WarpEntering, WarpEntered, WarpLeaving, WarpLeft, SweepStarted, SweepEnded,
    TransportStarted, Transported, CrewKilled, DevicePlanted, DeviceUsed, DeviceDetonated, DockingStarted, Docked, Undocked, OrderGiven, NebulaEntered,
}
