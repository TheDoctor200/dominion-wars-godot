using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DW.Formats;
using DW.Sim.Script;

namespace DW.Sim;

/// <summary>A ship the player takes along. Crew = teams of bridge, repair and security crew, null = as the class has them.</summary>
/// <param name="Progress">what the captain has become during the campaign</param>
public sealed record FleetShip(int Class, string Name, int Captain, IReadOnlyList<int> Devices, Roster.Captain? Progress = null);

/// <param name="Status">0 none, 1 incomplete, 2 success, 3 failed</param>
/// <param name="Type">0 = primary</param>
public readonly record struct Objective(int TextId, int Status, int Credits, int Type);

public sealed class MapMarker
{
    public int Id { get; init; }
    /// <summary>MT_*: 1 primary, 2 secondary, 3 special, 4 completed objective, 5 navigation point, 6 exit.</summary>
    public int Type;
    public string Name = "";
    public Vector3 Pos;
    public bool Hidden;
}

/// <summary>
/// A mission in progress: the objects of a layout in a <see cref="World"/>, run by the original's mission script and ship brains.
/// Follows the loader 0x48bce0 and the tick 0x4020f0. Object ids are those of the layout.
/// </summary>
public sealed partial class Battle : IScriptHost
{
    public readonly World World;
    public readonly MissionLayout Layout;
    public readonly ScriptRuntime Scripts;
    public readonly List<MapMarker> Markers = [];
    public readonly Objective[] Objectives = new Objective[10];
    /// <summary>0 running, 1 failed, 2 aborted, 3 complete.</summary>
    public int Status { get; private set; }
    /// <summary>The players' ships in the order of the fleet slots, also the lost ones.</summary>
    public readonly List<Ship> Fleet = [];
    /// <summary>What the scripts said since the owner last cleared them.</summary>
    public readonly List<(int TextId, int X, int Y)> Messages = [];
    public readonly List<int[]> Audio = [];
    public readonly Dictionary<Ship, int> Kills = [];
    /// <summary>Points per team in the bar the skirmish scripts show; null = no bar.</summary>
    public int[]? Scores { get; private set; }

    const int Neutral = 10;
    sealed class Planet { public required MapObject Body; public required MissionLayout.Planet Source; public required Ship Ground; public float Angle; public int Team => Ground.CrewAboard ? Ground.TeamId : Neutral; }

    readonly ShipData data;
    readonly List<int> ids = [];
    readonly Dictionary<int, Ship> ships = [];
    readonly Dictionary<int, Planet> planets = [];
    readonly Dictionary<int, MapMarker> markers = [];
    readonly Dictionary<Ship, string> brains = [];
    readonly SkirmishState? skirmish;
    public SkirmishState? Setup => skirmish;
    Ship? running;                           // its cells are newer than its fields

    /// <param name="fleet">null: custom mission, the layout's own selectable ships of team 0 are the player's</param>
    /// <param name="text">string table</param>
    /// <param name="skirmish">the other teams' ships and who fights whom; the player's ships are still the fleet</param>
    /// <param name="players">network game: the fleets of the human teams, instead of <paramref name="fleet"/></param>
    public Battle(ShipData data, IReadOnlyDictionary<string, Pod> pods, MissionLayout layout, IReadOnlyList<FleetShip>? fleet, Func<int, string> text, int seed = 1, float difficulty = 0.5f, SkirmishState? skirmish = null,
        IReadOnlyDictionary<int, IReadOnlyList<FleetShip>>? players = null)
    {
        this.data = data;
        this.skirmish = skirmish;
        Layout = layout;
        World = new World(data, seed) { Radius = layout.Radius, PlayerTeam = 0, Difficulty = difficulty, LastId = 3000 };
        for (int i = 0; i < World.MaxTeams; i++) World.Teams[i].Human = players?.ContainsKey(i) ?? i == 0;
        if (players != null) (results, endsAt) = (new int[World.MaxTeams], new int[World.MaxTeams]);
        for (int a = 0; a < World.MaxTeams; a++)
            for (int b = 0; b < World.MaxTeams; b++)
                World.SetHostile(a, b, skirmish != null ? Skirmish.Hostile(skirmish, layout, a, b) : a < layout.Teams.Length && b < layout.Teams[a].EnemyOf.Length && layout.Teams[a].EnemyOf[b]);
        for (int i = 0; i < Math.Min(layout.Teams.Length, World.MaxTeams); i++)
            if (skirmish != null && Skirmish.Open(skirmish, layout, i)) World.Teams[i].Race = (Race)skirmish.Slots[i].Race;
            else if (layout.Teams[i].Race >= 0) World.Teams[i].Race = (Race)layout.Teams[i].Race;

        Scripts = new ScriptRuntime(this, pods, (uint)seed);
        Scripts.LoadMission(layout.MissionScript);
        Objectives[0] = new(0x276, 1, 1000, 0);

        var taken = new int[World.MaxTeams];
        for (int i = 0; i < layout.Objects.Count; i++)
        {
            switch (layout.Objects[i])
            {
                case MissionLayout.Ship s: AddShip(s, i, players?.GetValueOrDefault(s.Team) ?? fleet, taken, text); break;
                case MissionLayout.Planet p: AddPlanet(p); break;
                case MissionLayout.Marker m:
                    AddMarker(new MapMarker { Id = m.Id, Type = m.MarkerType, Name = m.NameTextId > 0 ? text(m.NameTextId) : "", Pos = new(m.X, m.Y, m.Z), Hidden = m.Hidden });
                    break;
            }
        }
        Bind();
        Scripts.Start();
    }

    /// <summary>The callbacks, which a saved battle (<see cref="BattleSave"/>) doesn't contain.</summary>
    internal void Bind()
    {
        World.BeforeShips = () => { Scripts.UpdateContacts(); Scripts.TickMission(); };
        foreach (var s in World.Ships) s.Script = RunBrain;
    }

    void AddShip(MissionLayout.Ship s, int index, IReadOnlyList<FleetShip>? fleet, int[] taken, Func<int, string> text)
    {
        if (skirmish != null && Skirmish.Removed(skirmish, Layout, s.Team)) return;
        var cls = data.Classes[s.Type - 0x11];
        bool player = s.Team is >= 0 and < World.MaxTeams && World.Teams[s.Team].Human && cls.Selectable;
        var captain = data.Captains.ElementAtOrDefault(s.Captain);
        string brain = player ? "psb" : s.Brain;
        FleetShip? mine = null;
        if (!player && cls.Selectable && skirmish != null && Skirmish.Open(skirmish, Layout, s.Team))
        {
            // a computer without money keeps the layout's ships
            if (skirmish.Slots[s.Team].Ships.Count == 0) brain = Layout.GameTypes.FirstOrDefault()?.Script is { Length: > 0 } b ? b : brain;
            else fleet = [.. skirmish.Slots[s.Team].Ships.Select(b => new FleetShip(b.Class, text(b.Name), 0, []))];
        }
        else if (!player) fleet = null;
        if (fleet != null)
        {
            mine = fleet.ElementAtOrDefault(taken[s.Team]++);
            if (mine == null) return;
            cls = data.Classes[mine.Class];
            captain = data.Captains[Math.Max(0, mine.Captain)];
            if (mine.Progress is { } p) captain = captain with { Rank = p.Rank, Experience = p.Experience, TacticSkill = p.Tactical, Commendations = p.Abilities };
        }
        // two platforms share an id in F6: the earlier one gets a free one, lookups find the last (docs/SCRIPTS.md)
        bool shared = Layout.Objects.Skip(index + 1).Any(o => o is MissionLayout.Ship && o.Id == s.Id);
        var ship = World.AddShip(cls, s.Team, new(s.X, s.Y, s.Z), s.RotationY, captain, shared ? FreeId() : s.Id);
        ship.Hidden = s.Hidden;
        ship.IsPlayer = player;
        if (mine != null)
        {
            ship.Name = mine.Name;
            foreach (int d in mine.Devices) ship.Install(data.Components[d]);
        }
        else if (s.NameTextId > 0) ship.Name = text(s.NameTextId);
        if (player) Fleet.Add(ship);
        brains[ship] = brain;
        ships[ship.Id] = ship;
        ids.Add(ship.Id);
        Scripts.AttachBrain(ship.Id, brains[ship]);
    }

    // metres per unit of "Planet Object Scale": Object Size / Scale of single asteroids in the retail layouts (0x1e..0x22)
    static readonly float[] RockRadius = [241, 440, 591, 352, 234];

    void AddPlanet(MissionLayout.Planet p)
    {
        Vector3 at = new(p.X, p.Y, p.Z), turn = new(p.RotationX, p.RotationY, p.RotationZ);
        var body = World.AddObject((MapObjectKind)p.Type, at, p.Size);
        body.MeshId = p.MeshId; body.Scale = p.Scale; body.Rotation = turn; body.Flags = p.PlanetFlags; body.Spin = p.RotationSpeed;
        if (body.Kind == MapObjectKind.Nebula) body.NebulaType = p.Subtype;
        if (!planets.ContainsKey(p.Id)) ids.Add(p.Id);
        World.Grounds.RemoveAll(g => g.Id == p.Id);
        planets[p.Id] = new Planet { Body = body, Source = p, Angle = p.RotationX, Ground = World.AddGround(p.Id, 0, at, p.Size, (p.PlanetFlags & 4) != 0) };
        if (body.Kind != MapObjectKind.AsteroidField) return;

        // 0x48a010. guess: .NET's generator, so single rocks lie elsewhere than in the original
        var rnd = new Random(p.Seed);
        float R() => rnd.NextSingle() * 2 - 1;
        for (int i = 0; i < p.Count; i++)
        {
            var dir = Vector3.Normalize(new Vector3(R(), R(), R() + 1e-6f));
            float dist = MathF.Min(rnd.NextSingle() * p.Radius + 4000, p.Radius);
            int kind = rnd.Next(5);
            var place = at + dir * new Vector3(dist, 1000, dist);
            // our rocks are not where the original's are, so keep them off whatever stands in the field
            if (Layout.Objects.Any(o => o is MissionLayout.Ship && Vector3.Distance(place, new(o.X, o.Y, o.Z)) < RockRadius[kind] * p.Scale + data.Classes[o.Type - 0x11].Radius * 1.5f)) continue;
            var rock = World.AddObject(MapObjectKind.Asteroid, place, RockRadius[kind] * p.Scale);
            rock.Parent = body; rock.MeshId = 29 + kind; rock.Scale = p.Scale; rock.Flags = 1; rock.Spin = R() * 0.01f;
            rock.Rotation = new Vector3(rnd.NextSingle(), rnd.NextSingle(), rnd.NextSingle()) * 360;
        }
    }

    void AddMarker(MapMarker m) { Markers.Add(m); markers[m.Id] = m; ids.Add(m.Id); }

    int FreeId()
    {
        for (int i = 101; i <= 2000; i++) if (!ids.Contains(i) && Layout.Objects.All(o => o.Id != i)) return i;
        return 0;
    }

    // ---------------------------------------------------------------- running

    public void Tick()
    {
        World.Tick();
        foreach (var p in planets.Values)
            if (p.Source.Orbits && planets.TryGetValue(p.Source.OrbitParent, out var parent)) // 0x489b00, the angle is in radians
            {
                p.Angle += p.Source.OrbitSpeed;
                p.Body.Pos = parent.Body.Pos + new Vector3(MathF.Sin(p.Angle), 0, MathF.Cos(p.Angle)) * p.Source.OrbitRadius;
            }
        foreach (var p in planets.Values) p.Ground.Pos = p.Body.Pos;
        foreach (var e in World.Events)
            switch (e.Type)
            {
                case SimEventType.ShipDestroyed:
                    Scripts.Cells(e.Ship!.Id).ShipStatus = (int)ShipStatus.Dead;
                    var size = e.Ship.Class.Size;
                    if (e.Other is { } by && World.IsEnemy(by.TeamId, e.Ship.TeamId))
                    {
                        Kills[by] = Kills.GetValueOrDefault(by) + 1;
                        var won = World.Teams[by.TeamId].Stats;
                        won.DestroyedSize += size;                          // 0x49d140
                        if (e.Ship.Category != ObjCategory.SpaceDock) won.Destroyed++;
                    }
                    if (e.Ship.Category != ObjCategory.SpaceDock) World.Teams[e.Ship.TeamId].Stats.Lose(size);
                    break;
                case SimEventType.WeaponFired or SimEventType.TorpedoLaunched: World.Teams[e.Ship!.TeamId].Stats.Shots++; break;
                case SimEventType.ShipRespawned: Scripts.Respawn(e.Ship!.Id); break;
                case SimEventType.ShipCaptured:
                    var s = e.Ship!;
                    if (s.IsGround) { Scripts.TeamsChanged(); break; }
                    World.Teams[s.TeamId].Stats.Capture(s.Class.Size);
                    if (s.Category != ObjCategory.Starbase && e.Other != null)
                    {
                        brains[s] = brains[e.Other];
                        Scripts.AttachBrain(s.Id, brains[s]);
                        Scripts.InitShip(s.Id);
                    }
                    s.IsPlayer = World.Teams[s.TeamId].Human && s.Class.Selectable;
                    Scripts.TeamsChanged();
                    break;
            }
        foreach (var s in World.Ships) Push(s);
        if (results != null) Judge();
    }

    void RunBrain(Ship s)
    {
        Push(s);
        running = s;
        Scripts.TickShip(s.Id);
        Pull(s);
        running = null;
    }

    /// <summary>Ship to brain. In the original both read the same memory.</summary>
    void Push(Ship s)
    {
        var c = Scripts.Cells(s.Id);
        c.State = (int)s.State;
        // a brain may still ask about the target it has just lost
        if (s.Target != null || !ships.TryGetValue(c.TargetId, out var old) || old.Alive) c.TargetId = s.TargetId;
        c.CurrentOrder = s.CurrentOrder;
        c.AttackRangeInit = s.AttackRangeInit;
        c.Tactic = (int)s.Tactic;
        c.FireRule = (int)s.FireRule;
        c.AlertStage = (int)s.AlertStage;
        c.GuardObject = s.GuardObject;
        c.AimAtSystem = (int)s.AimAtSystem;
        c.PursuitRange = s.PursuitRange;
    }

    void Pull(Ship s)
    {
        var c = Scripts.Cells(s.Id);
        s.State = (ShipState)c.State;
        s.Target = ships.TryGetValue(c.TargetId, out var t) && t.Alive && t != s ? t : null;
        s.CurrentOrder = c.CurrentOrder;
        s.AttackRangeInit = c.AttackRangeInit;
        s.Tactic = (Tactic)c.Tactic;
        s.GuardObject = c.GuardObject;
        s.AimAtSystem = (AimAt)c.AimAtSystem;
        s.PursuitRange = c.PursuitRange;
        // fire rule and alert only change through their intrinsics
    }

    T Act<T>(int id, Func<Ship, T> what)
    {
        var s = ships[id];
        if (s != running) return what(s);
        Pull(s);
        var r = what(s);
        Push(s);
        return r;
    }
    void Act(int id, Action<Ship> what) => Act(id, s => { what(s); return 0; });

    // ---------------------------------------------------------------- IScriptHost

    int IScriptHost.Tick => World.TickCount;
    static bool Gone(Ship s) => s.Dying || s.Dead || s.Wreck;
    public int PlayerControlledShips => World.Ships.Count(s => s.IsPlayer && !Gone(s));
    public int LocalTeam => 0;      // in network games too, see results
    public float MapRadius => World.Radius;
    public IReadOnlyList<int> Objects => ids;

    public bool TryGetObject(int id, out ScriptObject o)
    {
        if (ships.TryGetValue(id, out var s))
        {
            var state = (s.Dead ? (ObjectState)0x40000 : s.Dying ? (ObjectState)0x20000 : s.Wreck ? (ObjectState)0x10000 : 0) | ObjectState.Exists | (s.Hidden ? ObjectState.Hidden : 0);
            int flags = (s.IsPlayer ? 1 : 0) | (s.AtWarp ? 2 : 0) | (s.EnteringWarp ? 4 : 0) | (s.LeavingWarp ? 8 : 0);
            o = new(ObjectClass.Ship, state, flags, s.TeamId, s.ObjectType, s.Pos.X, s.Pos.Y, s.Pos.Z, s.Yaw, s.Class.Radius);
            return true;
        }
        if (planets.TryGetValue(id, out var p))
        {
            o = new(ObjectClass.Planet, (ObjectState)p.Source.State, 0, p.Team, p.Source.Type, p.Body.Pos.X, p.Body.Pos.Y, p.Body.Pos.Z, p.Body.Rotation.Y, p.Body.Radius);
            return true;
        }
        if (markers.TryGetValue(id, out var m))
        {
            o = new(ObjectClass.Marker, ObjectState.Exists | (m.Hidden ? ObjectState.Hidden : 0), 0, Neutral, 80, m.Pos.X, m.Pos.Y, m.Pos.Z, 0, 1);
            return true;
        }
        o = default;
        return false;
    }

    public ScriptShip GetShip(int id)
    {
        var s = ships[id];
        return new()
        {
            VelocityX = s.Vel.X, VelocityY = s.Vel.Y, VelocityZ = s.Vel.Z, AbsoluteSpeed = s.AbsoluteSpeed, FacingSpeed = s.FacingSpeed,
            ShieldFore = s.ShieldFore, ShieldAft = s.ShieldAft, ShieldMax = s.ShieldMax,
            Hull = s.Sections.Sum(x => MathF.Max(0, x.Hits)), HullMax = s.Sections.Sum(x => x.MaxHits), ShieldsUp = s.ShieldActiveStat,
            Cloak = s.AmCloaked ? 1 : 0, LastHitBy = Math.Max(0, s.LastHitBy), TimeLastHit = s.TimeLastHit,
            MaxWeaponRange = s.MaxWorkingWeaponRange, BestWeaponRange = s.BestWeaponRange, VisualRange = s.CurrentVisualRange, SensorRange = s.CurrentSensorRange,
            DockingWith = s.AmDockingWithShipId, MaxImpulse = s.Class.MaxImpulse, BattleValue = s.Class.Size, Alert = (int)s.AlertStage,
            PowerLocked = s.PowerLocked, SweepActive = s.Sweeping, BridgeCrewed = s.Class.BridgeMin == 0 || s.HasControl, DisabledTicks = s.DisabledTicks,
        };
    }

    public Visibility GetVisibility(int team, int id)
    {
        if (ships.TryGetValue(id, out var s)) return (uint)team < World.MaxTeams ? (Visibility)(int)s.Sight[team] : 0;
        return markers.TryGetValue(id, out var m) && m.Hidden ? 0 : Visibility.Visual | Visibility.Charted;
    }

    public bool IsEnemy(int team, int other) => (uint)team < World.MaxTeams && (uint)other < World.MaxTeams && World.IsEnemy(team, other);
    public IReadOnlyList<float> CaptainTraits(int ship) => ships[ship].Captain?.Def.Traits ?? new float[10];

    // the cell already holds the new target
    public void SetTarget(int ship, int target) => ships[ship].Target = ships.GetValueOrDefault(target);
    public void StopShip(int ship) => ships[ship].ScriptHalt();
    public void PowerUp(int ship) => Act(ship, s => s.ScriptPower(true));
    public void SetShields(int ship, bool up) => ships[ship].ScriptShields(up);
    public void SplitShields(int ship, float foreShare)
    {
        var s = ships[ship];
        float sum = s.ShieldFore + s.ShieldAft;
        s.ShieldRatio = foreShare;
        (s.ShieldFore, s.ShieldAft) = (sum * foreShare, sum * (1 - foreShare));
    }
    public void ReinforceShields(int ship) => ships[ship].ShieldsReinforced = true;
    public void SelfDestruct(int ship) => Act(ship, s => s.SelfDestruct());
    public void MoveTo(int ship, float x, float z, float speed) => Act(ship, s => s.ScriptMove(x, z, speed));
    public float WarpSpeed(int ship) => ships[ship].Class.MaxWarp;
    public void AttackInit(int ship, int target, float attackRange, float attackSpeed) =>
        Act(ship, s => { if (ships.TryGetValue(target, out var t)) s.ScriptAttack(t, attackRange, attackSpeed); });
    public void Halt(int ship) => Act(ship, s => s.ScriptHalt());
    public void SetFireRule(int ship, int rule) => ships[ship].FireRule = (FireRule)rule;
    public void Mark(int ship) => ships[ship].ScriptMark();
    public bool ForeWeaponsReady(int ship) => ships[ship].ForeWeaponsReady;
    public void SetAlert(int ship, int alert) => Act(ship, s => { s.ScriptPower(true); s.AlertStage = (Alert)alert; });
    public void PowerDown(int ship) => Act(ship, s => s.ScriptPower(false));
    public void SensorSweep(int ship) => Act(ship, s => s.ScriptSweep());

    Ship? Holder(int id) => ships.GetValueOrDefault(id) ?? planets.GetValueOrDefault(id)?.Ground;
    public bool TransportTo(int ship, int target, int crewType, int count) => Holder(target) is { } t && Act(ship, s => s.ScriptTransport(t, true, crewType, count));
    public bool TransportFrom(int ship, int target, int crewType, int count) => Holder(target) is { } t && Act(ship, s => s.ScriptTransport(t, false, crewType, count));
    public void CancelTransport(int ship) => Act(ship, s => s.ScriptCancelTransport());
    public int NextOrder(int ship) => Act(ship, s => s.GetOrder() ? s.CurrentOrder : 0);
    public void DoOrder(int ship) => Act(ship, s => s.DoOrder());

    public void SetHidden(int id, bool hidden)
    {
        if (markers.TryGetValue(id, out var m)) m.Hidden = hidden;
        if (!ships.TryGetValue(id, out var s) || s.Hidden == hidden) return;
        s.Hidden = hidden;
        if (hidden) foreach (var o in World.Ships) if (o.Target == s) o.Target = null;
    }
    public void MoveObject(int id, float x, float y, float z)
    {
        if (ships.TryGetValue(id, out var s)) s.Pos = new(x, y, z);
        else if (planets.TryGetValue(id, out var p)) p.Body.Pos = new(x, y, z);
        else if (markers.TryGetValue(id, out var m)) m.Pos = new(x, y, z);
    }

    // GET_CREW_COUNT 0x425ec0 counts people
    public int CrewCount(int id, int crewType, int team) =>
        Holder(id)!.Components.Where(c => c.Def.IsCrew && (team < 0 || c.Team == team) && (crewType < 0 || (int)c.Def.Type == crewType)).Sum(c => c.CrewCount);
    public int ComponentCount(int id, bool byIndex, int value) =>
        Holder(id)!.Components.Count(c => !c.Destroyed && (byIndex ? c.Def.Index : (int)c.Def.Type) == value);
    public void AddComponent(int id, int component, bool byIndex, int team, int count, bool checkSpace)
    {
        if (Holder(id) is not { } s) return;
        int owner = team is >= 0 and < World.MaxTeams ? team : s.TeamId;
        var race = !s.IsGround && team < 0 ? s.Class.Race : World.Teams[owner].Race;
        var def = byIndex ? data.Components.ElementAtOrDefault(component)
            : data.Components.FirstOrDefault(c => (int)c.Type == component && c.Race == race) ?? data.Components.FirstOrDefault(c => (int)c.Type == component);
        if (def == null) return;
        // 0x484110: the first people on a planet own it
        if (s.IsGround && def.IsCrew && !s.CrewAboard) s.TeamId = owner;
        for (int i = 0; i < count; i++) s.Install(def).Team = owner;
    }
    public void RemoveComponent(int ship, int component, bool byIndex, int count, int team) =>
        ships[ship].ScriptRemove(byIndex ? data.Components[component].Type : (CompType)component, count, team);

    public bool Cloak(int ship) => Act(ship, s => s.ScriptCloak(true));
    public bool Decloak(int ship) => Act(ship, s => s.ScriptCloak(false));
    public bool HasLineOfFire(int ship) => ships[ship].HasLineOfFire;
    public float ShipSpeed(int ship, out float desired, out float value39c, out bool canWarp)
    {
        var s = ships[ship];
        (desired, value39c, canWarp) = (s.DesiredSpeed, 0, (s.Sight[s.TeamId] & Sight.CanWarp) != 0);
        return s.CurrentSpeed;
    }
    public bool Dock(int ship, int target) => ships.TryGetValue(target, out _) && Act(ship, s => s.ScriptDock(ships[target]));
    public int DockStatus(int ship)
    {
        var s = ships[ship];
        if (s.Rings.Find(r => r.User != null) is { } used) return used.User!.DockState > 0 ? 4 : 3;
        return s.DockShip == null ? 0 : s.DockState == 0 ? 1 : 2;
    }
    public void DamageShip(int ship, int section, float damage) => Act(ship, s => s.ScriptDamage(section, damage));
    public float WeaponValue(int ship) => ships[ship].Weapons.Where(w => w.Works).Sum(w => w.Def.BattleValue);

    public int? NewMarker(int type, int x, int y, int z)
    {
        int id = FreeId();
        if (id == 0) return -1;
        AddMarker(new MapMarker { Id = id, Type = type, Pos = new(x, y, z) });
        return id;
    }
    public void ChangeMarker(int id, int type)
    {
        var m = markers[id];
        m.Hidden = type < 0;
        if (type >= 0) m.Type = type;
    }
    public int SpawnMinefield(float x, float y, float z, int count, int radius, int param6) => World.AddField(new(x, y, z), count, radius, mines: true).Id;

    /// <summary>The first result stands: the scripts go on until the mission is closed.</summary>
    public void SetMissionStatus(int status) { if (Status == 0) Status = status; }
    public void SetObjective(int slot, int textId, int status, int credits, int type) => Objectives[slot] = new(textId, status, credits, type);
    public void DisplayMessage(int textId, int x, int y, int font) => Messages.Add((textId, x, y));
    public void DisplayTime(int? limit) { }  // no retail script calls it
    public void PlayAudio(ReadOnlySpan<int> list) => Audio.Add(list.ToArray());
    public void PlayRandomAudio(ReadOnlySpan<int> list)
    {
        var some = list.ToArray().Where(i => i > 0).ToArray();
        if (some.Length > 0) Audio.Add([some[World.Rand(some.Length)]]);
    }
    public void Print(float value, int x, int y) { }
    public void SetRespawnOptions(int bits, bool on) => World.Respawn = on ? World.Respawn | (RespawnOptions)bits : World.Respawn & ~(RespawnOptions)bits;
    public void SetSelfDestructOptions(int bits, bool on)
    {
        if ((bits & 1) != 0) World.SelfDestructOnCapture = on;
        if ((bits & 2) != 0) World.BasesSelfDestructOnCapture = on;
    }
    public void SetCombatSpeedup(bool on) => World.CombatSpeedup = on;
    public void ActivateScore() => Scores ??= new int[World.MaxTeams];
    public void SetScore(int team, int score) { if (Scores != null) Scores[team] = score; }
    public int PlayerKills(int team) => World.Teams[team].Stats.Destroyed;
    public int VictoryPoints => skirmish == null ? 10 : Skirmish.VictoryValue(skirmish);
    public int PlayerStatus(int team) => team is >= 0 and < World.MaxTeams && World.Teams[team].Human ? 3 : team < Layout.Teams.Length && (skirmish == null || Skirmish.Open(skirmish, Layout, team)) ? 2 : 0;
}
