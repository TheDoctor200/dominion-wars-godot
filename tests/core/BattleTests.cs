using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using DW.Formats;
using DW.Sim;

/// <summary>The original's missions on the real simulation.</summary>
static class BattleTests
{
    internal static Battle Start(GameData d, ShipData ships, Dictionary<string, Pod> pods, Strings text, int entry, bool campaign, int[]? classes = null)
    {
        var map = MissionLayout.Parse(Encoding.Latin1.GetString(d.Missions.Read(2, entry)));
        int captain = map.Teams[0].Race == (int)Race.Cardassian || map.Teams[0].Race == (int)Race.JemHadar ? 30 : 0;
        var fleet = classes?.Select(c => new FleetShip(c, "Test", captain, [])).ToArray();
        return new Battle(ships, pods, map, campaign ? fleet : null, i => text[i], entry + 1);
    }

    /// <summary>A crude player: every idle ship attacks the nearest enemy.</summary>
    internal static void Play(Battle b)
    {
        foreach (var s in b.Fleet)
        {
            if (!s.Alive || s.TeamId != 0 || s.Target != null || s.State == ShipState.Moving) continue;
            var foes = b.World.Ships.Where(o => o.Alive && b.World.IsEnemy(0, o.TeamId)).ToList();
            if (foes.Count == 0)
            {
                // missions wait at their objective markers
                var goals = b.Markers.Where(m => !m.Hidden && m.Type < 4).ToList();
                if (goals.Count > 0) s.MoveTo(goals[(b.World.TickCount / 3600 + s.Id) % goals.Count].Pos, 3000);
                continue;
            }
            var t = foes.MinBy(o => System.Numerics.Vector3.Distance(o.Pos, s.Pos))!;
            if ((t.Sight[0] & Sight.CanAttack) != 0) s.Attack(t); else s.MoveTo(t.Pos);
        }
    }

    /// <summary>The last missions of both campaigns are won by taking a planet: beam people down until the garrison is gone.</summary>
    public static void PlanetsAreTaken(GameData d)
    {
        var ships = new ShipData(d);
        var pods = Pod.LoadAll(d.Missions);
        var text = d.Strings;
        foreach (var (entry, planet, objective) in new[] { (9, 44, 0), (19, 45, 4) })
        {
            var b = Start(d, ships, pods, text, entry, true, [.. Enumerable.Repeat(ships.Class(entry == 9 ? "Galaxy" : "Galor").Index, 6)]);
            for (int i = 0; i < 60; i++) b.Tick();       // the script starts over several ticks
            var ground = b.World.ShipById(planet)!;
            int garrison = ground.CrewCount(2);
            Check.That(garrison > 0 && b.Objectives[objective].Status == 1, $"mission {entry}: garrison {garrison}, objective {b.Objectives[objective].Status}");
            var s = b.Fleet[0];
            // keep the defenders in space out of this
            foreach (var o in b.World.Ships) if (o.TeamId != 0) o.Hidden = true;
            s.Pos = ground.Pos + new System.Numerics.Vector3(ground.Class.Radius + 3000, 0, 0);
            var security = ships.Components.First(c => c.Type == CompType.SecurityCrew && c.Race == s.Class.Race);
            int t = 0, sent = 0;
            for (; t < 60 * 60 * 30 && b.Objectives[objective].Status == 1; t++)
            {
                if (t % 600 == 0)
                {
                    // fresh people instead of flights to a dock
                    while (s.CrewCount(0, CompType.SecurityCrew) < 100) { s.Install(security); sent++; }
                    s.BeamOver(ground, CompType.SecurityCrew, 5);
                }
                b.Tick();
            }
            Console.WriteLine($"     {b.Layout.LayoutName}: garrison {garrison}, taken after {t / 60} s with {sent} teams");
            Check.That(b.Objectives[objective].Status == 2, $"mission {entry}: objective {b.Objectives[objective].Status}, garrison {ground.CrewCount(2)}, landed {ground.CrewCount(0)}");
        }
    }

    public static void CampaignsPlay(GameData d) => Run(d, 0, 20);
    public static void MultiplayerMapsPlay(GameData d) => Run(d, 20, 41);

    static void Run(GameData d, int from, int to)
    {
        var ships = new ShipData(d);
        var pods = Pod.LoadAll(d.Missions);
        var text = d.Strings;
        var lines = new string[42];
        var fired = new bool[42];
        var won = new bool[42];
        int[] federation = [.. Enumerable.Repeat(ships.Class("Galaxy").Index, 6)], dominion = [.. Enumerable.Repeat(ships.Class("Galor").Index, 6)];
        System.Threading.Tasks.Parallel.For(from, to, i =>
        {
            var time = Stopwatch.StartNew();
            var b = Start(d, ships, pods, text, i, i < 20, i < 10 ? federation : dominion);
            int t = 0, shots = 0;
            for (; t < 60 * 60 * 6 && b.Status == 0; t++)
            {
                if (t % 60 == 30) Play(b);
                b.Tick();
                shots += b.World.Events.Count(e => e.Type is SimEventType.WeaponFired or SimEventType.TorpedoLaunched);
                Check.That(b.Scripts.LastError == null, $"{b.Layout.LayoutName} tick {t}: {b.Scripts.LastError}");
                foreach (var s in b.World.Ships) Check.That(float.IsFinite(s.Pos.X + s.Pos.Y + s.Pos.Z + s.Yaw), $"{b.Layout.LayoutName} tick {t}: {s} lost its position");
            }
            lines[i] = $"     {b.Layout.LayoutName,-12} fleet {b.Fleet.Count(s => s.Alive)}/{b.Fleet.Count}, {b.World.Ships.Count(s => s.Alive)}/{b.World.Ships.Count} ships, {shots} shots, status {b.Status} after {t / 60} s, {time.ElapsedMilliseconds} ms; "
                + string.Join(' ', b.Objectives.Where(o => o.Status > 0).Select(o => $"{o.TextId}:{o.Status}"));
            fired[i] = shots > 0;
            won[i] = b.Status == 3;
        });
        foreach (var l in lines) if (l != null) Console.WriteLine(l);
        for (int i = from; i < Math.Min(to, 20); i++) Check.That(fired[i], $"layout {i}: nobody fired");
        // clear the Cardassians, bring the freighters out: six Galaxies cannot lose that
        if (from == 0) Check.That(won[0], "mission F1 is not won");
    }
}
