using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DW.Formats;
using DW.Sim.Script;

namespace DW.Sim;

public sealed class Team
{
    public int Id { get; init; }
    public string Name = "";
    public Race Race;                        // decides crew combat bonuses against it
    public bool Human;                       // for the respawn rules
    public float Credits;                    // command points for buying ships; battles never change them
    public TeamStats Stats = new();
}

/// <summary>
/// A battle. Tick() advances it by 1/60 s, the original's fixed step (0x494a80). Everything happens in a disc of Radius around
/// (500000, 500000, 500000). The same seed and the same orders give the same battle.
/// </summary>
public sealed class World
{
    public const int TicksPerSecond = 60, MaxTeams = 8;
    public const float Center = 500000;

    public readonly ShipData Data;
    public readonly List<Ship> Ships = [];
    public readonly List<MapObject> Objects = [];
    public readonly List<Shot> Shots = [];
    /// <summary>What happened since the end of the previous tick (orders, spawns) and in this one.</summary>
    public readonly List<SimEvent> Events = [];
    public readonly Team[] Teams = Enumerable.Range(0, MaxTeams).Select(i => new Team { Id = i }).ToArray();
    readonly bool[,] enemy = new bool[MaxTeams, MaxTeams];

    public int TickCount { get; private set; }
    public float Radius = 100000;            // every layout sets it (0x48bce0); this value and the hostilities below only serve tests
    public float Difficulty = 0.5f;          // 0 easy .. 1 hard, only used with a PlayerTeam
    public int PlayerTeam = -1;              // single player: the team the difficulty is about
    public RespawnOptions Respawn;
    public bool SelfDestructOnCapture, BasesSelfDestructOnCapture;
    public bool CombatSpeedup = true;        // 0x4cca94: more rounds in big boarding fights

    internal readonly PathFinder Paths;
    internal int Scatter;                    // 0xa35ef0, spreads ships ordered to the same point
    readonly ScriptRandom random;            // the original's generator; .NET's has no state that can be saved
    internal int LastId;                     // the mission starts it above the layout's ids
    bool ticked;

    public World(ShipData data, int seed = 1)
    {
        Data = data;
        random = new ScriptRandom(~(uint)seed);  // the scripts start with the seed itself
        Paths = new PathFinder(this);
        for (int a = 0; a < MaxTeams; a++) for (int b = 0; b < MaxTeams; b++) enemy[a, b] = a != b;
    }

    internal uint RandomState => random.State;
    internal int Rand(int n) => random.Next(n);               // 0x476d80
    internal float Rand01() => random.NextSingle();           // 0x476e30
    internal float RandSigned() => (Rand01() - Rand01()) / 2;   // 0x476dd0: within +-0.5, near 0 more often
    internal int NextId() => ++LastId;

    public bool IsEnemy(int a, int b) => enemy[a, b];
    /// <summary>One direction only: layouts have teams that attack others without being attacked.</summary>
    public void SetHostile(int attacker, int to, bool value) => enemy[attacker, to] = value;
    public void SetEnemy(int a, int b, bool value) => enemy[a, b] = enemy[b, a] = value;
    /// <summary>A team without enemies: anybody may beam its people away, and who beams people over takes its ships. shortcut: the original asks the layout's first
    /// state (0xa36654), this the present one; matters only if a script turns such a team hostile.</summary>
    internal bool Neutral(int team) { for (int i = 0; i < MaxTeams; i++) if (enemy[team, i]) return false; return true; }
    internal bool EnemyOfPlayer(Ship s) => PlayerTeam >= 0 && enemy[PlayerTeam, s.TeamId];
    /// <summary>The original's difficulty factor 1 + (D - 0.5) * 2 * weight; 1 without a player team.</summary>
    internal float Handicap(float weight) => PlayerTeam < 0 ? 1 : 1 + (Difficulty - 0.5f) * 2 * weight;

    /// <param name="id">object id of the layout, 0 = the next free one</param>
    public Ship AddShip(ShipClass cls, int team, Vector3 pos, float yaw = 0, CaptainDef? captain = null, int id = 0)
    {
        var s = new Ship(this, id > 0 ? id : NextId(), cls, captain, team, pos, yaw);
        Ships.Add(s);
        return s;
    }

    public MapObject AddObject(MapObjectKind kind, Vector3 pos, float radius)
    {
        var o = new MapObject { Id = NextId(), Kind = kind, Pos = pos, Radius = radius };
        Objects.Add(o);
        return o;
    }

    /// <summary>0x45cc90 types 0x32..0x35 have effects.</summary>
    public MapObject AddNebula(Vector3 pos, int type, float radius = 25000)
    {
        var n = AddObject(MapObjectKind.Nebula, pos, radius);
        n.NebulaType = type;
        return n;
    }

    /// <summary>A field of asteroids or mines spread at random, 0x489d20.</summary>
    public MapObject AddField(Vector3 pos, int count = 10, float spread = 5000, float rockRadius = 500, bool mines = false)
    {
        var field = AddObject(MapObjectKind.AsteroidField, pos, spread);
        field.Spread = spread;
        for (int i = 0; i < count; i++)
        {
            float a = Rand01() * MathF.Tau, r = Rand01() * spread;
            Objects.Add(new MapObject
            {
                Id = NextId(), Kind = mines ? MapObjectKind.Mine : MapObjectKind.Asteroid, Parent = field, Radius = rockRadius,
                Pos = pos + new Vector3(MathF.Sin(a) * r, RandSigned() * 1000, MathF.Cos(a) * r), Spin = RandSigned() * 0.1f, // guess: spin, cosmetic
            });
        }
        return field;
    }

    public Ship? ShipById(int id) => Ships.Find(s => s.Id == id) ?? Grounds.Find(s => s.Id == id);

    /// <summary>What stands on planets. A garrison follows the rules of a ship's crew (0x425160, 0x4959e0 treat both alike), so it is a
    /// ship without hull parts that takes no part in anything but transports and boarding fights.</summary>
    public readonly List<Ship> Grounds = [];
    /// <param name="landing">planet flag 4: people may beam down</param>
    internal Ship AddGround(int id, int team, Vector3 pos, float radius, bool landing)
    {
        var g = new Ship(this, id, new ShipClass { Size = 1, Radius = radius, Sections = [.. Enumerable.Range(0, 4).Select(_ => new SectionDef(1, 1))] }, null, team, pos, 0) { IsGround = true };
        if (landing) Array.Fill(g.Sight, Sight.CanTransport | Sight.CanScan);
        Grounds.Add(g);
        return g;
    }

    /// <summary>One step in the order of 0x4020f0.</summary>
    public void Tick()
    {
        if (ticked) Events.RemoveRange(0, Math.Min(seen, Events.Count));
        ticked = true;
        TickCount++;
        UpdateSight();
        AssignAttackBearings();
        BeforeShips?.Invoke();
        for (int i = 0; i < Ships.Count; i++) Ships[i].Tick();
        foreach (var g in Grounds) g.TickGround();
        foreach (var o in Objects) o.Yaw = Ship.Wrap360(o.Yaw + o.Spin);
        for (int i = 0; i < Shots.Count; i++) if (Shots[i].IsBeam) TickBeam(Shots[i]);
        for (int i = 0; i < Shots.Count; i++) if (!Shots[i].IsBeam) TickTorpedo(Shots[i]);
        Shots.RemoveAll(s => s.Ended);
        seen = Events.Count;
    }
    /// <summary>Contact lists and mission script: after visibility, before the ships.</summary>
    public Action? BeforeShips;
    int seen;                                // events up to here were readable after the last tick

    /// <summary>Ships ordered as a group arrive side by side, 4000 apart, across the direction of travel, 0x482260. That is all the
    /// original does. Additions: the slots go from left to right as the ships are now, so that their courses do not cross (the original
    /// means to take the nearest ship but compares its z with the slot's x), a slot that is taken moves back along the course, and
    /// everybody flies at the speed that gets them there together.</summary>
    public void MoveFormation(IReadOnlyCollection<Ship> group, Vector3 to)
    {
        var ships = group.Where(s => s.Mobile).ToList();
        if (ships.Count == 0) return;
        var from = ships.Aggregate(Vector3.Zero, (a, s) => a + s.Pos) / ships.Count;
        float h = Ship.Heading(to - from) * Ship.Deg;
        Vector3 ahead = new(MathF.Sin(h), 0, MathF.Cos(h)), across = new(ahead.Z, 0, -ahead.X);
        ships = [.. ships.OrderBy(s => Vector3.Dot(s.Pos - from, across)).ThenBy(s => s.Id)];
        var slots = new List<Vector3>();
        for (int i = 0; i < ships.Count; i++)
        {
            var wanted = to + across * (4000 * (i - (ships.Count - 1) / 2f));
            var slot = Clamp(wanted);
            for (int back = 1; back <= 20 && !(IsFree(slot, group) && slots.TrueForAll(o => Ship.FlatDistance(o, slot) >= 2000)); back++)
                slot = Clamp(wanted - ahead * (1000 * back));
            slots.Add(slot);
        }
        // at warp everybody flies as ordered
        bool together = ships.TrueForAll(s => s.SetSpeed <= s.MaxImpulse);
        float time = ships.Select((s, i) => s.SetSpeed == 0 ? 0 : s.TravelTime(slots[i], s.SetSpeed)).Max();
        for (int i = 0; i < ships.Count; i++)
            ships[i].Order(OrderCode.MoveToFormation, slots[i].X, slots[i].Y, slots[i].Z, together ? ships[i].SpeedToArrive(slots[i], time) : 0);
    }

    /// <summary>0x426d10 and the height limit in 0x480a60.</summary>
    internal Vector3 Clamp(Vector3 p)
    {
        float x = p.X - Center, z = p.Z - Center, d = MathF.Sqrt(x * x + z * z);
        if (d > Radius) { p.X = Center + x * Radius / d; p.Z = Center + z * Radius / d; }
        p.Y = Math.Clamp(p.Y, Center - Radius, Center + Radius);
        return p;
    }

    /// <summary>Distance from a ship to the edge of another, 0x482750.</summary>
    public static float Distance(Ship from, Ship to) => Vector3.Distance(from.Pos, to.Pos) - to.Class.Radius;

    /// <summary>0x48dbd0.</summary>
    internal bool TouchesSolid(Vector3 p, float radius)
    {
        foreach (var o in Objects)
            if (o.IsSolid && Vector3.DistanceSquared(o.Pos, p) < o.Radius * o.Radius + radius * radius) return true;
        return false;
    }

    /// <summary>0x426bd0: a course can be set to places inside the map that no body and no ship is in the way of.</summary>
    public bool CanFlyTo(Vector3 p) => new Vector2(p.X - Center, p.Z - Center).LengthSquared() <= Radius * Radius && IsFree(p, []);
    bool IsFree(Vector3 p, IReadOnlyCollection<Ship> except) => !TouchesSolid(p, 1200)
        && !Ships.Exists(s => !s.Dead && !s.Hidden && !except.Contains(s) && Vector3.DistanceSquared(s.Pos, p) < s.Class.Radius * s.Class.Radius + 100 * 100);

    /// <summary>0x40cf00.</summary>
    internal bool ClearOfRocks(Vector3 a, Vector3 b, float margin)
    {
        foreach (var o in Objects) if (o.IsSolid && SegmentNear(a, b, o.Pos, o.Radius + margin)) return false;
        return true;
    }

    internal static bool SegmentNear(Vector3 a, Vector3 b, Vector3 p, float r)
    {
        var d = b - a;
        float len = d.LengthSquared(), t = len == 0 ? 0 : Math.Clamp(Vector3.Dot(p - a, d) / len, 0, 1);
        return Vector3.DistanceSquared(a + d * t, p) <= r * r;
    }

    /// <summary>Attackers of one ship spread over 32 bearings around it, 0x40bc00.</summary>
    void AssignAttackBearings()
    {
        var taken = new Dictionary<Ship, uint>();
        foreach (var s in Ships)
        {
            if (!s.Alive || s.Target is not { } t) continue;
            uint used = taken.GetValueOrDefault(t);
            int own = (int)MathF.Round(Ship.Wrap360(Ship.Heading(s.Pos - t.Pos)) / 11.25f) & 31;
            for (int i = 0; i <= 16; i++)
            {
                int slot = (used >> ((own + i) & 31) & 1) == 0 ? (own + i) & 31 : (own - i) & 31;
                if ((used >> slot & 1) != 0) continue;
                s.AttackBearing = slot * 11.25f;
                taken[t] = used | 1u << slot;
                break;
            }
        }
    }

    /// <summary>What every team sees of every ship, 0x414210.</summary>
    void UpdateSight()
    {
        foreach (var s in Ships)
        {
            if (s.Dead || s.Hidden) { Array.Clear(s.Sight); continue; }
            for (int t = 0; t < MaxTeams; t++) s.Sight[t] &= Sight.Charted;
            s.UpdateOwnSight();
            foreach (var v in Ships)
                if (v.Alive && v.TeamId != s.TeamId) See(v, s);
            for (int t = 0; t < MaxTeams; t++)
            {
                ref var f = ref s.Sight[t];
                bool known = (f & (Sight.Visible | Sight.SensorContact)) != 0;
                if ((s.CurrentSpeed > 0.001f || s.AmCloaked) && !known) f &= ~Sight.Charted;
                if (s.AtWarp && !s.AmCloaked && !known) f = f & ~(Sight.SensorMass | Sight.SensorEnergy) | Sight.WarpSignature;
                if (s.Sweeping) f |= Sight.Sweeping;
            }
        }
    }

    /// <summary>0x4140a0.</summary>
    void See(Ship viewer, Ship s)
    {
        ref var f = ref s.Sight[viewer.TeamId];
        if ((f & Sight.Visible) != 0 || !viewer.SameSpace(s)) return;
        bool foe = IsEnemy(viewer.TeamId, s.TeamId);
        if (foe && s.AmCloaked && !viewer.DetectCloak) return;
        float d = Distance(viewer, s);
        var allowed = s.Alive ? Sight.CanTransport | Sight.CanTarget | (foe ? Sight.CanAttack : Sight.CanGuard) : Sight.None;
        if (d <= viewer.CurrentVisualRange)
            f = f & ~(Sight.SensorMass | Sight.SensorEnergy | Sight.SensorContact) | Sight.Visible | Sight.Charted | Sight.CanScan | allowed;
        else if ((f & Sight.SensorContact) == 0 && !s.AmCloaked && (s.NebulaFlags & NebulaEffect.HidesFromSensors) == 0 && d <= viewer.CurrentSensorRange)
        {
            if ((f & Sight.Charted) != 0) f = f & ~(Sight.SensorMass | Sight.SensorEnergy) | Sight.SensorContact | Sight.CanScan | allowed;
            else f |= Sight.CanTarget | (s.SystemsOff ? Sight.SensorMass : Sight.SensorEnergy);
        }
    }

    public MapObject? NebulaAt(Vector3 p, float radius)
    {
        foreach (var o in Objects)
            if (o.Kind == MapObjectKind.Nebula && Vector3.DistanceSquared(o.Pos, p) < o.Radius * o.Radius + radius * radius) return o;
        return null;
    }

    /// <summary>0x49c750: the bolt leaves the muzzle and ends when its tip is inside a ship or has reached the point aimed at.
    /// The tip is tested before it moves on, so a fast bolt can skip a section thinner than its step; that is the original's too.</summary>
    void TickBeam(Shot s)
    {
        if (!s.Source.Alive || s.Target is not { Alive: true } t) { End(s); return; }
        s.Origin = s.Source.ToWorld(s.Weapon.Point);
        var goal = s.Hits ? t.SectionCenter(s.AimedSection) : s.AimPoint;
        var hit = BeamHit(s);
        if (hit != null && (hit != t || !s.Hits || hit.SectionHit != s.AimedSection)) goal = s.Pos;
        float distance = Vector3.Distance(s.Origin, goal);
        s.Age++;
        s.Length += s.Def.Speed / 60;
        s.PrevPos = s.Pos;
        if (hit == null && s.Length <= distance && !TouchesSolid(s.Pos, 10)) { s.Pos = s.Origin + (goal - s.Origin) * (s.Length / distance); return; }
        // 0x49ca0c: the bolt is one step + 1 long and used up by what lies behind its goal. So one that strikes something else than it was
        // aimed at (goal = tip) comes to nothing if the shooter closes in on it by more than 1 a tick
        if (s.Length - distance >= s.Def.Speed / 60 + 1) hit = null;
        hit?.TakeShot(s, s.Def.Damage);
        End(s, hit);
    }

    /// <summary>The ship nearest to the shooter that the beam runs through, with SectionHit set, 0x40c060.</summary>
    Ship? BeamHit(Shot s)
    {
        Ship? found = null;
        float best = float.PositiveInfinity;
        foreach (var o in Ships)
        {
            if (!InReach(o, s, s.Origin, s.Pos)) continue;
            float d = Ship.FlatDistance(o.Pos, s.Origin);
            if (d >= best || o.SectionCrossed(s.Origin, s.Pos) is not (>= 0 and var section)) continue;
            (found, best) = (o, d);
            o.SectionHit = section;
        }
        if (found?.Class.Shape is not { } shape) return found;
        // where boxes overlap, the section whose surface is struck first
        Vector3 a = found.ToLocal(s.Origin), b = found.ToLocal(s.Pos);
        float first = float.PositiveInfinity, aimed = float.PositiveInfinity;
        for (int i = 0; i < 4; i++)
        {
            if (found.Sections[i].Destroyed) continue;
            float t = shape.Trace(a, b, i);
            if (t < first) { first = t; found.SectionHit = i; }
            if (i == s.AimedSection) aimed = t;
        }
        if (found == s.Target && s.Hits && aimed - first <= found.Class.SectionTolerance[s.AimedSection]) found.SectionHit = s.AimedSection;
        return found;
    }

    /// <summary>0x49cd00.</summary>
    void TickTorpedo(Shot s)
    {
        float step = s.Def.Speed / 60;
        if (step * s.Age > s.Def.MaxTravel) { End(s); return; }
        s.Age++;
        if (s.Target is { Alive: true } t)
        {
            // 0x40bdd0: aims ahead of a moving target
            var goal = t.ToWorld(s.AimPoint) + t.Vel * (Vector3.Distance(s.Pos, t.Pos) / step);
            float d = Vector3.Distance(goal, s.Pos);
            if (d > 0) s.Velocity = (goal - s.Pos) / d * step;
            if (!s.Hits || d < t.Class.Radius) s.Target = null; // flies straight from here on
        }
        else s.Target = null;
        var next = s.Pos + s.Velocity;
        s.PrevPos = s.Pos;
        if (TorpedoHit(s, next) is { } hit)
        {
            s.Target = hit;
            hit.TakeShot(s, s.Def.Damage);
            End(s, hit);
            return;
        }
        if (TouchesSolid(s.Pos, 10)) { End(s); return; }
        s.Pos = next;
    }

    /// <summary>The first ship in the way of a torpedo's next step, with SectionHit set, 0x40c7a0.</summary>
    Ship? TorpedoHit(Shot s, Vector3 next)
    {
        foreach (var o in Ships)
        {
            if (!InReach(o, s, s.Pos, next) || o.SectionCrossed(s.Pos, next) is not (>= 0 and var section)) continue;
            o.SectionHit = section;
            // the section aimed at counts if its mesh is the first in the list that lies ahead
            if (o == s.Target && section != s.AimedSection && o.Class.Shape is { } shape)
                for (int i = 0; i <= s.AimedSection; i++)
                    if (!o.Sections[i].Destroyed && !float.IsInfinity(shape.Trace(o.ToLocal(s.Pos), o.ToLocal(next), i)))
                    {
                        if (i == s.AimedSection) o.SectionHit = i;
                        break;
                    }
            return o;
        }
        return null;
    }

    static bool InReach(Ship o, Shot s, Vector3 a, Vector3 b)
    {
        if (o == s.Source || !o.StopsShots) return false;
        Vector3 r = new(o.Class.Radius), low = Vector3.Min(a, b) - r, high = Vector3.Max(a, b) + r;
        return Vector3.Clamp(o.Pos, low, high) == o.Pos && o.Crossed(a, b);
    }

    void End(Shot s, Ship? hit = null)
    {
        s.Ended = true;
        Events.Add(new SimEvent(SimEventType.ProjectileEnded, TickCount, s.Source, hit, s.Pos, 0, s.Weapon, s));
    }
}
