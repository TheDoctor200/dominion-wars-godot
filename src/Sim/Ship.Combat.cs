using System;
using System.Linq;
using System.Numerics;
using DW.Formats;

namespace DW.Sim;

public sealed partial class Ship
{
    public Ship? Target;
    public int TargetId => Target?.Id ?? -1;
    public FireRule FireRule = FireRule.AtWill;
    public Tactic Tactic;
    public AimAt AimAtSystem;
    public float AttackRangeInit;            // range at which an attacker stops closing in
    public float PursuitRange;               // player's choice for it, 0 = weapon range
    bool trigger;                            // one volley for FireRule OnMark / InSight
    int lastBeam = -1000, lastTorpedo = -1000;
    int targetStill;                         // ticks the target has been at rest
    internal int SectionHit = 1;             // section the next damage goes to (ship+0x288)
    public int ShotsHit, ShotsMissed;

    /// <summary>Gives every weapon a target it can hit right now, 0x40ae70.</summary>
    void Acquire()
    {
        float max = MaxWorkingWeaponRange;
        foreach (var w in Weapons) w.Target = null;
        foreach (var o in World.Ships)
        {
            if (o == this || (o.Sight[TeamId] & Sim.Sight.CanAttack) == 0) continue;
            bool main = o == Target;
            if (main) targetStill = o.CurrentSpeed == 0 ? targetStill + 1 : 0;
            if (!main && (o.AtWarp != AtWarp || AmCloaked)) continue;
            float d = FlatDistance(o.Pos, Pos);
            if (d > max || MathF.Abs(MathF.Atan2(o.Pos.Y - Pos.Y, d)) > MathF.PI / 4) continue;
            float bearing = Bearing(o.Pos);
            foreach (var w in Weapons)
            {
                if (!w.Ready || !w.Works || d > w.Range) continue;
                float facing = w.Mount?.Facing ?? 0;
                // with a target ordered, forward weapons wait for it; the others take whatever comes into their arc
                if (Target != null && (facing == 0 && !main || w.Target == Target)) continue;
                if (!main && w.Target != null) continue;
                if (InArc(bearing, facing, w.Mount?.ArcWidth ?? 360)) w.Target = o;
            }
        }
    }

    /// <summary>0x40bfa0.</summary>
    internal static bool InArc(float bearing, float facing, float width) => MathF.Abs(Wrap180(bearing - facing)) <= width / 2;

    /// <summary>0x40b1c0.</summary>
    void Fire()
    {
        // between shots a ship waits 45 ticks (beams) and 30 ticks (torpedoes); starbases do not
        bool gated = Category != ObjCategory.Starbase;
        bool beams = !gated || World.TickCount >= lastBeam + 45, torpedoes = !gated || World.TickCount >= lastTorpedo + 30;
        float roll = -1;                     // < 0: every weapon rolls for itself
        switch (FireRule)
        {
            case FireRule.AtWill: break;
            case FireRule.OnMark or FireRule.InSight:
                if (!trigger) return;
                trigger = false;
                roll = World.Rand01();
                if (FireRule == FireRule.OnMark) beams = torpedoes = true;
                break;
            case FireRule.Alpha:
                if (!VolleyReady()) return;
                roll = World.Rand01();
                break;
            default: return;
        }
        Vector3? miss = null;                // one roll for all: all miss by the same amount
        int targetSection = -1;
        if (beams) Volley(Beams);
        if (torpedoes) Volley(Torpedoes);

        void Volley(System.Collections.Generic.List<Weapon> list)
        {
            int pulses = 0;
            bool pulseHit = false;
            foreach (var w in list)
            {
                if (w.Target is not { } t || !w.Ready || !w.Works) continue;
                if (FireRule != FireRule.OnMark && (FriendInLine(t) || !World.ClearOfRocks(Pos, t.Pos, Class.Radius))) continue;
                bool pulse = w.Def.Type == CompType.PulsePhaser, hit;
                if (pulses == 1 && !pulse) { if (FireRule == FireRule.AtWill) return; pulses = 0; }
                if (pulse && pulses == 1) hit = pulseHit;         // pulse phasers fire in pairs
                else hit = HitChance(w, t) >= (roll < 0 ? World.Rand01() : roll);
                int section = t == Target ? targetSection >= 0 ? targetSection : targetSection = t.PickSection() : t.PickSection();
                var aim = t.SectionCenter(section);
                if (!hit)
                {
                    aim = (roll >= 0 || pulses == 1) && miss is { } shared ? shared : MissPoint(t);
                    miss = aim;
                }
                Launch(w, t, hit, aim, section);
                if (list == Beams) lastBeam = World.TickCount; else lastTorpedo = World.TickCount;
                if (pulse) { pulseHit = hit; pulses = (pulses + 1) % 2; if (pulses == 1) continue; }
                if (FireRule == FireRule.AtWill) return;
            }
        }
    }

    /// <summary>Alpha strike: every forward weapon that is switched on has recharged, 0x49a9b0.</summary>
    bool VolleyReady() => Weapons.All(w => (w.Mount?.Facing ?? 0) != 0 || w.Ready || (w.Def.IsBeam ? BeamsOff : TorpedoesOff));

    /// <summary>A friendly ship in the line of fire, 0x40d080.</summary>
    bool FriendInLine(Ship target)
    {
        foreach (var o in World.Ships)
            if (o != this && o != target && o.StopsShots && !World.IsEnemy(TeamId, o.TeamId) && o.Crossed(Pos, target.Pos)) return true;
        return false;
    }

    /// <summary>Chance to hit, 0x40b9d0: weapon accuracy by distance, captain, devices, and how the two ships move.</summary>
    public float HitChance(Weapon w, Ship t)
    {
        float d = FlatDistance(t.Pos, Pos);
        float a = w.Def.Accuracy[d <= 1000 ? 0 : d <= 5000 ? 1 : d <= 10000 ? 2 : d <= 15000 ? 3 : 4];
        float skill = Captain == null ? 0 : World.Data.CaptainAccuracy(Captain.Def.TacticSkill); // 0x49d1f0; every ship of a layout has one, tests need not
        a += skill + Add(Mod.Accuracy) + t.Class.Race switch
        {
            Race.Federation => Add(Mod.AccuracyVsFederation),
            Race.Klingon => Add(Mod.AccuracyVsKlingon),
            Race.Cardassian => Add(Mod.AccuracyVsCardassian),
            Race.JemHadar => Add(Mod.AccuracyVsJemHadar),
            _ => 0,
        };
        // 0x40b890: crossing courses and different speeds make it harder, a target at rest for 5 s is easy
        float cross = MathF.Abs(Wrap180(Yaw - t.Yaw));
        cross = MathF.Min(cross, 180 - cross);
        a += targetStill / 300 - MathF.Min(0.5f, cross * MathF.Min(8, MathF.Abs(CurrentSpeed - t.CurrentSpeed)) / 3240 * 0.5f) * skill;
        return World.EnemyOfPlayer(this) ? a * World.Handicap(0.2f) : a;
    }

    /// <summary>A shot that misses is aimed at the upper or lower edge of the target, 0x40b720. Coming in level it may still strike the
    /// highest or lowest section there, and then does damage like any other.</summary>
    Vector3 MissPoint(Ship t)
    {
        bool top = World.Rand(2) != 0;
        return t.Class.Shape is { } shape ? t.ToWorld(shape.Edge(top, World.Rand01())) : t.Pos + new Vector3(t.Class.Radius);
    }

    /// <summary>State bits 0x64000 (hidden, drifting, gone) let shots through; the wreck of a station does not.</summary>
    internal bool StopsShots => !Hidden && !Dying && !Dead;

    /// <summary>The segment passes through the box around the model.</summary>
    internal bool Crossed(Vector3 a, Vector3 b) =>
        Class.Shape is { } shape ? shape.Crosses(ToLocal(a), ToLocal(b)) : World.SegmentNear(a, b, Pos, Class.Radius);

    /// <summary>First section whose box the segment passes through, -1 for none.</summary>
    internal int SectionCrossed(Vector3 a, Vector3 b)
    {
        if (Class.Shape is not { } shape) return 1;
        a = ToLocal(a); b = ToLocal(b);
        for (int i = 0; i < 4; i++) if (!Sections[i].Destroyed && shape.Crosses(a, b, i)) return i;
        return -1;
    }

    /// <summary>Middle of a section, of the hull when it is gone.</summary>
    internal Vector3 SectionCenter(int section) => Class.Shape is { } shape ? ToWorld(shape.Center(Sections[section].Destroyed ? 1 : section)) : Pos;

    /// <summary>Section a shot is aimed at, 0x40b100.</summary>
    int PickSection()
    {
        float r = World.Rand01(), sum = 0;
        for (int i = 0; i < 4; i++)
            if (r <= (sum += Class.SectionHitChance[i])) return Sections[i].Destroyed ? 1 : i;
        return 1;
    }

    /// <summary>0x49aea0.</summary>
    void Launch(Weapon w, Ship t, bool hit, Vector3 aim, int section)
    {
        w.Cooldown = w.Def.Recharge * (World.EnemyOfPlayer(this) ? 2 - World.Handicap(0.2f) : 1);
        Decloak();
        if (hit) ShotsHit++; else ShotsMissed++;
        var from = ToWorld(w.Point);
        var dir = aim == from ? default : Vector3.Normalize(aim - from);
        var s = new Shot
        {
            Id = World.NextId(), Weapon = w, Def = w.Def, Source = this, Target = t, Hits = hit, AimedSection = section, AimAt = AimAtSystem,
            AimPoint = aim, Pos = from, PrevPos = from, Origin = from, Velocity = dir * (w.Def.Speed / 60),
        };
        if (!s.IsBeam) s.AimPoint = t.ToLocal(aim);
        if (s.IsPulse) s.Pos += dir * 400;   // the first of three bolts, 200 apart
        World.Shots.Add(s);
        Raise(w.Def.IsBeam ? SimEventType.WeaponFired : SimEventType.TorpedoLaunched, t, hit ? 1 : 0, w, s);
    }

    /// <summary>A shot arrives and hits the section SectionHit, 0x49d140.</summary>
    internal void TakeShot(Shot s, float damage)
    {
        if (!Alive) return;
        World.Teams[s.Source.TeamId].Stats.Hits++;
        TimeLastHit = World.TickCount;
        LastHitBy = s.Source.Id;
        Damage(s.Source, damage, s);
    }

    /// <summary>Beams of ships hit harder the bigger the ship, 0x486d40.</summary>
    static float BeamScale(Shot? s) => s is { Def.IsBeam: true } ? (s.Source.Class.Size - 3) * 0.121f + 1 : 1;

    /// <summary>Damage to shields and hull, 0x486d40. Without an attacker it comes from the front.</summary>
    internal void Damage(Ship? attacker, float damage, Shot? shot)
    {
        damage *= BeamScale(shot);
        if (TeamId == World.PlayerTeam) damage *= World.Handicap(0.2f);
        bool aft = shot != null && MathF.Abs(Bearing(shot.Pos)) > 90; // 0x40bf10: where the shot is, for beams too
        ref float shield = ref aft ? ref ShieldAft : ref ShieldFore;
        if (ShieldActiveStat && shield > 0 && damage > 0)
        {
            float soak = MathF.Min(shield, damage);
            shield -= soak;
            damage -= soak;
            Raise(SimEventType.ShieldHit, attacker, soak, shot: shot);
        }
        if (damage > 0)
        {
            int i = SectionHit;
            for (int n = 0; Sections[i].Destroyed; i = (i + 1) % 4) if (++n >= 4) return;
            HitSection(i, damage, attacker, shot);
            if (attacker != null) { AddXp(Xp.HitTaken); attacker.AddXp(Xp.ShotHit); }
        }
        if (!(Sections[1].Hits < 0) || Dying || Dead || Wreck) return;
        attacker?.AddXp(Xp.ShipDestroyed, Class.Size);
        Die(attacker);
    }

    /// <summary>0x486510.</summary>
    void HitSection(int i, float damage, Ship? attacker, Shot? shot)
    {
        var s = Sections[i];
        s.Hits = MathF.Max(0, s.Hits - damage);
        Raise(SimEventType.HullHit, attacker, damage, shot: shot);

        // collisions and nebulae wreck components as if the ship had been hit by its own first beam
        var def = shot?.Def ?? (attacker ?? this).Beams.FirstOrDefault()?.Def;
        if (def is { ComponentDamage: > 0 })
        {
            float d = def.ComponentDamage * BeamScale(shot);
            if (shot == null || shot.AimAt == AimAt.Ship || !HitAimedSystem(i, d, shot.AimAt, attacker)) HitComponents(i, d, attacker);
        }
        if (shot?.Def.Type is CompType.BreenDisabler or CompType.DisableBeam && Category != ObjCategory.Starbase)
            Disable((5 - Class.Size) * 60 + 300, attacker);
        if (s.Hits <= 0) DestroySection(i, attacker);
    }

    void DestroySection(int i, Ship? attacker)
    {
        Sections[i].Hits = -1;
        foreach (var c in Components.Where(c => c.Section == i && !c.Destroyed).ToArray())
        {
            LoseComponent(c, -1, attacker);
            attacker?.AddXp(Xp.ComponentDestroyed);
        }
        Raise(SimEventType.SectionDestroyed, attacker, i);
    }

    /// <summary>Aimed fire: goes on through matching systems, first in the section hit, then anywhere (0x486210, 0x485fc0).</summary>
    bool HitAimedSystem(int section, float damage, AimAt aim, Ship? attacker)
    {
        bool any = false;
        while (damage > 0)
        {
            var all = Components.Where(c => c.Hits > 0 && Matches(c.Def)).ToList();
            var here = all.FindAll(c => c.Section == section);
            if (here.Count > 0) all = here;
            if (all.Count == 0) break;
            damage = HitComponent(all[World.Rand(all.Count)], damage, attacker);
            any = true;
        }
        return any;

        bool Matches(ComponentDef d) => aim switch
        {
            AimAt.Shields => d.Type == CompType.Shields,
            AimAt.Weapons => d.IsWeapon,
            AimAt.Engines => d.Type is CompType.ImpulseDrive or CompType.WarpCore or CompType.WarpNacelle,
            AimAt.Transporters => d.Type == CompType.Transporter,
            _ => false,
        };
    }

    /// <summary>0x485c50: every second hit reaches components; the healthier the section, the fewer can be reached.</summary>
    void HitComponents(int section, float damage, Ship? attacker)
    {
        if (World.Rand01() > 0.5f) return;
        float health = Sections[section].Hits / Sections[section].MaxHits;
        int depth = health <= 0.25f ? 1 : health <= 0.5f ? 2 : health <= 0.75f ? 3 : 4;
        while (damage > 0)
        {
            var c = Components.Find(c => c.Section == section && c.Hits > 0 && c.Def.Depth == 5);
            if (c == null)
            {
                var all = Components.FindAll(c => c.Section == section && c.Hits > 0 && c.Def.Depth >= depth);
                if (all.Count == 0) return;
                c = all[World.Rand(all.Count)];
            }
            damage = HitComponent(c, damage, attacker);
        }
    }

    /// <summary>Damages one component and returns what is left over.</summary>
    float HitComponent(Component c, float damage, Ship? attacker)
    {
        if (c.Def.Type == CompType.Shields) damage *= Mul(Mod.ShieldComponentDamage);
        float rest = MathF.Max(0, damage - c.Hits);
        LoseComponent(c, MathF.Max(0, c.Hits - damage), attacker);
        return rest;
    }

    void LoseComponent(Component c, float hits, Ship? attacker)
    {
        bool worked = c.Works;
        c.Hits = hits;
        if (worked && !c.Works)
        {
            Raise(SimEventType.ComponentDisabled, attacker, c: c);
            if (c.Def.Type == CompType.Cloak && !Components.Any(o => o.Def.Type == CompType.Cloak && o.Works)) Decloak();
        }
        if (c.Def.IsCrew && c.CrewCount < 1) KillCrew(c);
    }

    void KillCrew(Component c) { Detach(c); Raise(SimEventType.CrewKilled, c: c); }

    /// <summary>0x4869d0.</summary>
    internal void Die(Ship? by)
    {
        CancelDock();
        foreach (var o in World.Ships) if (o.Target == this) o.Target = null;
        CancelTransport();
        Target = null;
        AmEvading = AmCloaked = Sweeping = false;
        ShieldActiveStat = false;
        Sections[1].Hits = -1;
        AbsoluteSpeed = FacingSpeed = CurrentSpeed = DesiredSpeed = 0;
        if (Class.IsDock && World.Ships.Exists(s => s.DockShip == this)) { Wreck = true; Vel = default; } // 0x40d7e0: stays while ships are docked
        else
        {
            Dying = true;
            deathTimer = 180 + World.Rand(300);
            float light = 6 - Class.Size;
            spinYaw = (World.RandSigned() * 0.2f + 0.3f) * light;
            spinRoll = (World.RandSigned() * 0.1f + 0.1f) * light;
            if (Vel.X == 0 && Vel.Z == 0) Vel = new(World.RandSigned() * light * 2, 0, World.RandSigned() * light * 2);
            Vel.Y = -1e-6f;
        }
        respawnTimer = RespawnDelay();
        Raise(SimEventType.ShipDestroyed, by);
    }

    /// <summary>0x486810.</summary>
    int RespawnDelay()
    {
        var o = World.Respawn;
        if ((o & RespawnOptions.WeaponPlatforms) != 0 && Category == ObjCategory.WeaponPlatform) return 600;
        if ((o & RespawnOptions.InDocks) != 0 && Category != ObjCategory.Other) return 600;
        if ((o & RespawnOptions.Players) != 0 && World.Teams[TeamId].Human && Class.Selectable
            && ((o & RespawnOptions.PlayersLastShip) == 0 || !World.Ships.Any(s => s.TeamId == TeamId && s.Class.Selectable && s.Alive))) return 300;
        return (o & RespawnOptions.Npcs) != 0 && !World.Teams[TeamId].Human ? 300 : 0;
    }

    /// <summary>0x4806f0: the wreck tumbles and sinks, blows up and vanishes, and may come back.</summary>
    void TickDeath()
    {
        if (Dying)
        {
            Yaw = Wrap360(Yaw + spinYaw);
            Roll = Wrap360(Roll + spinRoll);
            Vel.Y -= 0.0021694445f;
            Pos += Vel;
            if (--deathTimer == 30) Raise(SimEventType.ShipExploded);
            if (deathTimer > 0) return;
            Dying = false;
            Dead = true;
            Raise(SimEventType.ShipRemoved);
            return;
        }
        if (!Dead || respawnTimer == 0 || --respawnTimer > 0) return;
        if ((World.Respawn & RespawnOptions.InDocks) != 0 && Category is not (ObjCategory.Starbase or ObjCategory.Other))
        {
            var dock = World.Ships.Find(s => s.TeamId == TeamId && s.Alive && s.FreeRing(Class.Size) != null);
            if (dock == null) { respawnTimer = 1; return; }
            if (Category == ObjCategory.Ship)
            {
                Build(StartPos, 0);
                for (int i = 0; i < 4; i++) Sections[i].Hits = i == 1 ? 1 : -1;
                PutIntoDock(dock, dock.FreeRing(Class.Size)!);
                Raise(SimEventType.ShipRespawned);
                return;
            }
        }
        Build(StartPos, 0);
        Raise(SimEventType.ShipRespawned);
    }

    /// <summary>0x487070: everything within seven radii takes a share of the hull points that were left.</summary>
    public void SelfDestruct()
    {
        if (!Alive) return;
        float range = Class.Radius * 7, power = Sections.Sum(s => MathF.Max(0, s.Hits));
        Raise(SimEventType.SelfDestruct);
        foreach (var o in World.Ships)
        {
            float d = Vector3.Distance(o.Pos, Pos);
            if (o == this || !o.Alive || d >= range) continue;
            o.TimeLastHit = World.TickCount;
            o.LastHitBy = Id;
            o.Damage(this, (range - d) / range * power, null);
        }
        Die(this);
    }
}
