using System;
using System.IO;
using System.Linq;
using System.Text;
using DW.Formats;

static class LayoutTests
{
    static MissionLayout Load(GameData d, int entry) => MissionLayout.Parse(Encoding.Latin1.GetString(d.Missions.Read(2, entry)));

    public static void EveryLayoutParses(GameData d)
    {
        var pods = Pod.LoadAll(d.Missions);
        var all = Enumerable.Range(0, 42).Select(i => Load(d, i)).ToList();
        var custom = Directory.GetFiles(d.PathOf("rs/Missions"), "*.lay").Select(f => MissionLayout.Parse(File.ReadAllText(f, Encoding.Latin1))).ToList();
        Check.That(custom.Count >= 6, "custom layouts");
        foreach (var m in all.Concat(custom))
        {
            Check.That(m.Teams.Length == (m == all[41] ? 4 : 8) && m.Teams.All(t => t.EnemyOf.Length == m.Teams.Length), $"{m.LayoutName} teams");
            Check.That(pods.ContainsKey(m.MissionScript) || m == all[41], $"{m.LayoutName}: script {m.MissionScript}");
            foreach (var g in m.Objects.GroupBy(o => o.Id).Where(g => g.Count() > 1)) // the engine's id table keeps the last one
                Console.WriteLine($"     {m.LayoutName}: id {g.Key} used by {string.Join(", ", g.Select(o => o.GetType().Name + " " + o.Number))}");
            foreach (var s in m.Objects.OfType<MissionLayout.Ship>())
            {
                Check.That(s.Team is >= 0 and < 8, $"{m.LayoutName} ship {s.Id} team {s.Team}");
                if (!pods.ContainsKey(s.Brain + ".pod")) Console.WriteLine($"     {m.LayoutName} ship {s.Id}: no brain '{s.Brain}', engine uses psb");
            }
        }
        Console.WriteLine("     " + string.Join(", ", all.Take(42).Concat(custom).SelectMany(m => m.Objects).GroupBy(o => o.GetType().Name).Select(g => $"{g.Key} {g.Count()}")));

        var f1 = all[0];
        Check.That(f1.Radius == 128000 && f1.AmbientArgb == 0x0f0f14 && f1.Objects.Count == 65 && f1.Teams[0].Credits == 12800, "F1 header");
        Check.That(f1.Objects[0] is MissionLayout.Ship { Type: 39, MeshId: 262, Captain: 11, Brain: "psb", X: 496121.90625f }, "F1 first ship");
        Check.That(f1.Objects.Single(o => o.Id == 99) is MissionLayout.Marker { MarkerType: 6, Hidden: true }, "F1 exit marker");
    }

    public static void CampaignOrderMatchesBriefings(GameData d)
    {
        for (int side = 0; side < 2; side++)
            for (int n = 1; n <= 10; n++)
            {
                var m = d.Strings.Campaigns[side][n - 1];
                Check.That(Load(d, m.LayoutEntry).MissionScript.StartsWith(side == 0 ? "F" : "D", StringComparison.OrdinalIgnoreCase), $"{side} {n} layout");
                string text = Encoding.Latin1.GetString(d.Missions.Read(m.Briefing << 16));
                var lines = text.Split('\n').Select(l => l.Trim()).SkipWhile(l => !l.StartsWith("[MISSION_NUM]")).Take(3).ToArray();
                Check.That(string.Join(' ', lines).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w == n.ToString()), $"{side} {n} briefing: {string.Join('|', lines)}");
            }
    }
}
