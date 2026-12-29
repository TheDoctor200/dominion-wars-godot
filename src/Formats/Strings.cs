using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DW.Formats;

/// <summary>Texts, mission tables and effect programs compiled into the player's own ds9dw.exe (any language / version).
/// Everything is located by its structure, not by address or wording: string table 0x4d1098 and getter 0x42c4a0 in 1.03g.</summary>
public sealed class Strings
{
    /// <summary>One campaign mission: its layout ("F1Mis.lay", entry in ds9dat group 2) and its briefing (text entry in ds9dat group 4).</summary>
    public readonly record struct Mission(string Layout, int LayoutEntry, uint Briefing);

    static readonly Encoding Ansi = CodePages();

    readonly byte[] _exe;
    readonly List<(uint Va, int Size, int Offset)> _sections = [];
    readonly int _table;
    /// <summary>0x641 in 1.03g.</summary>
    public int Count { get; }

    /// <summary>[0] Federation, [1] Dominion.</summary>
    public IReadOnlyList<Mission[]> Campaigns { get; }

    public EffectScripts Effects { get; }

    static Encoding CodePages()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    /// <summary>Decodes text of the game (cp1252).</summary>
    public static string Decode(ReadOnlySpan<byte> bytes) => Ansi.GetString(bytes);
    public static byte[] Encode(string text) => Ansi.GetBytes(text);

    /// <exception cref="InvalidDataException">not the game or not readable; the message is for the player</exception>
    public Strings(byte[] exe)
    {
        _exe = exe;
        int pe = exe.Length > 0x40 ? I32(0x3c) : -1;
        if (pe < 0 || pe > exe.Length - 0x100 || I32(pe) != 0x4550) throw new InvalidDataException("not a Windows program");
        uint imageBase = (uint)I32(pe + 52);
        bool packed = false;
        for (int i = 0, s = pe + 24 + U16(pe + 20); i < U16(pe + 6) && s + 40 <= exe.Length; i++, s += 40)
        {
            int offset = I32(s + 20);
            if (offset >= 0 && offset < exe.Length) _sections.Add((imageBase + (uint)I32(s + 12), Math.Min(I32(s + 16), exe.Length - offset), offset));
            // SafeDisc, SecuROM, UPX, ASPack
            packed |= Encoding.Latin1.GetString(exe, s, 8) is var name && (name.StartsWith("stxt") || name.StartsWith(".cms") || name.StartsWith("UPX") || name.StartsWith(".aspack"));
        }

        (_table, Count) = FindTable();
        if (Count < 1000)
            throw new InvalidDataException((packed ? "The game's texts can't be read because this program is copy-protected or packed."
                : "The game's texts were not found in this program. It is copy-protected, packed or not the game.") +
                " A version of the program without that can lie in the same folder under any name.");
        Campaigns = FindCampaigns();
        Effects = FindEffects();
    }

    int I32(int p) => BinaryPrimitives.ReadInt32LittleEndian(_exe.AsSpan(p));
    int U16(int p) => BinaryPrimitives.ReadUInt16LittleEndian(_exe.AsSpan(p));

    int Offset(uint va)
    {
        foreach (var (start, size, off) in _sections)
            if (va >= start && va - start < size) return (int)(va - start) + off;
        return -1;
    }

    uint Va(int offset)
    {
        foreach (var (start, size, off) in _sections)
            if (offset >= off && offset - off < size) return start + (uint)(offset - off);
        return 0;
    }

    ReadOnlySpan<byte> Bytes(int offset) => _exe.AsSpan(offset, Math.Min(4096, _exe.Length - offset)) is var rest && rest.IndexOf((byte)0) is >= 0 and var n ? rest[..n] : default;
    string? CString(uint va) => Offset(va) is >= 0 and var p ? Decode(Bytes(p)) : null;
    bool IsText(uint va) => Offset(va) is >= 0 and var p && Bytes(p).IndexOfAnyInRange((byte)1, (byte)8) < 0 && Bytes(p).IndexOfAnyInRange((byte)14, (byte)31) < 0;

    /// <summary>File offsets of every aligned pointer to the given zero-terminated text.</summary>
    IEnumerable<int> PointersTo(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text + "\0");
        for (int p = 0; ; p++)
        {
            int n = _exe.AsSpan(p).IndexOf(bytes);
            if (n < 0) yield break;
            p += n;
            int va = (int)Va(p);
            if (va != 0)
                for (int q = 0; q + 4 <= _exe.Length; q += 4)
                    if (I32(q) == va) yield return q;
        }
    }

    /// <summary>The table is by far the longest row of pointers to texts (1603, the next one has 44).</summary>
    (int Start, int Count) FindTable()
    {
        var best = (Start: 0, Count: 0);
        for (int p = 0, n = 0; p + 4 <= _exe.Length; p += 4)
        {
            n = IsText((uint)I32(p)) ? n + 1 : 0;
            if (n > best.Count) best = (p - 4 * (n - 1), n);
        }
        return best;
    }

    Mission[][] FindCampaigns()
    {
        // 0x4c8424: per campaign 65 layout name pointers; 0x4c9870: per campaign a count and 64 pairs (layout 0x2xx, briefing 0x4xx)
        foreach (int names in PointersTo("F1Mis.lay"))
            for (int p = 0; p + 0x408 < _exe.Length; p += 4)
            {
                if (!IsCampaign(p) || !IsCampaign(p + 0x204)) continue;
                var r = new Mission[2][];
                for (int c = 0; c < 2; c++)
                {
                    r[c] = new Mission[I32(p + c * 0x204)];
                    for (int m = 0; m < r[c].Length; m++)
                        r[c][m] = new(CString((uint)I32(names + c * 0x104 + m * 4)) ?? "", I32(p + c * 0x204 + 4 + m * 8) & 0xff, (uint)I32(p + c * 0x204 + 8 + m * 8));
                }
                return r;
            }
        throw new InvalidDataException("The mission table was not found in this program.");

        bool IsCampaign(int p)
        {
            int n = I32(p);
            if (n is < 1 or > 64) return false;
            for (int m = 0; m < n; m++)
                if (I32(p + 4 + m * 8) >> 8 != 2 || I32(p + 8 + m * 8) >> 8 != 4) return false;
            return true;
        }
    }

    /// <summary>The longest row of pointers to effect programs (0x4bd560).</summary>
    EffectScripts FindEffects()
    {
        List<int[]> best = [], row = [];
        for (int p = 0; p + 4 <= _exe.Length; p += 4)
            if (Program(Offset((uint)I32(p))) is { } code) { row.Add(code); if (row.Count > best.Count) best = row; }
            else row = [];
        return best.Count >= 148 ? new(best) : throw new InvalidDataException("The effect programs were not found in this program. It is not a version of the game this port can read.");

        // up to the instruction after which nothing can come: end, jump, keep the last picture, end of an endless loop
        int[]? Program(int start)
        {
            bool endless = false;
            for (int p = start; p >= 0 && p + 28 <= _exe.Length && p - start < 4096;)
            {
                int op = I32(p), n = EffectScripts.Operands(op);
                if (n < 0 || op is -2 or -3 or -4 && I32(p + 4) is < 0x8000 or > 0xffff) return null;
                if (op is -5 or -21) endless = op == -5 && I32(p + 4) < 0;
                p += 4 + 4 * n;
                if (op is not (-7 or -8 or -20) && !(op == -6 && endless)) continue;
                var code = new int[(p - start) / 4];
                for (int i = 0; i < code.Length; i++) code[i] = I32(start + 4 * i);
                return code;
            }
            return null;
        }
    }

    /// <summary>Text by the engine's string id.</summary>
    public string this[int id] => id >= 0 && id < Count ? CString((uint)I32(_table + id * 4)) ?? "" : "";

    /// <summary>Label of a statically initialised widget (record of 0x90 bytes: id, flags, x, y, ... text pointer at +0x58).
    /// Used for the labels that are not in the string table. A translation may have moved it: then the first one with that id.</summary>
    public string WidgetText(int id, int x, int y)
    {
        string? moved = null;
        for (int p = 0; p + 0x90 <= _exe.Length; p += 4)
            if (I32(p) == id && U16(p + 8) < 800 && U16(p + 10) < 600 && (uint)I32(p + 0x58) is var va && IsText(va) && CString(va) is { Length: > 0 } s)
                if (U16(p + 8) == x && U16(p + 10) == y) return s;
                else moved ??= s;
        return moved ?? "";
    }
}
