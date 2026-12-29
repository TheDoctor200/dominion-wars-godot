using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;

namespace DW.Sim;

public enum SlotState { Human, Computer, Closed }

/// <summary>One of the eight sides of a skirmish. Slot i is team i of the layout.</summary>
public sealed class SkirmishSlot
{
    public SlotState State;
    /// <summary>Index into <see cref="Skirmish.Races"/>, for the first eight the game's <see cref="Formats.Race"/>.</summary>
    public int Race;
    /// <summary>0 = independent, else slots with the same number are allies.</summary>
    public int Team;
    /// <summary>What the computer bought: class and string id of the name.</summary>
    public List<(int Class, int Name)> Ships = [];
}

/// <summary>The choices of the skirmish setup (screen 0x1b). Plain data; the player's own ships are the campaign state's fleet.</summary>
public sealed class SkirmishState
{
    /// <summary>Index into <see cref="Skirmish.Modes"/>.</summary>
    public int Mode;
    public int Map, Credits = 2, Victory;
    public SkirmishSlot[] Slots = [.. Enumerable.Range(0, 8).Select(i => new SkirmishSlot { State = i == 0 ? SlotState.Human : SlotState.Computer })];
}

/// <summary>The rules of the skirmish setup: tables at 0x4e9588 and 0x4dfb18, purchases 0x45af50, 0x45b180.</summary>
public static class Skirmish
{
    /// <param name="Pictures">of the maps, in the interface art</param>
    /// <param name="Options">Value = what GET_VICTORY_POINTS returns; for the last mode RESPAWN_ bits</param>
    public sealed record Mode(string Name, string[] Maps, int[] Pictures, string Victory, (string Name, int Value)[] Options);

    // the engine has these texts outside its string table
    public static readonly string[] Races = ["Federation", "Klingon", "Cardasian", "Jem'Hadar", "Bajorian", "Maquis", "Romulan", "Ferengi", "Random"];
    public const int RandomRace = 8, PlayerRaces = 4;
    public static readonly int[] Money = [25000, 75000, 100000, 175000, 250000];

    static readonly Mode[] basic =
    [
        new("Death Match", Maps("Free For All", 4), [0x1200, 0x1201, 0x1202, 0x1203], "Total Kills", [("three", 3), ("five", 5), ("ten", 10), ("twenty", 20), ("fifty", 50)]),
        new("Conquest", Maps("Conquest", 5), [0x1204, 0x1205, 0x1206, 0x1207, 0x1208], "Captured Planets", [("two", 2), ("three", 3), ("four", 4), ("six", 6), ("eight", 8)]),
        new("Domination", Maps("Domination", 5), [0x1209, 0x120a, 0x120b, 0x120c, 0x120d], "Victory Points", [("50", 50), ("100", 100), ("250", 250), ("500", 500)]),
        // the game has five maps, but offers three
        new("Find the Founder", Maps("Find the Founder", 3), [0x120e, 0x120f, 0x1210], "Victory Points", [("three", 3), ("five", 5), ("ten", 10), ("twenty", 20)]),
        new("Attack/Defend StarBase", ["Attack OWP", "DS9 Assault"], [0x1214, 0x1213], "Respawn Ships", [("In Docks", 28), ("Start Location", 13), ("Off", 0)]),
    ];
    /// <summary>The second five are the first ones with ships bought for the player.</summary>
    public static readonly Mode[] Modes = [.. basic, .. basic.Select(m => m with { Name = "Instant Action: " + m.Name })];

    static string[] Maps(string name, int n) => [.. Enumerable.Range(1, n).Select(i => $"{name} {i}")];

    public static bool Instant(SkirmishState s) => s.Mode >= basic.Length;
    /// <summary>Entry of group 2 of the mission archive.</summary>
    public static int LayoutEntry(SkirmishState s) => MissionTable.Multiplayer[s.Mode % basic.Length].First + s.Map;
    public static int VictoryValue(SkirmishState s) => Modes[s.Mode].Options[s.Victory].Value;

    /// <summary>Ships for sale, 0x4dfb18: class and the string id of the first of its six names, race by race.</summary>
    static readonly (int Class, int Name, int Race)[] shop =
    [
        (22, 238, 0), (15, 250, 0), (44, 1583, 0), (30, 256, 0), (1, 274, 0), (6, 244, 0), (12, 262, 0), (10, 268, 0),
        (3, 352, 1), (18, 358, 1), (46, 1595, 1), (19, 364, 1), (7, 370, 1), (20, 376, 1),
        (9, 280, 2), (11, 286, 2), (45, 1589, 2), (14, 292, 2), (2, 298, 2), (31, 304, 2), (13, 310, 2),
        (8, 316, 3), (17, 322, 3), (4, 328, 3), (41, 346, 3), (35, 334, 3), (43, 340, 3),
        (33, 394, 4), (23, 400, 5), (21, 388, 6), (24, 382, 7),
    ];
    static readonly int[] raceStart = [0, 8, 14, 21, 27, 28, 29, 30, 30];   // 0x4dfcd0
    static bool NeverBought(int cls) => cls is 30 or 44 or 45 or 46;

    /// <summary>What a slot's ships cost with the captain 0 all of them get.</summary>
    public static int CostOf(Roster r, SkirmishSlot s) => s.Ships.Sum(x => r.Ships[x.Class].Cost + r.CostOf(r.Captains[0]));

    /// <summary>0x45b900: one ship of a race, -1 = too expensive. Races with a list get one of those before the best they can pay;
    /// the lists are not quite in order of price, so the computer may overdraw its account a little, as in the original.</summary>
    static int PickShip(Roster r, int race, int money, Random rnd)
    {
        int first = raceStart[race];
        if (race >= PlayerRaces) return Price(first) <= money ? first : -1;
        for (int best = raceStart[race + 1] - 1; best > first; best--)
            if (Price(best) <= money)
            {
                int pick;
                do pick = first + rnd.Next(best - first); while (NeverBought(shop[pick].Class));
                return pick;
            }
        return -1;
        int Price(int i) => r.Ships[shop[i].Class].Cost + r.CostOf(r.Captains[0]);
    }

    /// <summary>The computer's purchase, 0x45af50 / 0x489950.</summary>
    public static List<(int Class, int Name)> BuyShips(Roster r, int race, int money, Random rnd)
    {
        var list = new List<(int Class, int Name)>();
        int spent = 0;
        for (int i = 0; i < 6; i++)
        {
            int pick;
            if (race == RandomRace)      // six different ones, whatever they cost
                do
                {
                    if (money <= 10000) pick = rnd.Next(30);
                    else { int any; do any = rnd.Next(9); while (any is 6 or 7); pick = raceStart[any]; }
                } while (NeverBought(shop[pick].Class) || list.Any(s => s.Class == shop[pick].Class));
            else if ((pick = PickShip(r, race, money - spent, rnd)) < 0) continue;
            list.Add((shop[pick].Class, shop[pick].Name));
            spent += r.Ships[shop[pick].Class].Cost + r.CostOf(r.Captains[0]);
        }
        return list;
    }

    /// <summary>What the player can buy, 0x45ac80: all captains and devices of the own race, ships also of its friends.</summary>
    public static (List<Roster.Offer> Ships, List<int> Captains, List<int> Devices) Offers(Roster r, int race)
    {
        int[] friends = race switch { 0 => [0, 6, 7, 5, 4], 1 => [1, 7, 5], 2 => [2, 6, 7], _ => [3, 7] };
        return ([.. shop.Where(s => friends.Contains(s.Race)).Select(s => new Roster.Offer(s.Class, [.. Enumerable.Range(s.Name, 6)]))],
            [.. Enumerable.Range(0, r.Captains.Count).Where(c => r.Captains[c].Race == race).OrderBy(c => r.CostOf(r.Captains[c]))],
            [.. Enumerable.Range(0, r.Devices.Count).Where(d => r.Devices[d] is { Cost: not -1, Icon: not -1 } v && (v.Race == 10 || v.Race == race)).OrderBy(d => r.Devices[d].Cost)]);
    }

    /// <summary>The fleet the player gets in the instant modes, 0x45b180.</summary>
    public static List<(int Ship, int Name, int Captain, List<int> Devices)> BuyFleet(Roster r, int race, int money, Random rnd)
    {
        var fleet = new List<(int Ship, int Name, int Captain, List<int> Devices)>();
        int spent = 0;
        for (int i = 0; i < 6; i++)
        {
            int pick = PickShip(r, race, money - spent, rnd);
            if (pick < 0) continue;
            int cls = shop[pick].Class;
            int captain = r.Captains.FindIndex(c => c.Race == race && fleet.All(f => r.Captains[f.Captain] != c) && r.CanCommand(c, r.Ships[cls])
                && spent + r.CostOf(c) + r.Ships[cls].Cost <= money);
            if (captain < 0) continue;
            spent += r.CostOf(r.Captains[captain]) + r.Ships[cls].Cost;
            fleet.Add((cls, shop[pick].Name + fleet.Count(f => f.Ship == cls), captain, []));
        }
        for (int round = 0; round < 2; round++) foreach (var f in fleet) AddDevice(f.Devices);
        // the original counts the crew of the slot last shown in fleet setup here, whichever ship it fills
        foreach (var f in fleet)
            foreach (int kind in (int[])[7, 6, 5])
            {
                var s = r.Ships[f.Ship];
                int crew = r.Devices.FindIndex(d => d.Crew == kind && d.Race == race), max = kind == 5 ? s.MaxRed : kind == 6 ? s.MaxYellow : s.MaxBlue;
                if (crew < 0) crew = r.Devices.FindIndex(d => d.Crew == kind && d.Race == 10);
                while (crew >= 0 && s.Devices.Concat(f.Devices).Count(d => r.Devices[d].Crew == kind) < max && spent + r.Devices[crew].Cost < money) Buy(f.Devices, crew);
            }
        while (money - spent >= 300 && fleet.Count > 0 && fleet.All(f => AddDevice(f.Devices))) { }
        return fleet;

        void Buy(List<int> to, int d) { to.Add(d); spent += r.Devices[d].Cost; }
        // 0x45ba70: the first in the list that the ship lacks. Literal: 8, not 10 as in the shop
        bool AddDevice(List<int> to)
        {
            int d = Enumerable.Range(0, r.Devices.Count).FirstOrDefault(d => r.Devices[d] is { Cost: not -1, Icon: not -1 } v && (v.Race == 8 || v.Race == race) && !to.Contains(d) && v.Cost < money - spent, -1);
            if (d >= 0) Buy(to, d);
            return d >= 0;
        }
    }

    /// <summary>0x468ba0: independent slots fight everybody, teams each other. A layout team without enemies (a neutral one) starts nothing.</summary>
    public static bool Hostile(SkirmishState s, MissionLayout map, int a, int b)
    {
        if (!Open(s, map, a) || !Open(s, map, b)) return a < map.Teams.Length && b < map.Teams[a].EnemyOf.Length && map.Teams[a].EnemyOf[b];
        return a != b && Fights(map, a) && (s.Slots[a].Team == 0 || s.Slots[a].Team != s.Slots[b].Team && Fights(map, b));
    }

    static bool Fights(MissionLayout map, int team) => map.Teams[team].EnemyOf.Any(e => e);
    public static bool Open(SkirmishState s, MissionLayout map, int slot) => slot < s.Slots.Length && slot < map.TeamCount && s.Slots[slot].State != SlotState.Closed;
    /// <summary>The ships of a slot the player closed are not in the battle, 0x48bce0.</summary>
    public static bool Removed(SkirmishState s, MissionLayout map, int team) => team < map.TeamCount && !Open(s, map, team) && Fights(map, team);
}

/// <summary>What a team did in a battle, the 0x2c-byte records at 0x74ac28.</summary>
public sealed class TeamStats
{
    public int Destroyed, Lost, Captured, PeopleKilled, PeopleLost, Shots, Hits;
    /// <summary>Sizes of destroyed ships, docks included; mean size of the own losses and of the captured ships.</summary>
    public float DestroyedSize, LostSize, CapturedSize;

    internal void Lose(int size) { LostSize = (LostSize * Lost + size) / (Lost + 1); Lost++; }
    internal void Capture(int size)
    {
        // literal, 0x425160: every ship counts twice, once before its size joins the mean
        Captured++;
        CapturedSize = (CapturedSize * Captured + size) / (Captured + 1);
        Captured++;
    }

    /// <summary>0x45c4dd</summary>
    public int Score => (int)((int)((int)(DestroyedSize * 100) - Math.Min(Destroyed, Lost) * LostSize * 20) + Captured * CapturedSize * 50);
}
