using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;

namespace DW.Sim;

public sealed partial class Ship
{
    public Ship? TransportTarget;
    public TransportState TransportState;
    int nextTransport;
    int foreignTransport;                    // ticks the shields stay down for someone else's transport

    static bool IsBomb(CompType t) => t is CompType.Nanotech or CompType.Antimatter or CompType.AntiPersonnel;

    /// <summary>Carried devices in the order UseDevice counts them (0x484fe0).</summary>
    public IEnumerable<Component> Devices => Components.Where(c => !c.Def.IsCrew && !c.Def.IsWeapon && c.Def.Portable && c.Def.Icon != -1);

    /// <summary>People of one team on board; type null = all kinds. 0x425ec0.</summary>
    public int CrewCount(int team, CompType? type = null) =>
        Components.Where(c => c.Def.IsCrew && c.Team == team && (type == null || c.Def.Type == type)).Sum(c => c.CrewCount);

    /// <summary>People there is room for: the class's number of teams times the size of its race's teams, 0x425c80.</summary>
    public int CrewCapacity => Room(CompType.BridgeCrew, Class.BridgeMax, 5) + Room(CompType.RepairCrew, Class.RepairMax, 20)
        + Room(CompType.SecurityCrew, Class.SecurityMax, 20);

    int Room(CompType type, int teams, float size) =>
        (int)(teams * (World.Data.Components.FirstOrDefault(c => c.Type == type && c.Race == Class.Race)?.CrewSize ?? size));

    /// <summary>A planet's garrison, see <see cref="World.Grounds"/>.</summary>
    public bool IsGround { get; init; }
    internal bool CrewAboard => Components.Any(c => c.Def.IsCrew);
    internal void TickGround() { if (Boarded) Fight(); }

    bool Boarded => Components.Any(c => c.Def.IsCrew && World.IsEnemy(c.Team, TeamId));

    /// <summary>What this ship's transporters may take from another, 0x4955f0.</summary>
    bool MayFetch(Component c) => !c.Def.IsCrew || c.Team == TeamId || World.Neutral(c.Team);

    /// <summary>Transporters, planted devices, boarding fights, repairs: 0x4967f0, 0x425160, 0x424ca0.</summary>
    void TickCrew()
    {
        TickTransport();
        TickBombs();
        if (!Alive) return;
        if (Boarded) Fight();
        if (Alive) Repair(1);
    }

    /// <summary>0x4967f0. One team or device goes over every 100 ticks per working transporter.</summary>
    void TickTransport()
    {
        int transporters = Components.Count(c => c.Def.Type == CompType.Transporter && c.Works);
        bool busy = false;
        if (TransportState != TransportState.Idle && nextTransport < World.TickCount)
        {
            if (transporters > 0) nextTransport = World.TickCount + 100 / transporters;
            busy = TransportState == TransportState.Sending ? CanTransport(true) && SendOne() : CanTransport(false) && FetchOne();
            if (!busy) TransportState = TransportState.Idle;
            if (TransportTarget is { Alive: false }) TransportTarget = null;
        }
        if (TransportState == TransportState.Idle && !busy)
        {
            if (foreignTransport > 0) foreignTransport--;
            // literal: this undoes shields lowered by order, cloaking or warp in the same tick
            if (!SystemsOff && foreignTransport == 0) RaiseShields();
            return;
        }
        LowerShields();
        if (TransportTarget is { Alive: true } t && !World.IsEnemy(t.TeamId, TeamId)) { t.LowerShields(); t.foreignTransport = 100; }
    }

    /// <summary>0x4959e0 (send), 0x495da0 (retrieve).</summary>
    public bool CanTransport(bool send)
    {
        if (TransportTarget is not { Alive: true } t || AmCloaked || t.AmCloaked) return false;
        if (!Components.Any(c => c.Def.Type == CompType.Transporter && c.Works)) return false;
        if (World.Distance(this, t) > (send ? MathF.Max(CurrentVisualRange, CurrentSensorRange) : CurrentSensorRange) || !SameSpace(t)) return false;
        bool enemy = World.IsEnemy(t.TeamId, TeamId);
        if (enemy && (!send || !TransportShieldBypass) && t.ShieldMax > 0 && MathF.Min(t.ShieldFore, t.ShieldAft) / t.ShieldMax >= 0.1f) return false;
        if (!send) return CrewCount(TeamId) <= CrewCapacity && (t.Components.Any(c => c.CrewCount > 0 && MayFetch(c)) || t.Devices.Any());
        var marked = Components.Where(c => c.Selected == TransportState.Sending).ToList();
        if (marked.Count == 0) return false;
        int people = marked.Where(c => c.Team == TeamId).Sum(c => c.CrewCount);
        if ((t.Sight[TeamId] & Sim.Sight.CanTransport) == 0) return false;
        if (t.IsGround) return true;
        // boarding parties only count themselves, reinforcements everybody
        int there = enemy ? t.CrewCount(TeamId) : t.CrewCount(t.TeamId) + (t.TeamId == TeamId ? 0 : t.CrewCount(TeamId));
        return there + people <= t.CrewCapacity;
    }

    /// <summary>0x4962e0.</summary>
    bool SendOne()
    {
        var t = TransportTarget!;
        if (Components.Find(c => c.Selected == TransportState.Sending && (!c.Def.IsCrew || c.Team == TeamId)) is not { } c) return false;
        Detach(c);
        c.Selected = TransportState.Idle;
        if (t.IsGround && c.Def.IsCrew && !t.CrewAboard) t.TeamId = c.Team; // 0x484110
        t.Attach(c);
        if (c.Def.IsCrew)
        {
            // an empty ship belongs to whoever boards it
            if (World.IsEnemy(c.Team, t.TeamId) && t.CrewCount(t.TeamId) == 0) { Raise(SimEventType.Transported, t, c: c); t.Capture(c); return true; }
            if (t.IsGround || !World.IsEnemy(c.Team, t.TeamId))
            {
                if (t.TeamId != TeamId && World.Neutral(t.TeamId)) { Raise(SimEventType.Transported, t, c: c); t.Capture(c); return true; }
                c.Home = t;
            }
        }
        else if (IsBomb(c.Def.Type) && c.Fuse < 0 && World.IsEnemy(TeamId, t.TeamId))
        {
            c.Fuse = (int)(c.Def.FuseSeconds * 60);
            t.Raise(SimEventType.DevicePlanted, this, c.Fuse, c);
        }
        Raise(SimEventType.Transported, t, c: c);
        return true;
    }

    /// <summary>Brings the next one marked on the target back.</summary>
    bool FetchOne()
    {
        var t = TransportTarget!;
        if (t.Components.Find(c => c.Selected == TransportState.Retrieving && MayFetch(c)) is not { } c) return false;
        t.Detach(c);
        c.Selected = TransportState.Idle;
        if (!World.IsEnemy(c.Team, TeamId)) c.Team = TeamId;
        if (c.Def.IsCrew) c.Home = this;
        Attach(c);
        Raise(SimEventType.Transported, t, 1, c);
        return true;
    }

    int TransportTime => 100 / Components.Count(c => c.Def.Type == CompType.Transporter && c.Works);

    static void Unmark(Ship? on, TransportState mark)
    {
        if (on != null) foreach (var c in on.Components) if (c.Selected == mark) c.Selected = TransportState.Idle;
    }

    /// <summary>0x496180.</summary>
    bool BeginRetrieval()
    {
        if (!CanTransport(false)) return false;
        if (TransportState == TransportState.Retrieving) return true;
        Unmark(this, TransportState.Sending);
        nextTransport = World.TickCount + TransportTime;
        TransportState = TransportState.Retrieving;
        return true;
    }

    /// <summary>Marking somebody for sending ends a retrieval, 0x495800.</summary>
    void EndRetrieval()
    {
        if (TransportState != TransportState.Retrieving) return;
        Unmark(TransportTarget, TransportState.Retrieving);
        TransportState = TransportState.Sending;
    }

    /// <summary>0x496100.</summary>
    public bool BeginTransport()
    {
        if (!CanTransport(true)) return false;
        if (TransportState == TransportState.Idle)
            nextTransport = World.TickCount + TransportTime;
        TransportState = TransportState.Sending;
        Raise(SimEventType.TransportStarted, TransportTarget);
        return true;
    }

    void CancelTransport()
    {
        TransportState = TransportState.Idle;
        Unmark(this, TransportState.Sending);
        Unmark(TransportTarget, TransportState.Retrieving);
    }

    void TickBombs()
    {
        foreach (var c in Components.Where(c => c.Fuse >= 0).ToArray())
        {
            if (c.Fuse-- > 0) continue;
            var by = c.Home;
            Detach(c);
            Raise(SimEventType.DeviceDetonated, by, c: c);
            switch (c.Def.Type)
            {
                case CompType.Nanotech: Disable((5 - Class.Size) * 300 + 900, by); break;
                case CompType.Antimatter:
                    ShieldFore = ShieldAft = 0;
                    HurtCrew(10);
                    SectionHit = 1;
                    Damage(by, 100, null);
                    break;
                case CompType.AntiPersonnel: HurtCrew(10); break;
            }
            if (!Alive) return;
        }
    }

    void HurtCrew(float damage)
    {
        while (damage > 0 && Components.Find(c => c.CrewCount > 0) is { } c)
        {
            float rest = MathF.Max(0, damage - c.Hits);
            LoseComponent(c, MathF.Max(0, c.Hits - damage), null);
            damage = rest;
        }
    }

    /// <summary>Best fighters go first: security, then repair, then bridge crew.</summary>
    Component? Fighter(Func<Component, bool> side) => Components.Where(c => c.CrewCount > 0 && side(c)).MaxBy(c => (int)c.Def.Type);

    /// <summary>0x425160, as many rounds a tick as there are pairs of teams.</summary>
    void Fight()
    {
        int own = CrewCount(TeamId), foes = Components.Where(c => c.Def.IsCrew && World.IsEnemy(c.Team, TeamId)).Sum(c => c.CrewCount);
        int rounds = World.CombatSpeedup ? Math.Min(10, Math.Min(own, foes) / 40 + 1) : 1;
        for (int i = 0; i < rounds; i++)
        {
            var d = Fighter(c => c.Team == TeamId);
            var a = Fighter(c => World.IsEnemy(c.Team, TeamId));
            if (d != null && a != null)
            {
                var ship = a.Home ?? this;
                float def = World.Rand(10) + d.Def.CombatSkill + Add(Mod.CrewDefense) + Combat(World.Teams[a.Team].Race);
                float att = World.Rand(10) + a.Def.CombatSkill + ship.Add(Mod.CrewOffense) + ship.Combat(World.Teams[TeamId].Race);
                float lossD = 0.01f * Mul(Mod.CrewDamageTaken), lossA = 0.01f * ship.Mul(Mod.CrewDamageTaken);
                // hard games favour the player's enemies
                float hard = World.Handicap(0.5f);
                if (World.EnemyOfPlayer(this)) { def *= hard; lossA *= hard; } else { att *= hard; lossD *= hard; }
                int defenders = d.CrewCount, attackers = a.CrewCount;
                if (def < att)
                {
                    d.Hits = MathF.Max(0, d.Hits - lossD);
                    Fell(d, defenders - d.CrewCount, a);
                    if (d.CrewCount < 1) { ship.AddXp(Xp.AwayTeamKilled); AddXp(Xp.DefendTeamKilled); KillCrew(d); }
                }
                else if (def > att)
                {
                    a.Hits = MathF.Max(0, a.Hits - lossA);
                    Fell(a, attackers - a.CrewCount, d);
                    if (a.CrewCount < 1) { AddXp(Xp.BoardersKilled); KillCrew(a); }
                }
            }
            if (CrewCount(TeamId) > 0) { if (a == null) return; continue; }
            if (Fighter(c => World.IsEnemy(c.Team, TeamId)) is { } winner) { winner.Home?.AddXp(Xp.ShipCaptured, Class.Size); Capture(winner); }
            return;
        }
    }

    void Fell(Component who, int people, Component by)
    {
        World.Teams[who.Team].Stats.PeopleLost += people;
        World.Teams[by.Team].Stats.PeopleKilled += people;
    }

    /// <summary>MOD 7, rifles and the bonus against one race.</summary>
    float Combat(Race foe) => Add(Mod.CrewCombat) + Add(Mod.Rifle) + foe switch
    {
        Race.Federation => Add(Mod.CombatVsFederation),
        Race.Klingon => Add(Mod.CombatVsKlingon),
        Race.Cardassian => Add(Mod.CombatVsCardassian),
        Race.JemHadar => Add(Mod.CombatVsJemHadar),
        _ => 0,
    };

    /// <summary>0x424db0. Missions can have ships (or only bases) blow up instead.</summary>
    void Capture(Component winner)
    {
        if (!IsGround && (World.SelfDestructOnCapture || World.BasesSelfDestructOnCapture && Category == ObjCategory.Starbase)) { SelfDestruct(); return; }
        Raise(SimEventType.ShipCaptured, winner.Home, winner.Team);
        TeamId = winner.Team;
        if (Category != ObjCategory.Starbase) Captain = winner.Home?.Captain;      // the captor's captain commands both ships, a base keeps its own
        foreach (var c in Components) if (!c.Def.IsCrew || c.Team == TeamId) { c.Team = TeamId; c.Home = this; }
        foreach (var o in World.Ships) if (o.Target == this && !World.IsEnemy(o.TeamId, TeamId)) o.Target = null;
        CancelTransport();
        Target = null;
        Stop();
        ResetOrders();
    }

    static readonly CompType[][] repairOrder =
    [
        [CompType.Shields], [], [CompType.LongSensor, CompType.ShortSensor], [CompType.ImpulseDrive], [CompType.Transporter], [CompType.WarpCore, CompType.WarpNacelle],
    ]; // the empty entry stands for weapons; cloaks are never repaired

    /// <summary>Hull and component repair by the crew, 0x424ca0. True when there is nothing left to do.</summary>
    bool Repair(int times)
    {
        for (; times > 0; times--) if (RepairOnce()) return true;
        return false;
    }

    bool RepairOnce()
    {
        bool boarded = Boarded;
        var busy = boarded ? Fighter(c => c.Team == TeamId) : null;
        var crews = Components.Where(c => c.CrewCount > 0 && c.Team == TeamId && c != busy && (!boarded || c.Def.Type == CompType.RepairCrew))
            .OrderByDescending(c => c.Def.RepairSkill).ToList();

        AssignRepairs(crews);
        foreach (var crew in crews)
        {
            if (crew.Repairing is not { } c) continue;
            bool broken = !c.Works;          // 0x4242b0
            c.Hits += c.Def.Hits / (c.Def.RepairSeconds * Mul(Mod.RepairTime)) / 60 * crew.Def.RepairSkill / 0.5f;
            if (broken && c.Works) Raise(SimEventType.ComponentRepaired, c: c);
            if (c.Hits < c.Def.Hits) continue;
            c.Hits = c.Def.Hits;
            AddXp(Xp.RepairedComponent);
            c.RepairedBy = null; crew.Repairing = null;
        }
        bool done = !Components.Any(c => c.Hits >= 0 && c.Hits < c.Def.Hits && RepairClass(c.Def) >= 0);

        // sections, worst first, 0x424bd0
        if (boarded && CrewCount(TeamId, CompType.SecurityCrew) < Components.Where(c => c.Def.IsCrew && World.IsEnemy(c.Team, TeamId)).Sum(c => c.CrewCount)) return done;
        float rate = crews.Sum(c => c.Hits / c.Def.Hits * c.Def.RepairSkill) / 60 * 0.5714286f / Mul(Mod.RepairTime);
        for (float limit = 0.25f; limit <= 1; limit += 0.25f)
            foreach (var s in Sections)
                if (!s.Destroyed && s.Hits < s.MaxHits && s.Hits / s.MaxHits < limit) { s.Hits = MathF.Min(s.MaxHits, s.Hits + rate); return false; }
        return done;
    }

    static int RepairClass(ComponentDef d) => d.RepairSeconds <= 0 ? -1 : d.IsWeapon ? 1 : Array.FindIndex(repairOrder, r => r.Contains(d.Type));

    /// <summary>One crew per damaged component, 0x424910.</summary>
    void AssignRepairs(List<Component> crews)
    {
        foreach (var c in Components)
            if (c.RepairedBy is { } r && (!crews.Contains(r) || c.Destroyed)) { r.Repairing = null; c.RepairedBy = null; }
        if (crews.TrueForAll(c => c.Repairing != null)) return;
        var broken = Components.Where(c => c.Hits >= 0 && c.Hits < c.Def.Hits && c.RepairedBy == null && RepairClass(c.Def) >= 0)
            .OrderBy(c => RepairClass(c.Def)).ToList();
        // with full impulse but no warp at all, warp drive goes first unless the shields are below half
        bool shieldsLow = ShieldMax > 0 && (ShieldFore + ShieldAft) / ShieldMax < 0.5f;
        var warp = Components.Where(c => c.Def.Type is CompType.WarpCore or CompType.WarpNacelle).ToList();
        bool warpFirst = MaxImpulseSpd == MaxImpulse && warp.Count > 0 && warp.TrueForAll(c => !c.Works);
        foreach (var crew in crews)
        {
            if (crew.Repairing != null) continue;
            var c = (shieldsLow ? broken.Find(b => b.Def.Type == CompType.Shields) : null)
                ?? (warpFirst ? broken.Find(b => RepairClass(b.Def) == 5) : null) ?? broken.FirstOrDefault();
            if (c == null) return;
            broken.Remove(c);
            crew.Repairing = c; c.RepairedBy = crew;
        }
    }
}
