using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DW.Formats;

/// <summary>Entry types seen in the retail archives.</summary>
public enum ResType : byte
{
    Empty = 0, Text = 0x0a, Bink = 0x0b, Palette = 0x0f, Picture = 0x13, Layout2D = 0x17,
    Pcm = 0x1a, Model = 0x1b, Material = 0x1c, Pod = 0x1d, PodName = 0x1e, TextFile = 0x21,
}

/// <summary>BOLT archive (*.blt). Resource id = group &lt;&lt; 24 | entry &lt;&lt; 16. Read is thread-safe.</summary>
public sealed class Bolt
{
    public readonly record struct Entry(byte Mode, ResType Type, int Size, int Offset, uint Tag);

    readonly byte[] _data;
    public IReadOnlyList<Entry[]> Groups { get; }

    /// <exception cref="InvalidDataException">not such an archive, or cut off</exception>
    public static Bolt Open(string path)
    {
        try { return new Bolt(File.ReadAllBytes(path)); }
        catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException) { throw new InvalidDataException($"{path} is damaged or incomplete", e); }
    }

    public Bolt(byte[] data)
    {
        _data = data;
        if (data.Length < 16 || data[0] != 'B' || data[1] != 'O' || data[2] != 'L' || data[3] != 'T')
            throw new InvalidDataException("not a BOLT archive");
        var groups = new Entry[data[11] == 0 ? 256 : data[11]][];
        for (int g = 0; g < groups.Length; g++)
        {
            int p = 16 + g * 16, count = data[p + 3] == 0 ? 256 : data[p + 3], table = I32(p + 8);
            var entries = groups[g] = new Entry[count];
            for (int i = 0; i < count; i++)
            {
                int q = table + i * 16;
                entries[i] = new Entry(data[q], (ResType)data[q + 3], I32(q + 4), I32(q + 8), (uint)I32(q + 12));
                if (entries[i].Offset > data.Length) throw new InvalidDataException("cut off");
            }
        }
        Groups = groups;
    }

    public bool Has(int group, int entry) => group < Groups.Count && entry < Groups[group].Length && Groups[group][entry].Size > 0;

    int I32(int p) => BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(p));

    public byte[] Read(uint id) => Read((int)(id >> 24), (int)(id >> 16 & 0xff));

    public byte[] Read(int group, int entry)
    {
        var e = Groups[group][entry];
        if (e.Size == 0 || e.Offset == 0) return [];
        if ((e.Mode & 8) != 0) return _data.AsSpan(e.Offset, e.Size).ToArray();
        return Decompress(e.Offset, e.Size);
    }

    // LZ variant of ds9dw.exe 0x49e340
    byte[] Decompress(int pos, int size)
    {
        var o = new byte[size];
        int d = 0, lenx = 0, offx = 0, cnt = 0;
        while (d < size)
        {
            int c = _data[pos++];
            if (c < 0x80)
            {
                int s = d - ((offx << 4) + (c & 15)) - 1;
                for (int n = cnt + (c >> 4) + lenx * 8 + 2; n > 0 && d < size; n--) o[d++] = o[s++];
                offx = cnt = lenx = 0;
            }
            else if (c < 0x90)
            {
                int n = (lenx << 4) + (c & 15) + 1;
                Array.Copy(_data, pos, o, d, Math.Min(n, size - d));
                d += n; pos += n; lenx = cnt = 0;
            }
            else if (c < 0xa0) { offx = c >> 2 & 3; lenx = c & 3; cnt++; }
            else if (c < 0xc0) { lenx = (lenx << 5) + (c & 31); cnt++; }
            else { offx = (offx << 6) + (c & 63); cnt++; }
        }
        return o;
    }
}
