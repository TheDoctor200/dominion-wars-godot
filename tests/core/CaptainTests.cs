using System.Linq;
using DW.Formats;
using DW.Sim;

/// <summary>What a mission makes of a captain (0x41b450, 0x41b2a0).</summary>
static class CaptainTests
{
    static (int[] Counts, float[] Points) Earned(params (Xp Kind, int Count, float Points)[] events)
    {
        var (counts, points) = (new int[17], new float[17]);
        foreach (var e in events) (counts[(int)e.Kind], points[(int)e.Kind]) = (e.Count, e.Points);
        return (counts, points);
    }

    public static void ExperienceMedalsRankAndSkill(GameData d)
    {
        var r = new Roster(d);
        var guei = r.Captains[10];                          // Federation, rank 1, 225 points, tactic skill 10, one commendation
        Check.That(guei is { Rank: 1, Experience: 225, Tactical: 10, Abilities: [11] }, $"captain 10 is {guei}");
        var small = r.Ships.First(s => s.Class == 1);

        var (counts, points) = Earned((Xp.ShotHit, 10, 20), (Xp.ShipDestroyed, 4, 400));
        var a = r.Reward(guei, small, true, counts, points);
        Check.That(a is { Earned: 420, New: 0, Captain: { Experience: 645, Rank: 1, Tactical: 15 } }, $"little: {a}");

        // 1000 points and a Cardassian fought: the first in the table is 0, then 2 needs a Jem'Hadar, 8 needs repairs
        (counts, points) = Earned((Xp.ShotHit, 20, 40), (Xp.ShipDestroyed, 22, 1100), (Xp.RepairedComponent, 1, 5), (Xp.FoughtCardassian, 1, 1));
        var b = r.Reward(guei, small, true, counts, points);
        Check.That(b.Earned == 1146 && b.New == 2 && b.Captain.Abilities.SequenceEqual([11, 0, 8]), $"medals {string.Join(',', b.Captain.Abilities)}");
        Check.That(b.Captain is { Experience: 1371, Rank: 2, Tactical: 20 } && r.CostOf(b.Captain) > r.CostOf(guei), $"promoted: {b.Captain}, {r.CostOf(b.Captain)}");
        Check.That(guei.Experience == 225 && guei.Abilities.Length == 1, "the roster stays as it is");
        var again = r.Reward(b.Captain, small, true, counts, points).Captain.Abilities;
        Check.That(again.Length > 3 && again.Distinct().Count() == again.Length, "no commendation twice");

        // losing a ship of the second class costs 300 whatever was earned, and here the rank
        var lost = r.Reward(b.Captain with { Experience = 900 }, r.Ships.First(s => s.Class == 2), false, counts, points);
        Check.That(lost is { Earned: -300, New: 0, Captain: { Experience: 600, Rank: 1 } }, $"lost: {lost}");
        Check.That(r.Reward(guei, small with { Class = 5 }, false, counts, points).Captain.Experience == 0, "never below 0");
    }

    public static void SavedCaptains(GameData d)
    {
        var r = new Roster(d);
        var c = r.Captains[10] with { Rank = 3, Experience = 2000, Tactical = 32.5f, Abilities = [11, 0, 8] };
        var back = r.Unpack(10, Roster.Pack(c));
        Check.That(back != null && back.Abilities.SequenceEqual(c.Abilities) && back with { Abilities = c.Abilities } == c, $"{back}");
        float[] good = [1, 100, 10, 0];
        Check.That(r.Unpack(0, good) != null, "good");
        Check.That(r.Unpack(-1, good) == null && r.Unpack(60, good) == null && r.Unpack(0, null) == null && r.Unpack(0, [1, 2]) == null, "no such captain, too short");
        foreach (float[] bad in new float[][] { [0, 100, 10], [6, 100, 10], [float.NaN, 100, 10], [1, -1, 10], [1, float.NaN, 10], [1, 100, float.PositiveInfinity], [1, 100, 10, 13], [1, 100, 10, .. new float[65]] })
            Check.That(r.Unpack(0, bad) == null, string.Join(',', bad));
    }

    /// <summary>Skill and commendations of the campaign reach the ship.</summary>
    public static void ProgressCountsInBattle(GameData d)
    {
        var (ships, r) = (new ShipData(d), new Roster(d));
        var map = MissionLayout.Parse(System.Text.Encoding.Latin1.GetString(d.Missions.Read(2, 0)));
        Ship First(Roster.Captain? c) => new Battle(ships, Pod.LoadAll(d.Missions), map, [new(ships.Class("Galaxy").Index, "Test", 10, [], c)], _ => "").Fleet[0];
        var plain = First(null);
        var better = First(r.Captains[10] with { Tactical = 95, Rank = 5, Abilities = [11, 0, 8] });
        Check.That(ships.CaptainAccuracy(better.Captain!.Def.TacticSkill) > ships.CaptainAccuracy(plain.Captain!.Def.TacticSkill), "aim");
        Check.That(plain.Add(Mod.AccuracyVsCardassian) == 0 && better.Add(Mod.AccuracyVsCardassian) == 0.1f && better.Mul(Mod.RepairTime) < 0.91f, $"commendations {better.Add(Mod.AccuracyVsCardassian)} {better.Mul(Mod.RepairTime)}, before {plain.Add(Mod.AccuracyVsCardassian)} {plain.Mul(Mod.RepairTime)}");
        // attacking counts as having fought that race, once
        var foe = better.World.Ships.First(s => s.Class.Race == Race.Cardassian);
        for (int i = 0; i < 3; i++) better.ScriptAttack(foe, 5000, 3);
        Check.That(better.Captain.XpCount[(int)Xp.FoughtCardassian] == 1 && better.Captain.XpPoints[(int)Xp.FoughtCardassian] == 1, "fought a Cardassian");
    }
}
