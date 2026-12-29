using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DW.Formats;
using DW.Sim;

static class SkirmishTests
{
    static MissionLayout Map(GameData d, SkirmishState s) => MissionLayout.Parse(Encoding.Latin1.GetString(d.Missions.Read(2, Skirmish.LayoutEntry(s))));

    public static void Purchases(GameData d)
    {
        var r = new Roster(d);
        var rnd = new Random(1);
        int Cost(List<(int Class, int Name)> ships) => Skirmish.CostOf(r, new SkirmishSlot { Ships = ships });
        foreach (int money in Skirmish.Money)
            for (int race = 0; race < Skirmish.Races.Length; race++)
                for (int n = 0; n < 50; n++)
                {
                    var ships = Skirmish.BuyShips(r, race, money, rnd);
                    Check.That(ships.Count >= (race < Skirmish.PlayerRaces ? 1 : 0) && ships.Count <= 6 && ships.All(s => s.Class is not (30 or 44 or 45 or 46)), $"race {race} for {money}: {string.Join(' ', ships)}");
                    if (race == Skirmish.RandomRace) Check.That(ships.Count == 6 && ships.Select(s => s.Class).Distinct().Count() == 6, "random ships repeat");
                    else Check.That(Cost(ships) <= money + 2000, $"race {race} for {money} pays {Cost(ships)}: {string.Join(' ', ships)}");
                    if (race >= Skirmish.PlayerRaces) continue;
                    var fleet = Skirmish.BuyFleet(r, race, money, rnd);
                    int paid = fleet.Sum(f => r.Ships[f.Ship].Cost + r.CostOf(r.Captains[f.Captain]) + f.Devices.Sum(v => r.Devices[v].Cost));
                    Check.That(fleet.Count > 0 && paid <= money && fleet.All(f => r.Captains[f.Captain].Race == race && r.CanCommand(r.Captains[f.Captain], r.Ships[f.Ship]))
                        && fleet.Select(f => f.Captain).Distinct().Count() == fleet.Count, $"instant fleet {race} for {money}: {fleet.Count} ships, {paid}");
                }
        for (int race = 0; race < Skirmish.PlayerRaces; race++)
        {
            var o = Skirmish.Offers(r, race);
            Check.That(o.Ships.Count > 5 && o.Captains.Count > 5 && o.Devices.Count > 5, $"race {race}: {o.Ships.Count} ships, {o.Captains.Count} captains, {o.Devices.Count} devices");
        }
        var t = new TeamStats { Destroyed = 2, DestroyedSize = 5 };
        t.Lose(1); t.Lose(3);
        t.Capture(4);
        Check.That(t is { Lost: 2, LostSize: 2, Captured: 2, CapturedSize: 2 } && t.Score == 500 - 2 * 2 * 20 + 2 * 2 * 50, $"score {t.Score}");
    }

    public static void Sides(GameData d)
    {
        var s = new SkirmishState();
        var map = Map(d, s);
        s.Slots[1].Team = s.Slots[2].Team = 1;
        s.Slots[3].State = SlotState.Closed;
        bool Foes(int a, int b) => Skirmish.Hostile(s, map, a, b) && Skirmish.Hostile(s, map, b, a);
        Check.That(Foes(0, 1) && Foes(0, 2) && Foes(1, 4) && !Skirmish.Hostile(s, map, 1, 2) && !Skirmish.Hostile(s, map, 2, 1), "allies fight");
        Check.That(Skirmish.Removed(s, map, 3) && !Skirmish.Removed(s, map, 4), "closed slot");
    }

    /// <summary>Every mode and map with the lowest goal: the script takes it from the setup, ends the match and nobody crashes.</summary>
    public static void MatchesPlay(GameData d)
    {
        var ships = new ShipData(d);
        var pods = Pod.LoadAll(d.Missions);
        var text = d.Strings;
        var r = new Roster(d);
        (int Mode, int Map)[] matches = [.. Skirmish.Modes.Take(Skirmish.Modes.Length / 2).SelectMany((m, i) => m.Maps.Select((_, k) => (i, k)))];
        var lines = new string[matches.Length];
        System.Threading.Tasks.Parallel.For(0, lines.Length, new() { MaxDegreeOfParallelism = 4 }, n =>
        {
            int mode = matches[n].Mode;
            var s = new SkirmishState { Mode = mode, Map = matches[n].Map };
            var map = Map(d, s);
            var rnd = new Random(mode);
            for (int i = 1; i < 8; i++)
            {
                s.Slots[i].Race = rnd.Next(9);
                s.Slots[i].Ships = Skirmish.BuyShips(r, s.Slots[i].Race, 75000, rnd);
                if (i >= map.TeamCount) s.Slots[i].State = SlotState.Closed;
            }
            if (mode == 0) s.Slots[3].State = SlotState.Closed;
            var fleet = Skirmish.BuyFleet(r, 0, 250000, rnd).Select(f => new FleetShip(f.Ship, text[f.Name], f.Captain, f.Devices)).ToList();
            var b = new Battle(ships, pods, map, fleet, i => text[i], mode + 1, 0.5f, s);
            Check.That(b.Fleet.Count == fleet.Count, $"mode {mode}: {b.Fleet.Count} of {fleet.Count} ships");
            if (mode == 0) Check.That(b.World.Ships.All(o => o.TeamId != 3), "the closed slot has ships");
            Check.That(b.World.Ships.Where(o => o.TeamId == 1 && o.Class.Selectable).Select(o => o.Class.Index).SequenceEqual(s.Slots[1].Ships.Select(o => o.Class)), $"mode {mode}: team 1 has other ships than it bought");
            int t = 0;
            for (; t < 60 * 60 * 20 && b.Status == 0; t++)
            {
                if (t % 60 == 30) BattleTests.Play(b);
                b.Tick();
                Check.That(b.Scripts.LastError == null, $"mode {mode} tick {t}: {b.Scripts.LastError}");
                if (t == 60 * 60)
                {
                    // a saved match goes on the same, with its setup
                    byte[] file = BattleSave.Save(b, ships, pods);
                    Battle x = BattleSave.Load(file, ships, pods), y = BattleSave.Load(file, ships, pods);
                    Check.That(x.Setup!.Mode == mode && x.VictoryPoints == b.VictoryPoints, $"mode {mode}: setup of the saved match");
                    b = x;
                    for (int k = 0; k < 600; k++, t++) { x.Tick(); y.Tick(); }
                    Check.That(BattleSave.Save(x, ships, pods).AsSpan().SequenceEqual(BattleSave.Save(y, ships, pods)), $"mode {mode}: the saved match goes on differently");
                }
            }
            lines[n] = $"     {map.LayoutName}: status {b.Status} after {t / 60} s, points {(b.Scores == null ? "-" : string.Join(' ', b.Scores))} (goal {b.VictoryPoints}), "
                + string.Join("; ", b.World.Teams.Take(map.TeamCount).Select(x => $"{x.Stats.Destroyed}/{x.Stats.Lost}/{x.Stats.Captured} {x.Stats.Hits}/{x.Stats.Shots} {x.Stats.PeopleKilled}/{x.Stats.PeopleLost} {x.Stats.Score}"))
                + "; " + string.Join(' ', b.Objectives.Where(o => o.Status > 0).Select(o => $"{o.TextId}:{o.Status}"));
            if (mode == 0) Check.That(b.Status != 0 && b.Scores is { } p && p.Max() >= 3 && p[3] == 0, "death match: " + lines[n]);
        });
        foreach (var l in lines) Console.WriteLine(l);
    }

    /// <summary>Every mode, map and goal, once won by the player and once by team 1 (in the last mode: the player's or the enemies' bases fall).
    /// The other ships are out of the way and shields are down, the rest is up to the script and the transporters.</summary>
    public static void MatchesEnd(GameData d)
    {
        var ships = new ShipData(d);
        var pods = Pod.LoadAll(d.Missions);
        var text = d.Strings;
        var r = new Roster(d);
        var founder = ships.Components.First(c => c.Name == "Founder");
        var cases = Enumerable.Range(0, Skirmish.Modes.Length / 2).SelectMany(m => Enumerable.Range(0, Skirmish.Modes[m].Maps.Length)
            .SelectMany(map => Enumerable.Range(0, Skirmish.Modes[m].Options.Length).SelectMany(goal => new[] { 0, 1 }.Select(winner => (m, map, goal, winner))))).ToArray();
        var lines = new string[cases.Length];
        System.Threading.Tasks.Parallel.For(0, cases.Length, new() { MaxDegreeOfParallelism = 4 }, n =>
        {
            var (mode, m, goal, winner) = cases[n];
            var s = new SkirmishState { Mode = mode, Map = m, Victory = goal };
            var map = Map(d, s);
            var rnd = new Random(n);
            for (int i = 1; i < 8; i++)
            {
                s.Slots[i].Ships = Skirmish.BuyShips(r, s.Slots[i].Race = i % 8, 75000, rnd);
                if (i >= map.TeamCount) s.Slots[i].State = SlotState.Closed;
            }
            var fleet = Skirmish.BuyFleet(r, 0, 250000, rnd).Select(f => new FleetShip(f.Ship, text[f.Name], f.Captain, f.Devices)).ToList();
            // the odd goals with two people, as in a network game: each has an own result
            bool two = goal % 2 == 1;
            var b = new Battle(ships, pods, map, fleet, i => text[i], n + 1, 0.5f, s, two ? new Dictionary<int, IReadOnlyList<FleetShip>> { [0] = fleet, [1] = [.. s.Slots[1].Ships.Select(f => new FleetShip(f.Class, "", 0, []))] } : null);
            string what = $"{map.LayoutName} goal {b.VictoryPoints} winner {winner}";
            var w = b.World;
            for (int i = 0; i < 10; i++) b.Tick();
            Check.That(b.Status == 0 && b.Objectives[0].Status == 1, $"{what}: starts with status {b.Status}");
            var hero = w.Ships.First(o => o.Alive && o.TeamId == winner && o.Class.Selectable);
            var security = ships.Components.First(c => c.Type == CompType.SecurityCrew && c.Race == hero.Class.Race);
            bool bases = b.Scores == null;
            foreach (var o in w.Ships) if (mode != 0 && o != hero && o.Class.Selectable) o.Hidden = true;
            // where the original's scripts look, SetupLocations and Control
            int[] places = mode is 1 or 2 ? [.. w.Ships.Where(o => o.TeamId == 7).Concat(w.Grounds.Where(g => g.TeamId == 7)).Select(o => o.Id)] : [];
            int t = 0;
            for (; t < 60 * 60 * 20 && b.Status == 0; t++)
            {
                hero.Decloak();      // ships that can cloak do so by themselves
                hero.ShieldFore = hero.ShieldAft = hero.ShieldMax;
                if (t % 120 == 0) switch (mode)
                {
                    case 0:
                        if (b.Scores!.Max() < b.VictoryPoints && w.Ships.FindLast(o => o.Alive && o.Class.Selectable && w.IsEnemy(winner, o.TeamId)) is { } victim) victim.Damage(hero, 1e6f, null);
                        break;
                    case 1 or 2:
                        if (places.Select(w.ShipById).FirstOrDefault(o => o is { Alive: true } && o.TeamId != winner) is not { } place) break;
                        if (World.Distance(hero, place) > 8000) hero.Pos = place.Pos + new System.Numerics.Vector3(place.Class.Radius + 1500, 0, 0);
                        place.ShieldFore = place.ShieldAft = 0;
                        while (hero.CrewCount(winner, CompType.SecurityCrew) < 100) hero.Install(security);
                        hero.ScriptTransport(place, true, (int)CompType.SecurityCrew, 5);
                        break;
                    case 3:
                        if (w.Ships.Concat(w.Grounds).FirstOrDefault(o => o.Alive && o.Components.Exists(c => c.Def == founder)) is not { } holder) break;
                        if (holder == hero) { hero.Pos = w.ShipById(new[] { 105, 10 }[winner])!.Pos + new System.Numerics.Vector3(12000, 0, 0); break; }
                        hero.Pos = holder.Pos + new System.Numerics.Vector3(holder.Class.Radius + 1500, 0, 0);
                        holder.ShieldFore = holder.ShieldAft = 0;
                        // as the panel does it
                        if (winner == 0) { hero.Order(OrderCode.SetTransportTarget, holder.Id); hero.Order(OrderCode.SelectForRetrieval, 2, holder.Devices.ToList().FindIndex(c => c.Def == founder)); }
                        else hero.ScriptTransport(holder, false, (int)CompType.Passenger, 1);
                        break;
                    case 4:
                        if (w.Ships.Find(o => o.Alive && o.Category == ObjCategory.Starbase && w.IsEnemy(0, o.TeamId) == (winner == 0)) is { } fort) fort.Damage(hero, 1e6f, null);
                        break;
                }
                b.Tick();
                Check.That(b.Scripts.LastError == null, $"{what} tick {t}: {b.Scripts.LastError}");
            }
            for (int i = 0; i < 5; i++) b.Tick();
            Check.That(b.StatusOf(0) == b.Status && (!two || b.StatusOf(1) == 4 - b.Status), $"{what}: results {b.StatusOf(0)} {b.StatusOf(1)}, the script says {b.Status}");
            lines[n] = $"     {what}: status {b.Status} after {t / 60} s, points {(bases ? "-" : string.Join(' ', b.Scores!))}";
        });
        for (int n = 0; n < cases.Length; n++) Check.That(lines[n].Contains($"status {(cases[n].winner == 0 ? 3 : 1)} "), lines[n]);
    }
}
