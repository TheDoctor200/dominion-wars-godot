using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DW.Formats;
using DW.Sim;

static class SimTests
{
    static ShipData? data;
    static ShipData Data(GameData d) => data ??= new ShipData(d);
    static readonly Vector3 Mid = new(World.Center);

    static void Near(float got, float want, float tolerance, string what) =>
        Check.That(MathF.Abs(got - want) <= tolerance, $"{what}: {got}, expected {want}");

    static void Run(World w, int ticks) { for (int i = 0; i < ticks; i++) w.Tick(); }

    /// <summary>A running ship with nobody else around.</summary>
    static (World, Ship) Alone(GameData d, string cls)
    {
        var w = new World(Data(d));
        return (w, w.AddShip(Data(d).Class(cls), 0, Mid));
    }

    public static void DataParses(GameData g)
    {
        var d = Data(g);
        Check.That(d.Classes.Count == 51 && d.Captains.Count == 60 && d.Components.Count == 126 && d.Commendations.Count == 26 && d.Points.Count == 330,
            $"counts {d.Classes.Count} {d.Captains.Count} {d.Components.Count} {d.Commendations.Count} {d.Points.Count}");
        foreach (var c in d.Classes)
        {
            Check.That(c.Name.Length > 0 && c.DisplayName.Length > 0, $"class {c.Index} has no name");
            Check.That(c.Size is >= 1 and <= 5 && c.Radius is > 50 and < 20000 && c.Mass > 0 && c.Sections[1].Hits > 0, $"class {c.Name}");
            Check.That(c.MaxImpulse is >= 0 and < 20 && c.MaxWarp is >= 0 and < 100 && (int)c.Race is >= 0 and <= 10, $"class {c.Name} speed");
            foreach (var m in c.Mounts) Check.That(m.Section is >= -1 and < 100, $"class {c.Name} mount section {m.Section}");
        }
        foreach (var c in d.Components) Check.That(!c.IsWeapon || c is { Recharge: > 0, Range: > 0, Damage: > 0, Speed: > 0 }, $"weapon {c.Index} {c.Name}");
        foreach (var c in d.Captains)
            Check.That(c.Name.Length > 0 && c.FullName.Length > 0 && c.Rank is >= 1 and <= 5 && c.TacticSkill is >= 0 and <= 100 && c.Traits.Length == 10, $"captain {c.Index} {c.Name}");
        Check.That(d.ShipsForSale.All(o => o.ClassIndex < 51 && o.Name.Length > 0) && d.CaptainsForHire.All(o => o.Index < 60), "shop lists");
        var defiant = d.Class("Defiant");
        Check.That(defiant is { Size: 2, Race: Race.Federation, Cost: 6000, Radius: 287 } && defiant.Sections[1].Hits == 105, "Defiant values");
        Near(d.CaptainAccuracy(94), 0.8f, 0, "captain accuracy"); // step table: 90 -> .8, 95 -> .85
    }

    public static void ReachesImpulseSpeedAtTheClassRate(GameData d)
    {
        var (w, s) = Alone(d, "Galaxy");
        s.MoveTo(Mid + new Vector3(0, 0, 60000));
        Run(w, 60);
        Check.That(s.CurrentSpeed > 0 && s.Pos.Z > Mid.Z, "does not move");
        Run(w, 300);
        Near(s.AbsoluteSpeed, 5.8f * 4.5f, 0.05f, "Galaxy full impulse, units per tick");
        float z = s.Pos.Z;
        Run(w, 60);
        Near(s.Pos.Z - z, 5.8f * 4.5f * 60, 2, "distance in one second");
        // the drive accelerates by 0x5c per tick (0.25), the spring lags behind by 2/sqrt(k) = 0.25 s
        var (w2, s2) = Alone(d, "Galaxy");
        s2.MoveTo(Mid + new Vector3(0, 0, 60000));
        Run(w2, 80);
        Near(s2.CurrentSpeed, 0.25f * (80 - 15), 1, "speed after 80 ticks");
    }

    public static void TurnsAtTheClassRate(GameData d)
    {
        var (w, s) = Alone(d, "Galaxy");
        s.MoveTo(Mid + new Vector3(0, 0, 80000));
        Run(w, 400);
        s.MoveTo(s.Pos + new Vector3(-80000, 0, 0));   // hard to port
        Run(w, 40);
        float before = s.Yaw;
        Run(w, 20);
        float rate = MathF.Abs(before - s.Yaw) / 20;
        Near(rate, s.Class.TurnAccel.Y, 0.05f, "degrees per tick");
        Run(w, 300);
        Near(MathF.Abs(s.Bearing(s.Destination)), 0, 1.5f, "bearing after the turn");
        Check.That(s.Pos.Y == World.Center, "left the plane");
    }

    public static void ArrivesAndStops(GameData d)
    {
        var (w, s) = Alone(d, "Defiant");
        var goal = Mid + new Vector3(12000, 0, 9000);
        s.MoveTo(goal);
        Run(w, 60 * 60);
        Check.That(s.State == ShipState.Idle && s.AbsoluteSpeed < 0.1f, $"still {s.State} at {s.AbsoluteSpeed}");
        Check.That(Vector3.Distance(s.Pos, goal) < s.Class.Radius + 600, $"stopped {Vector3.Distance(s.Pos, goal)} away");
    }

    public static void WarpsAndDropsOut(GameData d)
    {
        var (w, s) = Alone(d, "Defiant");
        w.Radius = 400000;
        s.WarpSpeed();
        s.MoveTo(Mid + new Vector3(0, 0, 300000));
        var seen = new List<SimEventType>();
        for (int i = 0; i < 60 * 180 && (i < 5 || s.State == ShipState.Moving); i++)
        {
            w.Tick();
            seen.AddRange(w.Events.Select(e => e.Type).Where(t => t is SimEventType.WarpEntered or SimEventType.WarpLeft));
        }
        Check.That(seen.SequenceEqual([SimEventType.WarpEntered, SimEventType.WarpLeft]), "warp events " + string.Join(",", seen));
        Check.That(!s.AtWarp && s.State == ShipState.Idle, $"{s.State} atwarp={s.AtWarp}");
    }

    public static void CoursesOnlyToFreePlaces(GameData g)
    {
        var d = Data(g);
        var w = new World(d);
        var s = w.AddShip(d.Class("Galaxy"), 0, Mid);
        w.AddObject(MapObjectKind.Planet, Mid + new Vector3(50000, 0, 0), 10000);
        Check.That(w.CanFlyTo(Mid + new Vector3(0, 0, 20000)), "open space");
        Check.That(!w.CanFlyTo(Mid + new Vector3(w.Radius + 1, 0, 0)), "outside the map");
        Check.That(!w.CanFlyTo(Mid + new Vector3(52000, 0, 0)), "in a planet");
        Check.That(!w.CanFlyTo(s.Pos), "in a ship");
    }

    public static void DamageFollowsTheFormulas(GameData g)
    {
        var d = Data(g);
        var w = new World(d);
        var a = w.AddShip(d.Class("Galaxy"), 0, Mid);
        var b = w.AddShip(d.Class("Galor"), 1, Mid + new Vector3(0, 0, 5000), 180);
        a.Fire(FireRule.Hold); b.Fire(FireRule.Hold);
        w.Tick();
        float fore = b.ShieldFore, aft = b.ShieldAft, hull = b.Sections[1].Hits;
        Check.That(fore > 0 && fore == b.ShieldMax / 2, "shields start split in half");
        var phaser = a.Beams[0];
        Shot Hit(Weapon weapon) => new() { Weapon = weapon, Def = weapon.Def, Source = a, Target = b, Hits = true, AimedSection = 1, Pos = a.Pos };
        // 0x486d40: beams of a size 5 ship do (5-3)*0.121+1 times the damage; the front is hit
        float dmg = phaser.Def.Damage * 1.242f;
        b.TakeShot(Hit(phaser), phaser.Def.Damage);
        Near(b.ShieldFore, MathF.Max(0, fore - dmg), 0.001f, "fore shield");
        Near(b.ShieldAft, aft, 0, "aft shield");
        Check.That(b.LastHitBy == a.Id && b.TimeLastHit == w.TickCount, "who hit me");
        b.ShieldFore = 0;
        float left = b.Sections[1].Hits;
        b.TakeShot(Hit(phaser), phaser.Def.Damage);
        Near(b.Sections[1].Hits, left - dmg, 0.001f, "hull");
        // torpedoes are not scaled
        b.ShieldFore = 2; left = b.Sections[1].Hits;
        var torpedo = a.Torpedoes[0];
        b.TakeShot(Hit(torpedo), torpedo.Def.Damage);
        Near(b.Sections[1].Hits, left - (torpedo.Def.Damage - 2), 0.001f, "torpedo through a weak shield");
        Check.That(b.Beams.Concat(b.Torpedoes).All(x => x.Cooldown == 0), "weapons start ready");
    }

    public static void ShieldsAndWeaponsRecharge(GameData d)
    {
        var (w, s) = Alone(d, "Defiant");
        Run(w, 1);
        float max = s.ShieldMax, regen = s.Components.Where(c => c.Def.Type == CompType.Shields).Sum(c => c.Def.ShieldRegen);
        s.ShieldFore = s.ShieldAft = 0;
        s.Beams[0].Cooldown = s.Beams[0].Def.Recharge;
        Run(w, 60);
        Near(s.ShieldFore + s.ShieldAft, regen, 0.01f, "shield points per second");
        Near(s.Beams[0].Cooldown, s.Beams[0].Def.Recharge - 1, 0.001f, "weapon seconds");
        Run(w, (int)(max / regen * 60) + 60);
        Near(s.ShieldsLevel, 100, 0.01f, "full shields");
    }

    /// <summary>A shot that is to hit always finds its ship, and the section it was aimed at if nothing covers that; a ship in between takes it.</summary>
    public static void ShotsStrikeTheModelsSections(GameData g)
    {
        var d = Data(g);
        // the Federation troop carrier has the freighter's model but half its radius, so its ends cannot be hit
        foreach (var c in d.Classes.Where(c => c.Shape != null && c.Name != "Fed Troop Carrier"))
            foreach (float yaw in new[] { 0f, 90, 200 })
                for (int section = 0; section < 4; section++)
                    foreach (var weapon in new[] { CompType.Phaser, CompType.Photon })
                    {
                        var w = new World(d);
                        var a = w.AddShip(d.Class("Defiant"), 0, Mid - new Vector3(0, 0, c.Radius + 3000));
                        var b = w.AddShip(c, 1, Mid, yaw);
                        var gun = Gun(weapon);
                        var s = new Shot { Weapon = gun, Def = gun.Def, Source = a, Target = b, Hits = true, AimedSection = section, Pos = a.Pos,
                            AimPoint = weapon == CompType.Photon ? b.ToLocal(b.SectionCenter(section)) : default };
                        b.SectionHit = -1;
                        w.Shots.Add(s);
                        for (int i = 0; i < 3000 && !s.Ended; i++) w.Tick();
                        Check.That(b.LastHitBy == a.Id && b.SectionHit >= 0, $"{weapon} aimed at section {section} missed {c.Name} at {yaw}");
                    }
        // the command section of a Galor lies in front and on top: from ahead nothing hides it, and another ship in the way takes the shot
        foreach (bool blocked in new[] { false, true })
        {
            var w = new World(d);
            var a = w.AddShip(d.Class("Defiant"), 0, Mid - new Vector3(0, 0, 6000));
            var b = w.AddShip(d.Class("Galor"), 1, Mid, 180);
            var between = blocked ? w.AddShip(d.Class("Galor"), 1, Mid - new Vector3(0, 0, 3000), 90) : null;
            var gun = Gun(CompType.Phaser);
            var shot = new Shot { Weapon = gun, Def = gun.Def, Source = a, Target = b, Hits = true, AimedSection = 0, Pos = a.Pos };
            w.Shots.Add(shot);
            while (!shot.Ended) w.Tick();        // not longer: the two ships fire at each other as well
            Check.That((b.LastHitBy == a.Id) == !blocked && (between == null || between.LastHitBy == a.Id), "the first ship in the way is hit");
            Check.That(blocked || b.SectionHit == 0, $"aimed at the bridge, hit {b.SectionHit}");
        }

        // slow, as a beam advances up to 300 a tick and may skip the box of a small ship, in the original too
        static Weapon Gun(CompType type) => new(new ComponentDef { Type = type, Damage = 6, Speed = 1200, Param4 = 1e6f }, 1, null);
    }

    static (World, Ship, Ship) Duel(ShipData d, int seed, string one = "Galaxy", string two = "Galor")
    {
        var w = new World(d, seed);
        var a = w.AddShip(d.Class(one), 0, Mid - new Vector3(0, 0, 15000), 0, d.Captains[1]);
        var b = w.AddShip(d.Class(two), 1, Mid + new Vector3(0, 0, 15000), 180, d.Captains[2]);
        a.Attack(b); b.Attack(a);
        return (w, a, b);
    }

    /// <summary>Between two ships that circle each other: a beam starts at its emitter in every tick, and what strikes meets the shield or the hull on its way.</summary>
    public static void ShotsFollowBothShips(GameData g)
    {
        var d = Data(g);
        foreach (var (one, two) in new[] { ("Galaxy", "Galor"), ("Defiant", "Vor'Cha"), ("Akira", "Negh'Var") })
        {
            if (d.Classes.All(c => c.Name != one) || d.Classes.All(c => c.Name != two)) continue;
            var (w, a, b) = Duel(d, 5, one, two);
            int beams = 0, bolts = 0, struck = 0, off = 0, moved = 0;
            var starts = new Dictionary<Shot, Vector3>();
            for (int i = 0; i < 60 * 120 && a.Alive && b.Alive; i++)
            {
                if (i % 600 == 0) { a.Attack(b, Tactic.Starboard); b.Attack(a, Tactic.Circle); }
                w.Tick();
                foreach (var s in w.Shots.Where(s => s.IsBeam && !s.Ended && s.Age > 0))
                {
                    Near(Vector3.Distance(s.Origin, s.Source.ToWorld(s.Weapon.Point)), 0, 40, "a beam's start, from its emitter");
                    if (starts.TryGetValue(s, out var from) && from != s.Origin) moved++;
                    starts[s] = s.Origin;
                }
                foreach (var e in w.Events)
                {
                    if (e.Type is SimEventType.WeaponFired && e.Shot!.IsBeam) beams++;
                    if (e.Shot is { IsPulse: true } && e.Type == SimEventType.WeaponFired) bolts++;
                    if (e.Type != SimEventType.ProjectileEnded || e.Other is not { } hit) continue;
                    struck++;
                    var way = e.Shot!.IsBeam ? e.Shot.Pos - e.Shot.Origin : e.Shot.Velocity * 100;
                    Vector3 p = hit.ToLocal(e.Pos - way), q = hit.ToLocal(e.Pos), far = q + Vector3.Normalize(q - p) * hit.Class.Radius * 2;
                    var hull = hit.Class.Shape!.Surface(p, far, x => !hit.Sections[x].Destroyed);
                    var shell = HitShape.Shell(p, far, hit.Class.ShieldOffset, hit.Class.ShieldSize);
                    if (hull == null && shell == null) off++;
                    if (shell is { } y) Near(((y - hit.Class.ShieldOffset) / hit.Class.ShieldSize).Length(), 1, 0.01f, "a point on the shield");
                }
            }
            Console.WriteLine($"     {one}/{two}: {beams} beams, {bolts} pulses, {struck} struck, {off} without a surface, {moved} beam ticks with a moving start");
            Check.That(struck > 20 && moved > 0 && off * 50 <= struck, "shots that end in space");
        }
    }

    public static void DuelEndsWithOneShipDestroyed(GameData g)
    {
        var (w, a, b) = Duel(Data(g), 7);
        var counts = new Dictionary<SimEventType, int>();
        int destroyed = 0;
        for (int i = 0; i < 60 * 60 * 20 && destroyed == 0; i++)
        {
            w.Tick();
            foreach (var e in w.Events) counts[e.Type] = counts.GetValueOrDefault(e.Type) + 1;
            destroyed = counts.GetValueOrDefault(SimEventType.ShipDestroyed);
        }
        Check.That(destroyed == 1 && a.Alive != b.Alive, $"after {w.TickCount / 60} s: {a.HullIntegrity} % / {b.HullIntegrity} %");
        foreach (var t in new[] { SimEventType.WeaponFired, SimEventType.TorpedoLaunched, SimEventType.ShieldHit, SimEventType.HullHit, SimEventType.ComponentDisabled })
            Check.That(counts.GetValueOrDefault(t) > 0, $"no {t}");
        Console.WriteLine($"     duel: {(a.Alive ? a : b).Name} wins after {w.TickCount / 60} s; " + string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}")));
        Run(w, 60 * 10);
        Check.That(a.Dead || b.Dead, "the wreck is still there");
    }

    public static void SameSeedSameBattle(GameData g)
    {
        string Play(int seed)
        {
            var (w, a, b) = Duel(Data(g), seed);
            Run(w, 60 * 60);
            return $"{a.Pos} {b.Pos} {a.HullIntegrity} {b.HullIntegrity} {a.ShieldFore} {b.ShieldFore} {w.Shots.Count}";
        }
        Check.That(Play(3) == Play(3), "same seed, different battle");
        Check.That(Play(3) != Play(4), "the seed does nothing");
    }

    public static void CloaksAndFiringDecloaks(GameData g)
    {
        var d = Data(g);
        var cls = d.Classes.First(c => c.Race == Race.Klingon && c.Mobile && c.Mounts.Any(m => m.Component.Type == CompType.Cloak));
        var w = new World(d);
        var s = w.AddShip(cls, 0, Mid);
        var t = w.AddShip(d.Class("Galor"), 1, Mid + new Vector3(0, 0, 9000), 180);
        s.Cloak(true);
        Run(w, 215);
        Check.That(s.AmCloaked && (s.Sight[1] & (Sight.Visible | Sight.CanAttack)) == 0, "not hidden");
        t.Fire(FireRule.Hold);
        s.Attack(t);
        Run(w, 60 * 20);
        Check.That(!s.AmCloaked && s.ShotsHit + s.ShotsMissed > 0, "did not attack out of the cloak");
    }

    public static void FormationsArriveTogether(GameData g)
    {
        var d = Data(g);
        string[] names = ["Galaxy", "Defiant", "Galor", "B'Rel", "Akira"];
        // straight ahead; behind the ships; planet on the outer slot; rim of the map; the same with a planet in the way
        foreach (var (to, planet) in new (Vector3, Vector3?)[] { (new(0, 0, 60000), null), (new(-30000, 0, -40000), null), (new(0, 0, 60000), new(9000, 0, 60000)),
            (new(60000, 0, 78000), null), (new(0, 0, 60000), new(0, 0, 35000)) })
        {
            var w = new World(d);
            var rnd = new Random(5);
            if (planet is { } p) w.AddObject(MapObjectKind.Planet, Mid + p, 4000);
            var start = to.X > 50000 ? new Vector3(-20000, 0, 80000) : default;   // along the rim: the outer slots lie outside
            var ships = names.Select((n, i) => w.AddShip(d.Class(n), 0, Mid + start + new Vector3(rnd.Next(-9000, 9000), 0, i * 2500 - 5000), rnd.Next(360))).ToArray();
            w.Tick();
            w.MoveFormation(ships, Mid + to);
            var arrived = new int[ships.Length];
            float nearest = float.MaxValue, jump = 0;
            int hits = 0;
            var turned = new float[ships.Length];
            var yaw = ships.Select(s => s.Yaw).ToArray();
            for (int t = 1; t < 60 * 240 && (t < 10 || arrived.Contains(0)); t++)
            {
                var old = ships.Select(s => (s.Pos, s.CurrentSpeed)).ToArray();
                w.Tick();
                hits += w.Events.Count(e => e.Type == SimEventType.Collision);
                for (int i = 0; i < ships.Length; i++)
                {
                    var s = ships[i];
                    turned[i] += MathF.Abs(Ship.Wrap180(s.Yaw - yaw[i])); yaw[i] = s.Yaw;
                    jump = MathF.Max(jump, Vector3.Distance(s.Pos, old[i].Pos) - MathF.Max(s.CurrentSpeed, old[i].CurrentSpeed));
                    if (t > 10 && arrived[i] == 0 && s.State != ShipState.Moving) arrived[i] = t;
                    for (int k = 0; k < i; k++) nearest = MathF.Min(nearest, Vector3.Distance(s.Pos, ships[k].Pos) - (s.Class.Radius + ships[k].Class.Radius) / 2);
                }
            }
            Console.WriteLine($"     to {to}: arrival {string.Join(' ', arrived.Select(t => (t / 60f).ToString("0.0")))} s, nearest {nearest:0}, turned {string.Join(' ', turned.Select(t => t.ToString("0")))}, jump {jump:0.0}, slots {string.Join(' ', ships.Select(s => $"{s.Destination.X - Mid.X:0}/{s.Destination.Z - Mid.Z:0}"))}, hits {hits}");
            Check.That(!arrived.Contains(0) && hits == 0 && nearest > 0, "a ship did not arrive, or bumped into another");
            Check.That(arrived.Max() - arrived.Min() < 60 * 8, "they do not arrive together");
            Check.That(ships.All(s => ships.All(o => o == s || Ship.FlatDistance(o.Destination, s.Destination) > 1900)), "two ships for one slot");
            Check.That(ships.All(s => !w.TouchesSolid(s.Destination, 1200) && w.Clamp(s.Destination) is var c && Ship.FlatDistance(c, s.Destination) < 1), "a slot in a planet or outside the map");
        }
    }

    /// <summary>Missions send hidden ships on their way before they show them, 0x480a60.</summary>
    public static void HiddenShipsTravel(GameData g)
    {
        var d = Data(g);
        var w = new World(d);
        var s = w.AddShip(d.Class("Galor"), 1, Mid);
        w.AddShip(d.Class("Galaxy"), 0, Mid + new Vector3(0, 0, 5000)).Fire(FireRule.AtWill);
        s.Hidden = true;
        s.MoveTo(Mid + new Vector3(0, 0, 20000));
        Script(s);
        Run(w, 60 * 30);
        Check.That(s.State == ShipState.Idle && Ship.FlatDistance(s.Pos, Mid + new Vector3(0, 0, 20000)) < 2000 && s.HullIntegrity == 100, $"{s.Pos - Mid}, hull {s.HullIntegrity}");

        // orders of ships are carried out by their scripts
        static void Script(Ship s) => s.Script = o => { if (o.GetOrder()) o.DoOrder(); };
    }

    /// <summary>0x40e390.</summary>
    public static void EvasionEndsWithTheThreat(GameData g)
    {
        var (w, a, b) = Duel(Data(g), 1);
        a.Order(OrderCode.GoEvasive);
        Run(w, 60 * 4);
        Check.That(a.AmEvading && a.CurrentSpeed > 1, "does not evade");
        b.Hidden = true; b.Target = null; w.Shots.Clear();
        Run(w, 60 * 10);
        Check.That(!a.AmEvading && a.CurrentSpeed == 0, $"goes on at {a.CurrentSpeed} {a.State}");
    }

    public static void DocksRepairsAndLeaves(GameData g)
    {
        var d = Data(g);
        var w = new World(d);
        var station = w.AddShip(d.Classes.First(c => c.IsDock && c.Mounts.Any(m => m.Component is { Type: CompType.DockingRing, Param1: not 0 })), 0, Mid);
        var s = w.AddShip(d.Class("Defiant"), 0, Mid + new Vector3(15000, 0, 12000));
        s.Sections[0].Hits = 40; s.Sections[2].Hits = -1;
        s.PermitExitDock = true;
        s.Dock(station);
        var seen = new List<SimEventType>();
        for (int i = 0; i < 60 * 300 && !(seen.Contains(SimEventType.Undocked) && s.DockShip == null); i++)
        {
            w.Tick();
            seen.AddRange(w.Events.Where(e => e.Ship == s).Select(e => e.Type).Where(t => t is SimEventType.DockingStarted or SimEventType.Docked or SimEventType.Undocked));
        }
        Check.That(seen.SequenceEqual([SimEventType.DockingStarted, SimEventType.Docked, SimEventType.Undocked]), $"{string.Join(",", seen)}; {s.DockState} at {s.Pos - Mid}");
        Near(s.HullIntegrity, 100, 0.01f, "hull after repair");
        Check.That(station.HullIntegrity > 99, "rammed the station");
    }

    /// <summary>Every kind of station, every size its rings are for, from four sides.</summary>
    public static void EveryDockTakesItsShips(GameData g)
    {
        var d = Data(g);
        var bad = new List<string>();
        int runs = 0;
        foreach (var dock in d.Classes.Where(c => c.IsDock && c.Mounts.Any(m => m.Component.Type == CompType.DockingRing)))
            for (int size = 1; size <= 5; size++)
                if (d.Classes.FirstOrDefault(c => c.Size == size && c.Selectable && !c.IsDock) is { } cls)
                    foreach (var (x, z) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                    {
                        var w = new World(d);
                        var station = w.AddShip(dock, 0, Mid);
                        if (station.FreeRing(size) == null) continue;
                        var s = w.AddShip(cls, 0, Mid + new Vector3(x * 15000, 0, z * 12000));
                        s.Sections[0].Hits = 40;
                        s.Dock(station);
                        bool docked = false;
                        int i = 0;
                        for (; i < 60 * 300 && !(docked && s.DockShip == null); i++) { w.Tick(); docked |= s.AmDocked; }
                        runs++;
                        if (!docked || s.DockShip != null || s.HullIntegrity < 99.9f || station.HullIntegrity < 99)
                            bad.Add($"{dock.Name} / {cls.Name} from {x},{z}: docked {docked}, {s.DockState} at {s.Pos - Mid}, hull {s.HullIntegrity:0}, station {station.HullIntegrity:0}");
                    }
        Console.WriteLine($"     {runs} dockings");
        Check.That(runs > 0 && bad.Count == 0, $"{bad.Count} of {runs}: " + string.Join("\n     ", bad));
    }

    public static void BoardingTakesAShip(GameData g)
    {
        var d = Data(g);
        var w = new World(d);
        var a = w.AddShip(d.Class("Galaxy"), 0, Mid);
        var b = w.AddShip(d.Class("Defiant"), 1, Mid + new Vector3(0, 0, 3000));
        foreach (var s in new[] { a, b }) s.Fire(FireRule.Hold);
        Run(w, 2);
        foreach (var c in b.Components.Where(c => c.Def.IsCrew)) c.Hits = c.Def.Type == CompType.BridgeCrew ? c.Def.Hits * 0.3f : 0;
        b.Components.RemoveAll(c => c.Def.IsCrew && c.CrewCount == 0);
        b.ShieldFore = b.ShieldAft = 0; b.ShieldLevel = 0;
        a.BeamOver(b, CompType.SecurityCrew, 3);
        for (int i = 0; i < 60 * 120 && b.TeamId == 1; i++) { b.ShieldFore = b.ShieldAft = 0; w.Tick(); }
        Check.That(b.CrewCapacity == 85, $"Defiant holds {b.CrewCapacity}"); // 1 x 5 + 2 x 20 + 2 x 20
        Check.That(b.TeamId == 0 && b.Alive, $"team {b.TeamId}, boarders {b.CrewCount(0)}, defenders {b.CrewCount(1)}");
    }

    /// <summary>Beaming from order to arrival: 0x495ff0, 0x4967f0, 0x496180.</summary>
    public static void TransportersMoveOneTeamAtATime(GameData g)
    {
        var d = Data(g);
        (World, Ship, Ship) Pair(int team, float distance = 3000)
        {
            var w = new World(d);
            w.SetHostile(0, 1, true); w.SetHostile(1, 0, true);
            for (int i = 2; i < World.MaxTeams; i++) for (int k = 0; k < World.MaxTeams; k++) { w.SetEnemy(i, k, false); }
            var a = w.AddShip(d.Class("Galaxy"), 0, Mid);
            var b = w.AddShip(d.Class("Defiant"), team, Mid + new Vector3(0, 0, distance));
            foreach (var s in new[] { a, b }) s.Fire(FireRule.Hold);
            Run(w, 2);
            return (w, a, b);
        }
        void Down(Ship s) => s.ShieldFore = s.ShieldAft = 0;
        int Arrivals(World w, int ticks, Action? each = null)
        {
            int n = 0;
            for (int i = 0; i < ticks; i++) { each?.Invoke(); w.Tick(); n += w.Events.Count(e => e.Type == SimEventType.Transported); }
            return n;
        }

        // reinforcing an own ship and fetching the people back
        var (w, a, b) = Pair(0);
        int pads = a.Components.Count(c => c.Def.Type == CompType.Transporter && c.Works), before = a.CrewCount(0);
        b.Components.RemoveAll(c => c.Def.Type == CompType.SecurityCrew);
        int guests = b.CrewCount(0);
        a.Order(OrderCode.SelectForTransport, 0, (int)CompType.SecurityCrew, 2);
        a.Order(OrderCode.SetTransportTarget, b.Id);
        Run(w, 2);
        Check.That(a.TransportState == TransportState.Sending, "choosing the target starts it");
        Check.That(Arrivals(w, 100 / pads - 5) == 0 && Arrivals(w, 10) == 1, $"the first team takes {100 / pads} ticks");
        Check.That(a.ShieldFore < a.ShieldMax || !a.ShieldActiveStat && !b.ShieldActiveStat, "both ships lower their shields");
        Check.That(Arrivals(w, 300) == 1 && b.CrewCount(0) == guests + 40 && a.TransportState == TransportState.Idle, $"two teams of 20: {b.CrewCount(0)}");
        a.Order(OrderCode.SelectForRetrieval, 0, (int)CompType.SecurityCrew, 2);
        Run(w, 2);
        Check.That(a.TransportState == TransportState.Retrieving && Arrivals(w, 100 / pads + 5) == 1 && Arrivals(w, 300) == 1, "back one by one");
        Check.That(a.CrewCount(0) == before && b.CrewCount(0) == guests && a.TransportState == TransportState.Idle, $"everybody is back: {a.CrewCount(0)} of {before}");

        // an enemy with shields up or too far away
        (w, a, b) = Pair(1);
        a.BeamOver(b, CompType.SecurityCrew, 3);
        Check.That(Arrivals(w, 400) == 0 && a.CrewCount(0) == before, "through the shields");
        Down(b);
        a.Order(OrderCode.BeginTransport);
        Check.That(Arrivals(w, 100 / pads + 5, () => Down(b)) == 1, "shields down");
        b.ShieldFore = b.ShieldAft = b.ShieldMax / 2;
        Check.That(Arrivals(w, 300, () => b.ShieldFore = b.ShieldAft = b.ShieldMax / 2) == 0 && a.TransportState == TransportState.Idle, "raised shields stop it");
        (w, a, b) = Pair(1, 90000);
        a.BeamOver(b, CompType.SecurityCrew, 3);
        Check.That(Arrivals(w, 300, () => Down(b)) == 0 && a.TransportTarget == null, "out of range");

        // a few against a full crew: repelled, and they are gone
        (w, a, b) = Pair(1);
        foreach (var c in a.Components.Where(c => c.Def.Type == CompType.SecurityCrew)) c.Hits = c.Def.Hits * 0.1f;
        Down(b);
        a.BeamOver(b, CompType.SecurityCrew, 1);
        Run(w, 100 / pads + 10);
        for (int i = 0; i < 60 * 120 && b.CrewCount(0) > 0; i++) w.Tick();
        Check.That(b.TeamId == 1 && b.CrewCount(0) == 0 && b.CrewCount(1) > 0, "repelled");

        // a ship of a team without enemies belongs to whoever beams over, also with people on board
        (w, a, b) = Pair(5);
        a.BeamOver(b, CompType.SecurityCrew, 1);
        Run(w, 100 / pads + 10);
        Check.That(b.TeamId == 0 && b.Captain == a.Captain, $"derelict: team {b.TeamId}");

        // the target dies on the way
        (w, a, b) = Pair(1);
        Down(b);
        a.BeamOver(b, CompType.SecurityCrew, 3);
        Run(w, 5);
        b.SelfDestruct();
        Run(w, 300);
        Check.That(a.TransportState == TransportState.Idle && a.CrewCount(0) == before, "nobody beams onto a wreck");
    }

    public static void PathsGoAroundStations(GameData g)
    {
        var d = Data(g);
        var w = new World(d);
        var station = w.AddShip(d.Classes.First(c => c.IsDock), 0, Mid);
        var s = w.AddShip(d.Class("Defiant"), 0, Mid - new Vector3(0, 0, 20000));
        var goal = Mid + new Vector3(0, 0, 20000);
        s.MoveTo(goal);
        float closest = float.MaxValue;
        for (int i = 0; i < 60 * 120 && (i < 5 || s.State == ShipState.Moving); i++) { w.Tick(); closest = MathF.Min(closest, Vector3.Distance(s.Pos, Mid)); }
        Check.That(Vector3.Distance(s.Pos, goal) < 3000, $"ended {Vector3.Distance(s.Pos, goal)} away, {s.State}");
        Check.That(closest > station.Class.Radius && s.HullIntegrity == 100, $"passed {closest} from the station's middle (radius {station.Class.Radius})");
    }

    /// <summary>A fleet battle with everything around: nothing may throw, and it must stay far faster than real time.</summary>
    public static void FleetBattleRuns(GameData g)
    {
        var d = Data(g);
        var w = new World(d, 5);
        w.AddNebula(Mid + new Vector3(20000, 0, 0), 0x34, 8000);
        w.AddField(Mid - new Vector3(20000, 0, 0));
        int n = 0;
        foreach (var c in d.Classes.Where(c => c.Selectable && c.Mobile))
        {
            var s = w.AddShip(c, n % 2, Mid + new Vector3(n / 2 * 2500 - 25000, 0, n % 2 == 0 ? -18000 : 18000), n % 2 * 180, d.Captains[n % d.Captains.Count]);
            n++;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 60 * 240; i++)
        {
            if (i % 300 == 0)
                foreach (var s in w.Ships.Where(s => s.Alive && s.Target == null))
                    if (w.Ships.Where(o => o.Alive && o.TeamId != s.TeamId).MinBy(o => Vector3.Distance(o.Pos, s.Pos)) is { } foe) s.Attack(foe, (Tactic)(s.Id % 9));
            w.Tick();
            foreach (var s in w.Ships) Check.That(float.IsFinite(s.Pos.X + s.Pos.Y + s.Pos.Z + s.Yaw + s.ShieldFore), $"{s} broke at tick {i}");
        }
        Check.That(w.Ships.Count(s => !s.Alive) > 3, "hardly anybody died");
        Check.That(clock.Elapsed.TotalSeconds < 60, $"{n} ships: {clock.Elapsed.TotalSeconds} s for 240 s");
        Console.WriteLine($"     fleet: {n} ships, {w.Ships.Count(s => !s.Alive)} lost, {clock.Elapsed.TotalMilliseconds / w.TickCount:0.00} ms per tick");
    }
}
