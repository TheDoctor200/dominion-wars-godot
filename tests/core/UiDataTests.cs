using System.Linq;
using DW.Formats;

static class UiDataTests
{
    public static void StringTable(GameData data)
    {
        var s = data.Strings;
        Check.That(s[0] == "##UNASSIGNED##", "text 0");
        Check.That(s[1121].Length > 3 && s[855].Length > 1 && s[-1] == "" && s[99999] == "", "texts by id");
        Check.That(s.WidgetText(0x449, 60, 110).Length > 3, "widget label");
        Check.That(s.Campaigns.Count == 2 && s.Campaigns.All(c => c.Length == 10), "ten missions per campaign");
        Check.That(s.Campaigns[0][0].Layout == "F1Mis.lay", "first layout");
    }

    public static void EffectPrograms(GameData data)
    {
        var e = data.Strings.Effects;
        Check.That(e.Count == 149, $"{e.Count} programs");
        for (int i = 0; i < e.Count; i++)
        {
            Check.That(e.Get(i) is [.., -7, >= 0 and < 148] or [.., -6 or -8 or -20], $"program {i} has no end");
            Check.That(e.Frames(i).All(h => h is > 0x8000 and < 0xa100), $"program {i} pictures");
        }
        Check.That(Enumerable.Range(0, 148).Count(i => e.Frames(i).Any()) > 100 && e.Get(-1) is [-8] && e.Get(500) is [-8], "pictures, numbers outside the table");
    }

    public static void Fonts(GameData data)
    {
        for (int i = 0; i < 10; i++)
        {
            var f = GameFont.Parse(data.Art.Read(20, i));
            Check.That(f.Height is > 4 and < 100 && f.Measure("ABC"u8) > 10, $"font {i} height {f.Height}");
            var wrapped = f.Wrap("one two three\nfour"u8.ToArray(), f.Measure("one two"u8));
            Check.That(wrapped.Count == 3 && wrapped[0].SequenceEqual("one two"u8.ToArray()), $"wrap with font {i}");
        }
    }

    public static void BigNumberFontShowsTheRightDigits(GameData data)
    {
        var f = GameFont.Parse(data.Art.Read(20, 9));
        // '1' is the narrowest digit
        Check.That("023456789"u8.ToArray().All(c => f.Glyphs[f.Index((byte)'1')].Width < f.Glyphs[f.Index(c)].Width), "1 is narrowest");
    }

    public static void Briefings(GameData data)
    {
        foreach (var m in data.Strings.Campaigns.SelectMany(c => c))
        {
            var b = Briefing.Parse(data.Missions.Read(m.Briefing << 16));
            Check.That(b.Title.Length > 2 && b.Text.Length > 100 && b.Objectives.Count > 0 && b.Objectives.All(o => o.Text.Length > 3), m.Layout);
            Check.That(b.Map >= 0 && data.Missions.Groups[3].Length > b.Map, $"{m.Layout} map");
        }
    }

    public static void RosterOfTheFirstMission(GameData data)
    {
        var r = new Roster(data);
        Check.That(r.Ships.Count == 51 && r.Captains.Count == 60 && r.Devices.Count == 126 && r.Abilities.Count == 26, "counts");
        for (int side = 0; side < 2; side++)
        {
            var (ships, captains, _) = r.Available(side, 0);
            // the captures of the original: a class 1 ship for 2000 and a captain for 800 are the first on offer
            Check.That(ships.Any(o => r.Ships[o.Ship] is { Class: 1, Cost: 2000 }), "small ship");
            Check.That(r.CostOf(r.Captains[captains[0]]) == 800 && r.MaxClassOf(r.Captains[captains[0]]) == 1, "cheapest captain");
        }
    }
}
