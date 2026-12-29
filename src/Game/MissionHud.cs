using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using DW.Game.Ui;
using DW.Sim;
using Godot;
using Num = System.Numerics;
using Ship = DW.Sim.Ship;

namespace DW.Game;

/// <summary>What the command panel shows of a running mission.</summary>
public sealed class MissionHud(MissionView view) : IHudModel
{
    static readonly Color Foe = Page.Rgb(0xcf3637), Neutral = Page.Rgb(0xb4b6b5), Friend = Page.Rgb(0x35b04a);
    Battle B => view.Battle;

    public IReadOnlyList<HudShip> Fleet => [.. view.Commanded.Select(Controls)];
    public HudShip? Active => view.Active is { } s ? Controls(s) : null;

    public HudObject? Shown
    {
        get
        {
            if (view.Shown is not { } s) return null;
            // the scales start at 0x4eb8b8, 0x4e9160, 0x4e810c, 0x4e9164, 0x4e8110, 0x4e8114 and grow with what the battle (weapons, shields) or this window shows
            foreach (var o in B.World.Ships) (Best[0], Best[1]) = (Math.Max(Best[0], o.Weapons.Sum(w => w.Def.Damage)), Math.Max(Best[1], o.ShieldMax));
            HudBar Bar(int i, float value, float max) { Best[i] = Math.Max(Best[i], max); return new(Math.Max(0, value) / Best[i], max / Best[i]); }
            HudBar Hits(int i, IEnumerable<ShipSection> sections, params CompType[] types) => Bar(i,
                sections.Sum(x => Math.Max(0, x.Hits)) + s.Components.Where(c => types.Contains(c.Def.Type)).Sum(c => Math.Max(0, c.Hits)),
                sections.Sum(x => x.MaxHits) + s.Components.Where(c => types.Contains(c.Def.Type)).Sum(c => c.Def.Hits));
            bool known = s.TeamId == MissionView.MyTeam || (s.Sight[MissionView.MyTeam] & Sight.CanScan) != 0;
            return new(s.Name, s.Class.Size, !known ? [] :
            [
                // 0x49c430: a weapon counts as far as it is loaded
                Bar(0, s.Weapons.Where(w => w.Works).Sum(w => w.Def.Damage * (w.Def.Recharge == 0 ? 1 : Math.Max(0, 1 - w.Cooldown / w.Def.Recharge))), s.Weapons.Sum(w => w.Def.Damage)),
                Bar(1, s.ShieldFore + s.ShieldAft, s.ShieldMax),
                Hits(2, s.Sections.Skip(2), CompType.ImpulseDrive, CompType.WarpCore, CompType.WarpNacelle), Hits(3, s.Sections),     // 0x47df30, 0x4850e0
                Bar(4, s.CrewCount(s.TeamId), s.CrewCount(s.TeamId)), Hits(5, [], CompType.Transporter),
            ]);
        }
    }
    /// <summary>Full length of the bars 0x47dfe0. Static as in the exe: after a battle at a station the bars stay shorter.</summary>
    static readonly float[] Best = [80, 90, 140, 350, 400, 8];

    public HudHull? Enemy => view.Active?.Target is { } t ? Hull(t) : null;

    public HudTransport? Transport
    {
        get
        {
            if (view.Active is not { TransportTarget: { } t } s) return null;
            var why = new List<int>();
            bool foe = B.World.IsEnemy(t.TeamId, s.TeamId);
            if (!s.Components.Any(c => c.Def.Type == CompType.Transporter && c.Works)) why.Add(0x49b);
            if (World.Distance(s, t) > Math.Max(s.CurrentVisualRange, s.CurrentSensorRange)) why.Add(0x498);
            if (foe && !s.TransportShieldBypass && t.ShieldMax > 0 && Math.Min(t.ShieldFore, t.ShieldAft) / t.ShieldMax >= 0.1f) why.Add(0x495);
            if (s.AmCloaked) why.Add(0x496);
            if (t.AmCloaked) why.Add(0x497);
            if (s.AtWarp != t.AtWarp) why.Add(0x499);
            if (foe && t.CrewCount(s.TeamId) >= t.CrewCapacity && !t.IsGround) why.Add(0x49a);
            return new(ColorOf(t), why, (t.Sight[MissionView.MyTeam] & Sight.CanScan) != 0 || t.TeamId == MissionView.MyTeam ? t.CrewCount(t.TeamId) : -1)
            {
                Race = (int)(t.IsGround ? B.World.Teams[t.TeamId].Race : t.Class.Race), Foe = foe, Shielded = foe && why.Contains(0x495),
                Own = [.. Crews.Select(k => t.Components.Where(c => c.Def.Type == k && c.Team == s.TeamId && c.Selected == TransportState.Idle).Sum(c => c.CrewCount))],
                Fight = Fight(t), Cargo = CargoOf(t),
            };
        }
    }

    public IReadOnlyList<HudBlip> Blips
    {
        get
        {
            var list = new List<HudBlip>();
            foreach (var o in B.World.Objects)
                if (o.Kind is MapObjectKind.Nebula or MapObjectKind.Planet or MapObjectKind.Asteroid)
                    list.Add(new(B.World.Grounds.Find(g => g.Pos == o.Pos && (g.Sight[MissionView.MyTeam] & Sight.CanTransport) != 0)?.Id ?? 0, o.Kind == MapObjectKind.Nebula ? HudIcon.Nebula : o.Kind == MapObjectKind.Planet ? HudIcon.Planet : HudIcon.Dot, Flat(o.Pos),
                        o.Kind == MapObjectKind.Nebula ? Page.Rgb(0xb040e0) : Page.Rgb(o.Kind == MapObjectKind.Planet ? 0xd67b39u : 0x807060u), o.Radius));
            foreach (var m in B.Markers)
                if (!m.Hidden) list.Add(new(m.Id, m.Type switch { 1 or 2 or 3 or 4 => HudIcon.Objective1 + m.Type - 1, 6 => HudIcon.Exit, _ => HudIcon.Nav }, Flat(m.Pos), Colors.White));
            foreach (var s in B.World.Ships)
            {
                if (s.Hidden || s.Dead || s.Dying) continue;
                var f = s.Sight[MissionView.MyTeam];
                if (MissionView.Seen(s)) list.Add(new(s.Id, HudIcon.Ship, Flat(s.Pos), ColorOf(s), s.Class.Radius, Mathf.DegToRad(s.Yaw), s.TeamId == MissionView.MyTeam && s.IsPlayer ? s.CurrentSensorRange : 0, view.Selected.Contains(s)));
                else if ((f & (Sight.SensorEnergy | Sight.SensorMass | Sight.WarpSignature | Sight.Sweeping)) != 0) list.Add(new(s.Id, HudIcon.Unknown, Flat(s.Pos), Colors.White));
            }
            return list;
        }
    }

    static Vector2 Flat(Num.Vector3 p) => new(p.X - World.Center, p.Z - World.Center);
    static Color OwnColor => Page.Rgb(Screens.State.Skirmish != null ? SkirmishPage.TeamColors[MissionView.MyTeam] : UiArt.Dominion ? 0xe0c050u : 0x576dff);
    public Color ColorOf(Ship s) => Screens.State.Skirmish != null ? Page.Rgb(SkirmishPage.TeamColors[s.TeamId])      // 0x458e70
        : s.TeamId == MissionView.MyTeam ? OwnColor : B.World.IsEnemy(MissionView.MyTeam, s.TeamId) || B.World.IsEnemy(s.TeamId, MissionView.MyTeam) ? Foe
        : s.Wreck ? Neutral : Friend;

    public Vector2 MapCenter => Camera;
    public Vector2 Camera => Flat(view.Center);
    public float CameraHeading => Mathf.DegToRad(view.Heading);
    public float MapRadius => B.World.Radius;
    public IReadOnlyList<(string Text, Color Color)> Messages => [.. view.Lines.Where(l => l.Typed > 0).Select(l =>
    {
        byte v = (byte)(220 * Math.Clamp(1 - (B.World.TickCount - l.Until) / 120f, 0, 1));
        return (l.Text[..l.Typed], Color.Color8(v, v, 0));
    })];

    static float Share(ShipSection x) => x.Hits / x.MaxHits;

    static HudHull Hull(Ship s) => new(s.Class.Index, Share(s.Sections[0]), Share(s.Sections[1]), Share(s.Sections[2]), Share(s.Sections[3]),
        s.ShieldMax > 0 && s.ShieldActiveStat ? Math.Clamp(s.ShieldFore / (s.ShieldMax * s.ShieldRatio), 0, 1) : 0,
        s.ShieldMax > 0 && s.ShieldActiveStat ? Math.Clamp(s.ShieldAft / (s.ShieldMax * (1 - s.ShieldRatio)), 0, 1) : 0, s.ShieldRatio,
        Math.Min(8, s.Class.Mounts.Count(m => m.Component.Type == CompType.Shields)));

    static HudSpeed SpeedOf(float classUnits, Ship s) => classUnits < 0.05f ? HudSpeed.Stop : classUnits > s.MaxImpulse + 0.1f ? HudSpeed.Warp
        : classUnits >= s.MaxImpulse - 0.1f ? HudSpeed.Full : classUnits <= 1.55f ? HudSpeed.Quarter : classUnits <= 3.05f ? HudSpeed.Half : HudSpeed.ThreeQuarters;

    HudShip Controls(Ship s)
    {
        bool Broken(Func<ComponentDef, bool> which) { foreach (var c in s.Components) if (which(c.Def) && !c.Works) return true; return false; }
        bool Has(CompType t) { foreach (var c in s.Components) if (c.Def.Type == t) return true; return false; }
        var damaged = HudDamage.None;
        void Flag(HudDamage f, bool on) { if (on) damaged |= f; }
        Flag(HudDamage.Torpedoes, Broken(d => d.IsTorpedo)); Flag(HudDamage.Phasers, Broken(d => d.IsBeam)); Flag(HudDamage.Shields, Broken(d => d.Type == CompType.Shields));
        Flag(HudDamage.Sweep, Broken(d => d.Type == CompType.LongSensor)); Flag(HudDamage.Scan, Broken(d => d.Type == CompType.ShortSensor));
        Flag(HudDamage.Transporter, Broken(d => d.Type == CompType.Transporter)); Flag(HudDamage.Engines, Broken(d => d.Type == CompType.ImpulseDrive));
        Flag(HudDamage.Warp, Broken(d => d.Type is CompType.WarpCore or CompType.WarpNacelle)); Flag(HudDamage.Cloak, Broken(d => d.Type == CompType.Cloak));

        static float Charge(Weapon w) => !w.Works ? 0 : Math.Clamp(1 - w.Cooldown / Math.Max(0.01f, w.Def.Recharge), 0, 1);
        static bool Aft(Weapon w) => Math.Abs(w.Mount?.Facing ?? 0) > 90;
        float[]? torpedoes = s.Torpedoes.Count == 0 ? null : [Row(false), Row(true)];
        float Row(bool aft) => s.Torpedoes.Where(w => Aft(w) == aft).Select(Charge).DefaultIfEmpty(0).Max();
        int Crew(CompType t, bool away) => s.Components.Where(c => c.Def.Type == t && c.Team == s.TeamId && (c.Selected != TransportState.Idle) == away).Sum(c => c.CrewCount);
        bool canWarp = (s.Sight[s.TeamId] & Sight.CanWarp) != 0;

        return new HudShip(s.Id, Hull(s), s.Captain?.Def.Name is { Length: > 0 } ? CaptainName(s) : s.Name, s.Captain is { } k ? Screens.Roster.Captains[k.Def.Index].Portrait : 0)
        {
            Selected = MissionView.Current!.Selected.Contains(s), Speed = SpeedOf(s.CurrentSpeed / Ship.SpeedUnit, s), OrderedSpeed = SpeedOf(s.SetSpeed, s),
            MaxSpeed = canWarp && s.MaxImpulseSpd >= s.MaxImpulse ? HudSpeed.Warp : SpeedOf(s.MaxImpulseSpd, s), ClassSpeed = s.Class.MaxWarp > 0 ? HudSpeed.Warp : HudSpeed.Full,
            Damaged = damaged, Stance = (int)s.FireRule, Attack = (int)s.Tactic, Target = (int)s.AimAtSystem, Range = (int)s.PursuitRange, PoweredDown = s.SystemsOff,
            Guarding = s.GuardObject != 0, CanCloak = Has(CompType.Cloak), Cloaked = s.AmCloaked || s.CloakTimer > 0, CanBoostShields = s.ShieldMax > 0, ShieldsBoosted = s.ShieldsReinforced,
            CanSweep = (s.Sight[s.TeamId] & Sight.CanSweep) != 0, TorpedoesArmed = !s.TorpedoesOff, PhasersArmed = !s.BeamsOff, Torpedoes = torpedoes,
            Phasers = s.Beams.Count == 0 ? null : [.. s.Beams.Take(6).Select(Charge)],
            Crew = [.. Crews.Select(t => Crew(t, false))], CrewAway = [.. Crews.Select(t => Crew(t, true))], Race = (int)s.Class.Race, Fight = Fight(s),
            Cargo = CargoOf(s),
        };
    }

    static readonly CompType[] Crews = [CompType.BridgeCrew, CompType.RepairCrew, CompType.SecurityCrew];

    static HudCargo[] CargoOf(Ship s) => [.. s.Devices.Select(d => new HudCargo(d.Def.Name, Math.Max(0, d.Def.Icon), Math.Max(0, d.Fuse / 60), d.Selected != TransportState.Idle))];

    /// <summary>The player's people on a ship and those who fight them, 0x485460.</summary>
    (int, int, Color, Color) Fight(Ship s)
    {
        var foes = s.Components.Where(c => c.Def.IsCrew && c.CrewCount > 0 && B.World.IsEnemy(c.Team, MissionView.MyTeam)).ToList();
        int ours = s.CrewCount(MissionView.MyTeam);
        return ours == 0 || foes.Count == 0 ? default : (ours, foes.Sum(c => c.CrewCount), OwnColor, Screens.State.Skirmish != null ? Page.Rgb(SkirmishPage.TeamColors[foes[0].Team]) : Foe);
    }

    static string CaptainName(Ship s) => Screens.Strings[Screens.Roster.Captains[s.Captain!.Def.Index].ShortName];
}
