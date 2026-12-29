using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DW.Formats;

namespace DW.Sim;

/// <summary>An installed component, crew team or carried device.</summary>
public class Component(ComponentDef def, int section, Mount? mount)
{
    public ComponentDef Def = def;           // the quantum upgrade swaps it
    public readonly int Section = section;
    public readonly Mount? Mount = mount;
    public float Hits = def.Hits;            // -1: destroyed with its section
    public int Team;                         // owner: boarding parties keep theirs on a foreign ship
    public Ship? Home;                       // ship whose captain is credited
    public TransportState Selected;          // marked for the next transport
    public int Fuse = -1;                    // ticks until a planted device goes off
    internal Component? RepairedBy, Repairing;
    public bool Works => Hits > Def.DisabledAt;
    public bool Destroyed => Hits < 0;
    /// <summary>People in this team, 0x425c80.</summary>
    public int CrewCount => Def.IsCrew && Hits > 0 ? (int)(Def.CrewSize * Hits / Def.Hits) : 0;
}

public sealed class Weapon(ComponentDef def, int section, Mount? mount) : Component(def, section, mount)
{
    public float Cooldown;                   // seconds
    public Ship? Target;                     // acquired this tick
    public float Range;
    public bool Ready => Cooldown <= 0;
    public Vector3 Point => Mount?.Point ?? Vector3.Zero;
}

public sealed class ShipSection
{
    public float Hits, MaxHits;              // Hits -1: destroyed
    public bool Destroyed => Hits < 0;
}

/// <summary>The captain in this battle: skills from the data, experience collected so far.</summary>
public sealed class Captain(CaptainDef def)
{
    public readonly CaptainDef Def = def;
    public readonly int[] XpCount = new int[17];
    public readonly float[] XpPoints = new float[17];
    /// <summary>Experience after the mission if nothing else happens, 0x41b450.</summary>
    public float Experience => Def.Experience + XpPoints.Sum();
}

/// <summary>A critically damped spring, 0x453740.</summary>
struct Spring
{
    public float Target, Value, Velocity;
    const float K = 64, C = 16;              // C = 2 sqrt(K)
    public void Step()
    {
        // dt 0xa36eac is the fixed step, set at 0x494a80
        Velocity += (Target * K - C * Velocity - K * Value) / 60f;
        Value += Velocity / 60f;
    }
    public void Reset(float v) { Target = Value = v; Velocity = 0; }
}

/// <summary>
/// A ship, station or platform. Positions are world units around (500000, 500000, 500000), y up, yaw 0 = +z, 90 = +x, degrees;
/// speeds are units per tick. "Set speeds" (SetSpeed, MaxImpulseSpd) are class units: x 4.5 = units per tick.
/// </summary>
public sealed partial class Ship
{
    public const float SpeedUnit = 4.5f;

    public readonly World World;
    public readonly int Id;
    public readonly ShipClass Class;
    public string Name = "";
    public Captain? Captain;
    public int TeamId { get; internal set; }
    public int TeamSlot;                     // free for the mission script
    public int ObjectType => Class.ObjectType;
    public ObjCategory Category => ObjectType switch
    {
        0x16 or 0x35 => ObjCategory.Starbase,
        0x2b or 0x2c or 0x2e => ObjCategory.WeaponPlatform,
        0x2d or 0x36 => ObjCategory.SpaceDock,
        >= 0x37 and <= 0x39 => ObjCategory.Sensor,
        _ => ObjCategory.Ship,
    };

    // motion
    public Vector3 Pos, Vel, StartPos;
    public float Yaw, Pitch, Roll;
    public float SetSpeed;                   // ordered speed, class units
    public float DesiredSpeed;               // what navigation wants now, units per tick
    public float CurrentSpeed;               // along the heading
    public float AbsoluteSpeed, FacingSpeed;
    public float SideThrust, VerticalThrust;
    public float MaxImpulse;                 // class value x speed devices
    public float MaxImpulseSpd;              // what the engines still give, class units

    // structure
    public readonly ShipSection[] Sections = [new(), new(), new(), new()];
    public readonly List<Component> Components = [];
    public IEnumerable<Weapon> Weapons => Beams.Concat(Torpedoes);
    public readonly List<Weapon> Beams = [], Torpedoes = [];
    public readonly List<DockRing> Rings = [];
    readonly float[] mods = new float[31];

    // shields
    public float ShieldFore, ShieldAft, ShieldMax, ShieldRatio = 0.5f, ShieldLevel = 1;
    public bool ShieldActiveStat;            // up
    public bool ShieldsReinforced;           // +50 % recharge, half weapon recharge

    // systems
    public Alert AlertStage;
    public bool SystemsOff => AlertStage == Alert.PowerOff;
    bool disabled;
    public int DisabledUntil;
    int powerTimer;
    public bool BeamsOff, TorpedoesOff;
    public bool AmCloaked;
    public int CloakTimer;                   // > 0 cloaking, < 0 decloaking
    public bool AtWarp, EnteringWarp, LeavingWarp;
    int warpStart, warpCounter;
    public float WarpStretch = 1;            // model stretch while entering or leaving warp
    public float CurrentVisualRange, CurrentSensorRange;
    public bool Sweeping;
    int sweepTicks;
    public MapObject? Nebula;
    public NebulaEffect NebulaFlags;
    public bool TransportShieldBypass;
    public bool DetectCloak;

    /// <summary>What each team knows about this ship.</summary>
    public readonly Sight[] Sight = new Sight[World.MaxTeams];

    // life
    public bool Dying { get; private set; }  // drifting wreck
    public bool Dead { get; private set; }   // gone
    public bool Wreck { get; private set; }  // destroyed station that stays in place
    /// <summary>Not in the game until (or since) the mission script says so; only its script runs.</summary>
    public bool Hidden;
    /// <summary>Flown by the player: scripts leave its speed alone.</summary>
    public bool IsPlayer;
    public bool Alive => !Hidden && !Dying && !Dead && !Wreck && Sections[1].Hits >= 0;
    int deathTimer, respawnTimer;
    float spinYaw, spinRoll;

    // damage bookkeeping for the scripts
    public int LastHitBy = -1, TimeLastHit;

    public float ShieldsLevel => ShieldMax > 0 ? (ShieldFore + ShieldAft) / ShieldMax * 100 : 0;
    public float HullIntegrity => Sections.Sum(s => s.Hits) / Sections.Sum(s => s.MaxHits) * 100;
    public float BattleVal => Components.Where(c => c.Works).Sum(c => c.Def.BattleValue);
    public bool HasControl => Components.Any(c => c.Def.Type == CompType.BridgeCrew && c.Team == TeamId && c.CrewCount > 0);
    public bool Mobile => MaxImpulse > 0;
    /// <summary>Range of the longest working weapon, 0x40ad20.</summary>
    public float MaxWorkingWeaponRange => Weapons.Where(w => w.Works).Select(w => w.Range).DefaultIfEmpty().Max();
    /// <summary>From here every working forward weapon reaches: the shortest of their ranges, rounded down to a step, 0x40ad80.</summary>
    public float BestWeaponRange => Weapons.Where(w => w.Works && (w.Mount?.Facing ?? 0) == 0).Select(w => w.Range).DefaultIfEmpty().Min() switch
    {
        >= 25000 => 25000, >= 15000 => 15000, >= 10000 => 10000, >= 5000 => 5000, _ => 1000,
    };

    internal Ship(World world, int id, ShipClass cls, CaptainDef? captain, int team, Vector3 pos, float yaw)
    {
        World = world; Id = id; Class = cls; TeamId = team; StartPos = pos; Name = cls.DisplayName;
        Captain = captain == null ? null : new Captain(captain);
        Build(pos, yaw);
    }

    /// <summary>Fresh ship at a position: 0x487970, also used when it respawns.</summary>
    void Build(Vector3 pos, float yaw)
    {
        Pos = pos; Vel = default; Pitch = Roll = 0;
        ResetHeading(yaw);
        speed = default; CurrentSpeed = DesiredSpeed = AbsoluteSpeed = FacingSpeed = SideThrust = VerticalThrust = 0;
        Array.Clear(mods);
        TransportShieldBypass = DetectCloak = AmCloaked = AtWarp = EnteringWarp = LeavingWarp = disabled = BeamsOff = TorpedoesOff = Sweeping = false;
        CloakTimer = powerTimer = DisabledUntil = 0;
        AlertStage = Alert.Red;
        for (int i = 0; i < 4; i++) Sections[i].Hits = Sections[i].MaxHits = Class.Sections[i].Hits;
        MaxImpulse = Class.MaxImpulse;
        Components.Clear(); Beams.Clear(); Torpedoes.Clear(); Rings.Clear();
        Dying = Dead = Wreck = false;
        foreach (var m in Class.Mounts)
        {
            if (m.Component.Type is CompType.DockingEntry or CompType.DockingExit) continue;
            if (!IsUpgrade(m.Component.Type)) Install(m.Component, m);
        }
        foreach (var m in Class.Mounts) if (IsUpgrade(m.Component.Type)) Apply(m.Component);
        if (Captain != null)
            foreach (int id in Captain.Def.Commendations)
                if (World.Data.Commendations.FirstOrDefault(c => c.Id == id) is { } c)
                {
                    if (c.Value1 != 0) ApplyMod((Mod)c.Mod1, c.Value1);
                    if (c.Value2 != 0) ApplyMod((Mod)c.Mod2, c.Value2);
                }
        ShieldLevel = 1;
        ShieldMax = Components.Where(c => c.Def.Type == CompType.Shields).Sum(c => c.Def.ShieldHits) * Mul(Mod.ShieldHits);
        ShieldFore = ShieldMax * ShieldRatio; ShieldAft = ShieldMax * (1 - ShieldRatio);
        ShieldActiveStat = true;
        MaxImpulseSpd = MaxImpulse;
        SetSpeed = MaxImpulse;
        CurrentVisualRange = Class.VisualRange;
        ResetOrders();
    }

    /// <summary>Adds a component or carried device; new ones go to the front of their lists (0x484660).</summary>
    public Component Install(ComponentDef def, Mount? mount = null)
    {
        int section = mount?.Section ?? 1;
        if (section is < 0 or > 3) section = 1;
        Component c = def.IsWeapon ? new Weapon(def, section, mount) : new Component(def, section, mount);
        c.Team = TeamId; c.Home = this;
        Attach(c);
        if (def.Type == CompType.DockingRing && mount != null) Rings.Insert(0, new DockRing(this, c));
        return c;
    }

    void Attach(Component c)
    {
        Components.Insert(0, c);
        if (c is not Weapon w) return;
        w.Range = c.Def.Range * (c.Def.IsBeam ? Mul(Mod.BeamRange) : 1); // 0x49d1f0: beams only, MOD 24 has no reader
        (c.Def.IsBeam ? Beams : Torpedoes).Insert(0, w);
    }

    void Detach(Component c)
    {
        Components.Remove(c);
        if (c.Repairing != null) c.Repairing.RepairedBy = null;
        if (c.RepairedBy != null) c.RepairedBy.Repairing = null;
        c.Repairing = c.RepairedBy = null;
        if (c is Weapon w) { Beams.Remove(w); Torpedoes.Remove(w); }
    }

    /// <summary>A multiplying modifier, 1 when none is fitted.</summary>
    public float Mul(Mod m) => mods[(int)m] == 0 ? 1 : mods[(int)m];
    /// <summary>An adding modifier.</summary>
    public float Add(Mod m) => mods[(int)m];

    /// <summary>Stacking rules of 0x484190.</summary>
    public void ApplyMod(Mod mod, float value)
    {
        if (mod == Mod.MedKit) mod = Mod.CrewDamageTaken;
        if (mod == Mod.Speed) mod = Mod.ImpulseSpeed;
        ref float m = ref mods[(int)mod];
        switch (mod)
        {
            case Mod.RepairTime or Mod.LongRangeSensor or Mod.VisualRange or Mod.CrewDamageTaken or Mod.ImpulseSpeed
                or Mod.ShieldRecycle or Mod.ShieldHits or Mod.BeamRange or Mod.RotationSpeed:
                m = m == 0 ? value : m + value - 1;
                break;
            case Mod.ShieldComponentDamage: m = MathF.Max(m, value); break;
            case Mod.DetectCloak: DetectCloak = true; break;
            case Mod.ShipHits:
                foreach (var s in Sections) s.Hits = s.MaxHits = s.Hits * value;
                break;
            case Mod.WarpSpeed or Mod.TorpedoRange: break; // no effect in the original
            default: m += value; break;
        }
        if (mod == Mod.ImpulseSpeed) MaxImpulse = Class.MaxImpulse * m;
        if (mod == Mod.BeamRange) foreach (var w in Beams) w.Range = w.Def.Range * m;
    }

    /// <summary>Uses up a device, 0x484ea0. False when it has no effect on this ship.</summary>
    bool Apply(ComponentDef d)
    {
        switch (d.Type)
        {
            case CompType.DeviceMod: ApplyMod((Mod)d.ModId, d.ModValue); return true;
            case CompType.QuantumUpgrade: return Swap(w => w.Def.Type is CompType.KlingonPhoton or CompType.Photon or CompType.MiniQuantum, CompType.Quantum);
            case CompType.BreenUpgrade: return Swap(w => w.Def.Type == CompType.JemHadarTorpedo, CompType.BreenDisabler);
            case CompType.ShieldEnforcer:
                foreach (var c in Components.Where(c => c.Def.Type == CompType.Shields)) c.Hits = c.Def.Hits;
                ShieldLevel = 1;
                ShieldFore = ShieldMax * ShieldRatio; ShieldAft = ShieldMax * (1 - ShieldRatio);
                return true;
            case CompType.TransportShieldBypass: TransportShieldBypass = true; return true;
            default: return false;
        }
    }

    static bool IsUpgrade(CompType t) => t is CompType.DeviceMod or CompType.QuantumUpgrade or CompType.BreenUpgrade or CompType.ShieldEnforcer
        or CompType.TransportShieldBypass;

    bool Swap(Func<Weapon, bool> which, CompType to)
    {
        if (Torpedoes.FirstOrDefault(which) is not { } w || World.Data.Components.FirstOrDefault(c => c.Type == to) is not { } def) return false;
        w.Def = def; w.Hits = def.Hits; w.Range = def.Range;
        return true;
    }

    /// <summary>Own team's flags, nebula, engine state and the speed limit they set: 0x413be0, 0x4852c0.</summary>
    internal void UpdateOwnSight()
    {
        ref var f = ref Sight[TeamId];
        f |= Sim.Sight.Visible | Sim.Sight.CanScan;
        if (!Alive) return;
        f |= Sim.Sight.CanGuard | Sim.Sight.CanTransport | Sim.Sight.CanTarget;
        f |= Sim.Sight.InControl;            // 0x413be0: also without bridge crew, the brain is only slower then
        bool longSensor = false, cloak = false, warp = true;
        int drives = 0, running = 0;
        foreach (var c in Components)
            switch (c.Def.Type)
            {
                case CompType.LongSensor: longSensor |= c.Works; break;
                case CompType.Cloak: cloak |= c.Works; break;
                case CompType.WarpCore or CompType.WarpNacelle: warp &= c.Works; break;
                case CompType.ImpulseDrive: drives++; if (c.Works) running++; break;
            }
        if (longSensor && CurrentSensorRange > 0 && !AmCloaked) f |= Sim.Sight.CanSweep;
        var before = Nebula;
        Nebula = World.NebulaAt(Pos, Class.Radius);
        NebulaFlags = Nebula?.Effect ?? NebulaEffect.None;
        if (before == null && Nebula != null && (NebulaFlags & NebulaEffect.Announced) != 0) Raise(SimEventType.NebulaEntered);
        if (warp && (NebulaFlags & NebulaEffect.NoWarp) == 0) f |= Sim.Sight.CanWarp;
        if (cloak && (NebulaFlags & NebulaEffect.NoCloak) == 0 && !Sweeping) f |= Sim.Sight.CanCloak;

        float max = running == 0 ? 0 : running == drives ? MaxImpulse : (MaxImpulse * running / drives) switch { >= 4.5f => 4.5f, >= 3 => 3, _ => 1.5f };
        // asteroid fields were meant to slow ships too, but 0x413be0 never sets the flag for it (ship+4 bit 0x20)
        if ((NebulaFlags & NebulaEffect.SlowImpulse) != 0) max = MathF.Min(max, 4.5f);
        if (max == 0 && Mobile) max = 1.5f;
        if (!HasControl) max = MathF.Min(max, 1.5f);
        MaxImpulseSpd = max;
        // warp speeds stay only while the ship can warp
        if (max < SetSpeed && ((f & Sim.Sight.CanWarp) == 0 || SetSpeed <= MaxImpulse)) SetSpeed = max;

        if (World.TouchesSolid(Pos, Class.Radius)) f |= Sim.Sight.InAsteroid;
    }

    /// <summary>One tick, in the order of 0x480a60.</summary>
    internal void Tick()
    {
        if (Dying || Dead || Wreck) { TickDeath(); return; }
        if (Hidden)
        {
            // 0x480a60 lets hidden ships travel: F1, F3, F6, F9, D19 and D20 order them to move before they show them
            Script?.Invoke(this);
            if (!Hidden || !Mobile || DockState > 0) return;
            if (EnteringWarp || LeavingWarp) TickWarpTransition();
            Turn();
            UpdateSpeed();
            CheckWarp();
            Move();
            KeepAltitude();
            if (State == ShipState.Moving) NavigateTo();
            return;
        }
        if (disabled && SystemsOff && World.TickCount > DisabledUntil) PowerUp();
        if (Script != null) { Script(this); if (!Alive) return; }
        else if (HasControl) { if (GetOrder()) DoOrder(); else KeepAttacking(); }

        if ((Sight[TeamId] & Sim.Sight.InAsteroid) != 0)
        {
            SectionHit = 1;
            Damage(null, 500, null);         // 0x480a60: rocks kill
            if (!Alive) return;
        }
        if (EnteringWarp || LeavingWarp) TickWarpTransition();
        if (CloakTimer != 0) TickCloak();
        powerTimer -= Math.Sign(powerTimer);
        if (Nebula != null) { TickNebula(); if (!Alive) return; }

        RechargeWeapons();
        RechargeShields();
        UpdateSensors();
        TickCrew();
        if (!Alive) return;                  // self-destructed on capture
        Turn();
        UpdateSpeed();
        CheckWarp();
        Move();
        KeepAltitude();
        Navigate();
    }

    internal void Raise(SimEventType type, Ship? other = null, float value = 0, Component? c = null, Shot? shot = null) =>
        World.Events.Add(new SimEvent(type, World.TickCount, this, other, shot?.Pos ?? Pos, value, c, shot));

    void RaiseShields() { if (!ShieldActiveStat) { ShieldActiveStat = true; Raise(SimEventType.ShieldsChanged, value: 1); } }
    void LowerShields() { if (ShieldActiveStat) { ShieldActiveStat = false; Raise(SimEventType.ShieldsChanged); } }

    /// <summary>0x483ad0.</summary>
    void RechargeShields()
    {
        float max = 0, regen = 0;
        foreach (var c in Components)
            if (c.Def.Type == CompType.Shields && c.Works) { max += c.Def.ShieldHits; regen += c.Def.ShieldRegen; }
        regen *= (ShieldsReinforced ? 1.5f : 1) * Mul(Mod.ShieldRecycle) / 60;
        ShieldMax = max * Mul(Mod.ShieldHits);
        if ((NebulaFlags & NebulaEffect.ShieldsOff) == 0)
        {
            ShieldFore += regen * ShieldRatio;
            ShieldAft += regen * (1 - ShieldRatio);
            ShieldLevel += 1 / 300f;
        }
        ShieldLevel = Math.Clamp(ShieldLevel, 0, 1);
        ShieldFore = MathF.Min(ShieldFore, ShieldMax * ShieldLevel * ShieldRatio);
        ShieldAft = MathF.Min(ShieldAft, ShieldMax * ShieldLevel * (1 - ShieldRatio));
    }

    /// <summary>0x49c430.</summary>
    void RechargeWeapons()
    {
        float step = ShieldsReinforced ? 1 / 120f : 1 / 60f;
        foreach (var w in Beams) w.Cooldown = BeamsOff ? MathF.Min(w.Cooldown + step, w.Def.Recharge) : MathF.Max(0, w.Cooldown - step);
        foreach (var w in Torpedoes) w.Cooldown = TorpedoesOff ? MathF.Min(w.Cooldown + step, w.Def.Recharge) : MathF.Max(0, w.Cooldown - step);
    }

    /// <summary>Sets weapons back by a share of their recharge time, 0x49a930.</summary>
    void DelayWeapons(float share)
    {
        foreach (var w in Weapons) w.Cooldown = MathF.Min(w.Cooldown + share * w.Def.Recharge, w.Def.Recharge);
    }

    /// <summary>0x483d70.</summary>
    void UpdateSensors()
    {
        float best = 0, sweep = 0;
        foreach (var c in Components)
            if (c.Def.IsSensor && c.Works && c.Def.SensorRange > best) { best = c.Def.SensorRange; sweep = MathF.Max(sweep, c.Def.SweepSeconds * 60); }
        if (sweep == 0) sweep = 120;
        float skill = World.Handicap(World.EnemyOfPlayer(this) ? 0.5f : -0.5f);
        CurrentVisualRange = MathF.Max(5000, Class.VisualRange - AbsoluteSpeed * 100) * Mul(Mod.VisualRange);
        CurrentSensorRange = MathF.Max(CurrentVisualRange, best - AbsoluteSpeed * 300) * Mul(Mod.LongRangeSensor) * skill;
        CurrentVisualRange *= skill;
        if ((NebulaFlags & NebulaEffect.VisualTenth) != 0) CurrentVisualRange *= 0.1f;
        else if ((NebulaFlags & NebulaEffect.VisualThreeQuarter) != 0) CurrentVisualRange *= 0.75f;
        if ((NebulaFlags & NebulaEffect.SensorsOff) != 0) CurrentSensorRange = 0;
        else if ((NebulaFlags & NebulaEffect.SensorsEqualVisual) != 0) CurrentSensorRange = CurrentVisualRange;

        if (!Sweeping) return;
        if (sweepTicks++ >= sweep || (Sight[TeamId] & Sim.Sight.CanSweep) == 0) { Sweeping = false; Raise(SimEventType.SweepEnded); return; }
        CurrentVisualRange = MathF.Max(CurrentVisualRange, CurrentSensorRange);
    }

    /// <summary>0x45d200.</summary>
    void TickNebula()
    {
        if ((NebulaFlags & NebulaEffect.ShieldsOff) != 0) ShieldLevel = ShieldActiveStat ? MathF.Max(0, ShieldLevel - 1 / 300f) : 0;
        if ((NebulaFlags & NebulaEffect.NoCloak) != 0) Decloak();
        if ((NebulaFlags & NebulaEffect.Damages) == 0) return;
        bool slow = Nebula!.NebulaType == 0x34;
        if (slow && World.TickCount % 5 != 0) return;
        SectionHit = World.Rand(4);
        Damage(null, slow ? 0.22f : Class.Size * 0.03f, null);
    }

    /// <summary>0x41bf20. The shields it lowers are raised again in the same tick by the crew step, as in the original.</summary>
    void TickCloak()
    {
        LowerShields();
        if (CloakTimer < 0) { CloakTimer++; return; }
        if (--CloakTimer == 0) { AmCloaked = true; Raise(SimEventType.CloakChanged, value: 1); }
    }

    /// <summary>0x41bf60.</summary>
    void StartCloak()
    {
        if (AmCloaked || CloakTimer != 0) return;
        DelayWeapons(1);
        CloakTimer = 210;
        Target = null;
        Raise(SimEventType.CloakStarted);
    }

    /// <summary>0x41bfe0.</summary>
    internal void Decloak()
    {
        if (!AmCloaked) return;
        AmCloaked = false;
        DelayWeapons(0.5f);
        CloakTimer = -210;
        RaiseShields();
        Raise(SimEventType.CloakChanged);
    }

    void PowerUp()
    {
        SetSpeed = MaxImpulse;
        AlertStage = Alert.Red;
        disabled = false;
        DisabledUntil = 0;
        BeamsOff = TorpedoesOff = false;
        if (!AmCloaked) RaiseShields();
        powerTimer = -120;
        Raise(SimEventType.ShipRestored);
    }

    /// <summary>0x481010.</summary>
    void PowerDown()
    {
        AlertStage = Alert.PowerOff;
        BeamsOff = TorpedoesOff = true;
        LowerShields();
        Decloak();
        Stop();
        CancelDock();
        powerTimer = 120;
    }

    /// <summary>Knocks a ship out for a time (disabling weapons, nanotech), 0x49d270.</summary>
    internal void Disable(int ticks, Ship? by)
    {
        bool first = !disabled;
        disabled = true;
        PowerDown();
        // 0x481010 adds its 120 ticks on top
        DisabledUntil = World.TickCount + ticks + 120;
        if (!first) return;
        Raise(SimEventType.ShipDisabled, by, ticks);
    }

    /// <summary>0x41b220.</summary>
    internal void AddXp(Xp kind, int size = 1)
    {
        if (Captain is not { } c || c.XpCount[(int)kind] >= World.Data.Xp[(int)kind].MaxCount) return;
        c.XpCount[(int)kind]++;
        c.XpPoints[(int)kind] += World.Data.Xp[(int)kind].Points[Math.Min((int)c.Def.Race, 3)] * size;
    }

    public override string ToString() => $"#{Id} {Name}";
}
