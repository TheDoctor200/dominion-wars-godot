using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using DW.Formats;

/// <summary>Other versions, languages and incomplete installations, made up from the one at hand.</summary>
static class InstallTests
{
    const string Exe = "ds9dw.exe";
    static readonly string[] Files = [Exe, "rs/Bolts/ds9blt.blt", "rs/Bolts/ds9dat.blt", "rs/Missions/shipcapt.mis"];

    static void InTemp(Action<string> test)
    {
        string dir = Directory.CreateTempSubdirectory("dw-install").FullName;
        try { test(dir); } finally { Directory.Delete(dir, true); }
    }

    static void Put(string root, string file, byte[]? content = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file))!);
        File.WriteAllBytes(Path.Combine(root, file), content ?? []);
    }

    static string Error(Action open)
    {
        try { open(); } catch (InvalidDataException e) { return e.Message; }
        return "";
    }

    public static void AnyFolderOfTheInstallationIsFound(GameData d) => InTemp(top =>
    {
        string game = Path.Combine(top, "Games", "Dominion Wars");
        foreach (string f in Files) Put(game, f.ToUpperInvariant());
        Put(top, "Games/Other/readme.txt");
        foreach (string pick in new[] { "", "/", "/rs", "/RS/bolts", "\\rs\\Bolts\\", "/DS9DW.exe", "/..", "/../.." })
            Check.That(GameData.Find(game + pick) is [var one] && one.TrimEnd('/', '\\') == game, $"picked {pick}: {string.Join('|', GameData.Find(game + pick))}");
        Check.That(GameData.Find(Path.Combine(top, "Games", "Other")) is [], "a neighbour is not taken");
        Check.That(Error(() => GameData.Open(Path.Combine(top, "Games", "Other"))).Contains("No Dominion Wars installation"), "none");
        Check.That(GameData.Find(Path.Combine(top, "nowhere")) is [] && GameData.Find("") is [], "no such folder");

        Put(top, "Patch/ds9dw.exe");      // incomplete ones only count without a complete one
        Check.That(GameData.Find(top) is [var still] && still == game, "a lone exe beside it");
        foreach (string f in Files) Put(Path.Combine(top, "Second"), f);
        Check.That(Error(() => GameData.Open(top)) is var several && several.Contains(game) && several.Contains(Path.Combine(top, "Second")), several);
        File.Delete(Path.Combine(game, Files[2])); File.Delete(Path.Combine(top, "Second", Files[3]));
        Check.That(Error(() => GameData.Open(game)) is var missing && missing.Contains(Files[2]) && !missing.Contains(Files[1]), missing);
    });

    /// <summary>Another version and language: data moved in the file and in memory, a longer header, other base address, texts of other lengths with accents.</summary>
    static byte[] Translated(byte[] exe, Strings text)
    {
        const int gap = 0x3000, rebase = 0x100000, sectionSize = 0x40000;
        int I32(int p) => BitConverter.ToInt32(exe, p);
        int pe = I32(0x3c), first = pe + 24 + BitConverter.ToUInt16(exe, pe + 20), count = BitConverter.ToUInt16(exe, pe + 6), old = I32(pe + 52), size = I32(pe + 80);
        int data = first + 2 * 40, raw = I32(data + 20), rva = I32(data + 12);
        Check.That(Encoding.ASCII.GetString(exe, data, 5) == ".data", "third section");
        // pointers into the data section move by the gap too; higher values are often two coordinates and no pointer
        int Moved(int va) => va < old + 0x1000 || va >= old + rva + I32(data + 16) ? va : va + rebase + (va >= old + rva ? gap : 0);
        byte[] o = [.. exe[..raw], .. new byte[gap], .. exe[raw..], .. new byte[sectionSize]];
        void Set(int p, int v) => BitConverter.TryWriteBytes(o.AsSpan(p), v);
        for (int p = I32(first + 40 + 20); p < I32(data + 20) + I32(data + 16); p += 4) Set(p < raw ? p : p + gap, Moved(I32(p)));
        Set(pe + 52, old + rebase);
        for (int s = data; s < first + count * 40; s += 40) { Set(s + 12, I32(s + 12) + gap); Set(s + 20, I32(s + 20) + gap); }
        // a new section with the texts
        int add = first + count * 40, at = exe.Length + gap, va = size + gap;
        o[pe + 6]++;
        o[pe + 22] |= 0x20;      // large address aware
        Set(add + 12, va); Set(add + 16, sectionSize); Set(add + 20, at);
        int table = Enumerable.Range(raw / 4, (exe.Length - raw) / 4 - 2).Select(i => i * 4).First(p => Enumerable.Range(0, 3).All(k => Text(I32(p + 4 * k)) == text[k]));
        for (int i = 0, q = 0; i < text.Count; i++)
        {
            var bytes = Strings.Encode(French(text[i]) + "\0");
            bytes.CopyTo(o, at + q);
            Set(table + gap + 4 * i, old + rebase + va + q);
            q += bytes.Length;
        }
        return o;

        string Text(int va) => va - old - rva is >= 0 and var k && raw + k < exe.Length - 100 ? Encoding.Latin1.GetString(exe, raw + k, 40).Split('\0')[0] : "";
    }

    static string French(string s) => "«\u00a0" + s.Replace('e', 'é').Replace("oe", "œ") + "…\u00a0»";

    public static void TextsAndMissionsOfOtherVersions(GameData d)
    {
        byte[] exe = File.ReadAllBytes(d.PathOf(Exe));
        var (one, two) = (d.Strings, new Strings(Translated(exe, d.Strings)));
        Check.That(one.Count >= 0x641 && two.Count >= one.Count, $"{one.Count}, {two.Count} texts");
        for (int i = 0; i < one.Count; i++) Check.That(two[i] == French(one[i]), $"text {i}: {two[i]}");
        Check.That(one.Campaigns.Zip(two.Campaigns).All(c => c.First.SequenceEqual(c.Second)), "campaigns");
        Check.That(one.Effects.Count == two.Effects.Count && Enumerable.Range(0, one.Effects.Count).All(i => one.Effects.Get(i).SequenceEqual(two.Effects.Get(i))), "effects");
        foreach (var (id, x, y) in new[] { (0x449, 60, 110), (0x400, 0, 0), (0x441, 128, 48) })
            Check.That(one.WidgetText(id, x, y) is { Length: > 3 } label && two.WidgetText(id, x, y) == label && one.WidgetText(id, x + 20, y + 5) == label, $"widget {id:x}");
        // every byte of any code page reaches the font unchanged
        byte[] all = [.. Enumerable.Range(1, 255).Select(i => (byte)i)];
        Check.That(Strings.Encode(Strings.Decode(all)).SequenceEqual(all), "code page");
    }

    public static void ObjectiveKindsInOtherLanguages(GameData d)
    {
        foreach (var (word, kind) in new[] { ("PRIMARY", 0), ("PRIMÄR", 0), ("PRINCIPAL", 0), ("SECONDARY", 1), ("SEKUNDÄR", 1), ("Secondaire", 1), ("SPECIAL", 2), ("SPEZIAL", 2), ("SPÉCIAL", 2), ("ESPECIAL", 2) })
            Check.That(Briefing.Parse(Strings.Encode($"[OBJECTIVE]\r\n{word}\r\n100\r\nText\r\n")).Objectives[0].Kind == (ObjectiveKind)kind, word);
    }

    public static void SmallOrBrokenInstallations(GameData d) => InTemp(root =>
    {
        foreach (string f in Files) Put(root, f, File.ReadAllBytes(d.PathOf(f)));
        byte[] exe = File.ReadAllBytes(d.PathOf(Exe)), ships = File.ReadAllBytes(d.PathOf(Files[3])), maps = File.ReadAllBytes(d.PathOf(Files[2]));

        var small = new GameData(root);
        Check.That(small.Media == null && small.Missing.Count == 13 && small.Missing[0] == "rs/Bolts/ds9media.blt", string.Join(", ", small.Missing));
        try { SoundTable.Decode(small, SoundTable.Find(SoundTable.FirstMusic, 0)!.Value); Check.That(false, "music from nowhere"); } catch (FileNotFoundException) { }
        Put(root, "rs/Bolts/ds9media.blt", "BOLT"u8.ToArray());
        Check.That(new GameData(root) is { Media: null } half && half.Missing[0].Contains("damaged"), "damaged music");

        // the exe: renamed, not there, packed, cut off, something else
        File.Move(Path.Combine(root, Exe), Path.Combine(root, "nocd.exe"));
        Put(root, "Setup.exe", new byte[4096]);
        Check.That(new GameData(root).Strings.Count == d.Strings.Count, "other name");
        Put(root, Exe, exe[..5000]);
        Check.That(new GameData(root).Strings.Count == d.Strings.Count, "another one fits");
        File.Delete(Path.Combine(root, "nocd.exe"));
        Expect("ds9dw.exe: The game's texts were not found");
        Put(root, Exe, new byte[4096]);
        Expect("ds9dw.exe: not a Windows program");
        File.Delete(Path.Combine(root, Exe));
        Expect("has no ds9dw.exe");
        // a version without the effect table, whose first program is 0x4c5ff0
        var other = exe.ToArray();
        BitConverter.TryWriteBytes(other.AsSpan(exe.AsSpan().IndexOf(MemoryMarshal.AsBytes<int>([0x4c5ff0, 0x4c602c])) + 400), 0);
        Put(root, Exe, other);
        Expect("ds9dw.exe: The effect programs were not found");
        var packed = exe.ToArray();
        int pe = BitConverter.ToInt32(exe, 0x3c), sections = pe + 24 + BitConverter.ToUInt16(exe, pe + 20);
        new Random(1).NextBytes(packed.AsSpan(0x1000));
        "stxt774\0"u8.CopyTo(packed.AsSpan(sections + 3 * 40));
        Put(root, Exe, packed);
        Expect("copy-protected or packed");
        for (int seed = 0; seed < 20; seed++)      // whatever is in the header, there is a message and no other exception
        {
            var bad = exe.ToArray();
            new Random(seed).NextBytes(bad.AsSpan(seed < 10 ? 0x3c : pe + 4, 200));
            Error(() => new Strings(bad));
        }
        Put(root, Exe, exe);

        // the data: demo, cut off, older
        var demo = maps.ToArray();
        int layouts = BitConverter.ToInt32(demo, 16 + 2 * 16 + 8);
        for (int i = 5; i < 41; i++) BitConverter.TryWriteBytes(demo.AsSpan(layouts + i * 16 + 4), 0);
        Put(root, Files[2], demo);
        Expect("36 of 41 maps");
        Put(root, Files[2], maps[..(maps.Length / 2)]);
        Expect("ds9dat.blt is damaged");
        Put(root, Files[2], maps);
        Put(root, Files[3], ships[..50000]);
        Expect("shipcapt.mis is damaged");
        ships[4] = 12;
        Put(root, Files[3], ships);
        Expect("version 12");

        void Expect(string part) { string e = Error(() => new GameData(root)); Check.That(e.Contains(part), $"expected \"{part}\": \"{e}\""); }
    });
}
