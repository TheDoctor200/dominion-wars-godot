using System.Numerics;
using DW.Formats;

namespace DW.Sim;

/// <summary>One thing that happened during a tick. Other = the second ship involved (shooter, target, dock, captor).</summary>
public readonly record struct SimEvent(SimEventType Type, int Tick, Ship? Ship, Ship? Other, Vector3 Pos, float Value, Component? Component, Shot? Shot);

/// <summary>A beam bolt or torpedo in flight (object kind 3).</summary>
public sealed class Shot
{
    public int Id { get; init; }
    public required Weapon Weapon { get; init; }
    public required ComponentDef Def { get; init; }
    public required Ship Source { get; init; }
    public Ship? Target;            // what it was fired at; null once a torpedo flies straight
    public bool Hits;               // decided at launch (0x40b9d0)
    public int AimedSection;
    public AimAt AimAt;
    public Vector3 AimPoint;        // beams: where a miss goes; torpedoes: point on the target they home in on, ship-local
    public Vector3 Pos, PrevPos, Velocity;
    public Vector3 Origin;          // beams: the muzzle this tick
    public float Length;            // beams: distance travelled from the muzzle
    public int Age;
    public bool Ended;
    /// <summary>A line from the muzzle to its tip. Pulse phasers and disruptor cannons sit among the beams but fly like torpedoes (table 0x4020c4).</summary>
    public bool IsBeam => Def.IsBeam && !IsPulse;
    public bool IsPulse => Def.Type is CompType.PulsePhaser or CompType.KlingonDisruptorCannon;
}

/// <summary>Planets, asteroids, asteroid fields, nebulae, mines, debris (object kind 1, updated by 0x489b00).</summary>
public sealed class MapObject
{
    public int Id { get; init; }
    public MapObjectKind Kind { get; init; }
    public Vector3 Pos;
    public float Radius;
    public float Spread = 5000;     // asteroid field / minefield radius, 0x489d20
    public float Yaw, Spin;
    public int NebulaType;          // 0x32..0x39
    // looks
    public int MeshId;
    public float Scale = 1;
    public Vector3 Rotation;
    public int Flags;               // of the layout: 1 turns, 4 atmosphere
    public MapObject? Parent;       // field an asteroid or mine belongs to
    /// <summary>Things that destroy a ship on contact and block fire: 0x48dbd0, 0x40cf00.</summary>
    public bool IsSolid => Kind is MapObjectKind.Asteroid or MapObjectKind.Planet or MapObjectKind.Debris or MapObjectKind.Mine;

    /// <summary>0x45d160.</summary>
    public NebulaEffect Effect => NebulaType switch
    {
        0x33 => (NebulaEffect)0x787,
        0x34 => (NebulaEffect)0x40a,
        0x35 => (NebulaEffect)0x5c,
        >= 0x36 and <= 0x39 => NebulaEffect.None,
        _ => (NebulaEffect)0xc67,
    };
}
