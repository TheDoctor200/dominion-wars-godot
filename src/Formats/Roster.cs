using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DW.Formats;

/// <summary>rs/Missions/shipcapt.mis: ships, captains, devices and who may have which in a campaign (loader near 0x41b1a0).
/// Only the fields the menus show are decoded; numbers are floats in the file.</summary>
public sealed class Roster
{
    /// <param name="Name">string ids throughout</param>
    /// <param name="MinRed">crew limits in units of the crew device</param>
    public sealed record Ship(int Class, int Race, int Name, int Type, float Speed, int Cost,
        int MinRed, int MaxRed, int MinYellow, int MaxYellow, int MinBlue, int MaxBlue, int[] Devices);
    public sealed record Captain(string Name, int ShortName, int FullName, int Portrait, int Race, int Rank, float Command, float Tactical, int Experience, int[] Abilities);
    /// <param name="Crew">5 red, 6 yellow, 7 blue crew; everything else is equipment</param>
    /// <param name="Count">people in one unit of crew</param>
    /// <param name="Kind">0 weapon, 2 shield (0x46edc0)</param>
    public sealed record Device(int Crew, int Name, int Description, int Icon, int Race, int Cost, float Value, int Count, int Kind);
    /// <summary>A commendation. <see cref="Reward"/> gives it to captains of its race (10: any) for <paramref name="MinXp"/> in one mission
    /// and enough points in two kinds of experience (XP_*).</summary>
    /// <param name="Picture">icon number</param>
    public sealed record Ability(int Id, int Picture, int Name, int Race, float MinXp, int Kind1, float Points1, int Kind2, float Points2);
    /// <summary>A ship class on offer with the names of its ships.</summary>
    public sealed record Offer(int Ship, List<int> Names);

    public List<Ship> Ships { get; } = [];
    public List<Captain> Captains { get; } = [];
    public List<Device> Devices { get; } = [];
    public List<Ability> Abilities { get; } = [];

    readonly float[][] _tables = new float[13][];
    float[] RankXp => _tables[1];
    float[] MaxClass => _tables[2];
    float[] CaptainCost => _tables[7];
    float[] LossPenalty => _tables[8];
    float[] XpRules => _tables[9];       // six per kind: kind, maximum count, points for four races
    const int MaxAbilities = 64;

    public Roster(GameData data) : this(File.ReadAllBytes(data.PathOf("rs/Missions/shipcapt.mis"))) { }

    public Roster(byte[] d)
    {
        var r = new BinaryReader(new MemoryStream(d));
        if (r.ReadInt32() != 0x53494d) throw new InvalidDataException("shipcapt.mis is not a mission file");   // "MIS\0"
        r.ReadInt32();
        for (int t = 0; t < _tables.Length; t++) _tables[t] = Floats(r.ReadInt32());
        foreach (var b in Records(0x74))
            Devices.Add(new(I(b, 0), I(b, 4), I(b, 8), I(b, 0xc), I(b, 0x10), I(b, 0x14), F(b, 0x18), I(b, 0x48), I(b, 0x30)));
        foreach (var b in Records(12)) { }
        for (int n = r.ReadInt32(); n > 0; n--)
        {
            var b = r.ReadBytes(0x138);
            var dev = new int[r.ReadInt32()];
            for (int i = 0; i < dev.Length; i++) dev[i] = S(r.ReadBytes(24), 4);
            Ships.Add(new(I(b, 0x24), I(b, 0x28), I(b, 0x2c), I(b, 0x30), F(b, 0x64), I(b, 0x90),
                I(b, 0x94), I(b, 0x98), I(b, 0xa4), I(b, 0xa8), I(b, 0x9c), I(b, 0xa0), dev));
        }
        foreach (var b in Records(0x38)) Abilities.Add(new(I(b, 0), I(b, 8), I(b, 0xc), I(b, 4), F(b, 0x10), I(b, 0x28), F(b, 0x2c), I(b, 0x30), F(b, 0x34)));
        foreach (var b in Records(0x1fc))
        {
            int rank = I(b, 0x54);
            var ab = new List<int>();
            for (int p = 0x64; p < 0x64 + 4 * MaxAbilities && F(b, p) >= 0; p += 4) ab.Add(I(b, p));
            Captains.Add(new(Strings.Decode(b.AsSpan(0, 32)).Split('\0')[0], S(b, 0x20), S(b, 0x22), S(b, 0x26), S(b, 0x28), rank,
                F(b, 0x58), F(b, 0x5c), Math.Max(I(b, 0x60), rank > 0 ? (int)RankXp[rank - 1] : 0), [.. ab]));
        }

        float[] Floats(int n) { var f = new float[n]; for (int i = 0; i < n; i++) f[i] = r.ReadSingle(); return f; }
        IEnumerable<byte[]> Records(int size) { for (int n = r.ReadInt32(); n > 0; n--) yield return r.ReadBytes(size); }
        static float F(byte[] b, int p) => BitConverter.ToSingle(b, p);
        static int I(byte[] b, int p) => (int)F(b, p);
        static int S(byte[] b, int p) => BitConverter.ToInt16(b, p);
    }

    /// <summary>0x46ba20</summary>
    public int CostOf(Captain c)
    {
        int r = c.Rank - 1, b = (int)CaptainCost[r * 2];
        int cost = Math.Max(b, (int)((c.Experience - RankXp[r]) * CostStep[r]) + b);
        return r < 4 ? Math.Min(cost, (int)CaptainCost[r * 2 + 2] - 1) : cost;
    }
    static readonly int[] CostStep = [2, 4, 7, 10, 10];

    /// <summary>What a mission makes of a captain (0x41b450): experience, up to two commendations, rank, tactic skill. A lost ship costs
    /// experience by its size, which can also cost the rank.</summary>
    /// <param name="counts">events per XP_* kind in this mission</param>
    /// <param name="points">experience per XP_* kind in this mission</param>
    /// <returns>New: how many of the last abilities are new</returns>
    public (Captain Captain, int Earned, int New) Reward(Captain c, Ship ship, bool survived, IReadOnlyList<int> counts, IReadOnlyList<float> points)
    {
        int earned = survived ? (int)points.Sum() : -(int)LossPenalty[ship.Class - 1];
        var medals = c.Abilities.ToList();
        for (int left = earned; left != 0 && medals.Count - c.Abilities.Length < 2 && medals.Count < MaxAbilities && Next() is { } m; left -= (int)m.MinXp) medals.Add(m.Id);
        int xp = Math.Max(0, c.Experience + earned);
        return (c with
        {
            Experience = xp, Abilities = [.. medals], Rank = Array.FindLastIndex(RankXp, x => x <= xp) + 1,
            Tactical = c.Tactical + Math.Min(100, counts[0] * 10 / XpRules[1]),
        }, earned, medals.Count - c.Abilities.Length);

        // 0x41b2a0: the whole of the earned experience counts for the second one too; those without conditions come last
        Ability? Next() => Abilities.Find(a => Open(a) && points[a.Kind1] >= a.Points1 && points[a.Kind2] >= a.Points2) ?? Abilities.Find(a => Open(a) && a.Points1 == 0);
        bool Open(Ability a) => earned >= a.MinXp && (a.Race == 10 || a.Race == c.Race) && !medals.Contains(a.Id);
    }

    /// <summary>The part of a captain that changes, for saved games: rank, experience, tactic skill, abilities.</summary>
    public static float[] Pack(Captain c) => [c.Rank, c.Experience, c.Tactical, .. c.Abilities.Select(a => (float)a)];

    /// <summary>Reverse of <see cref="Pack"/>; null if the values are impossible.</summary>
    public Captain? Unpack(int captain, float[]? v) =>
        captain >= 0 && captain < Captains.Count && v is { Length: >= 3 and <= 3 + MaxAbilities } && v[0] is 1 or 2 or 3 or 4 or 5
        && v[1] is >= 0 and < 1e6f && v[2] is >= 0 and < 1e6f && v.Skip(3).All(a => Abilities.Any(b => b.Id == a))
            ? Captains[captain] with { Rank = (int)v[0], Experience = (int)v[1], Tactical = v[2], Abilities = [.. v.Skip(3).Select(a => (int)a)] } : null;

    /// <summary>A captain's rank limits the size of the ship (table at 0xa35a40).</summary>
    public bool CanCommand(Captain c, Ship s) => MaxClass[c.Rank * 5 + s.Class - 6] >= 0;
    public int MaxClassOf(Captain c) => Enumerable.Range(1, 5).Last(k => MaxClass[c.Rank * 5 + k - 6] >= 0);

    /// <summary>What a campaign (0 Federation, 1 Dominion) offers before mission 0..n, 0x477b00. Captains and devices are sorted by price.</summary>
    public (List<Offer> Ships, List<int> Captains, List<int> Devices) Available(int campaign, int mission)
    {
        var ships = new List<Offer>();
        var t = _tables[10];
        for (int i = 0; i < t.Length; i += 4)
        {
            int ship = (int)t[i + 2];
            if (t[i] != campaign + 1 || t[i + 1] > mission + 1) continue;
            if (mission == 2 ? campaign == 0 && t[i + 1] != 3 : Gone(Ships[ship].Race)) continue;
            var o = ships.Find(o => o.Ship == ship);
            if (o == null) ships.Add(o = new(ship, []));
            if (o.Names.Count < 6) o.Names.Add((int)t[i + 3]);
        }
        t = _tables[11];
        var captains = new List<int>();
        for (int i = 0; i < t.Length; i += 3)
            if (t[i] == campaign + 1 && t[i + 1] <= mission + 1 && !Gone(Captains[(int)t[i + 2]].Race)) captains.Add((int)t[i + 2]);
        t = _tables[12];
        var devices = new List<int>();
        for (int i = 0; i < t.Length; i += 3)
            if (t[i] == campaign + 1 && t[i + 1] <= mission + 1 && Devices[(int)t[i + 2]] is { Cost: > 0, Icon: >= 0, Name: >= 0 }) devices.Add((int)t[i + 2]);
        return (ships, [.. captains.OrderBy(c => CostOf(Captains[c]))], [.. devices.OrderBy(v => Devices[v].Cost)]);

        // allies that leave the Dominion during its campaign
        bool Gone(int race) => campaign == 1 && (mission >= 5 && race == 2 || mission >= 9 && race == 8);
    }
}
