using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DW.Formats;

/// <summary>Bitmap font (type 0x16, loader 0x4a23c0): count, 12-byte glyph records, five words, 8-bit coverage 0..8.</summary>
public sealed class GameFont
{
    /// <param name="Data">offset of the glyph's Width * Height coverage bytes in <see cref="Pixels"/></param>
    public readonly record struct Glyph(short X, short Y, ushort Width, ushort Height, int Data);

    public required IReadOnlyList<Glyph> Glyphs { get; init; }
    public required int First { get; init; }
    public required int YOffset { get; init; }
    public required int Spacing { get; init; }
    public required int Height { get; init; }
    /// <summary>Distance of wrapped lines when the caller doesn't give one (glyph height + the font's extra).</summary>
    public required int LineHeight { get; init; }
    public required byte[] Pixels { get; init; }

    public static GameFont Parse(byte[] d)
    {
        int n = BinaryPrimitives.ReadUInt16LittleEndian(d), tail = 2 + n * 12, height = 0;
        var glyphs = new Glyph[n];
        for (int i = 0; i < n; i++)
        {
            var r = d.AsSpan(2 + i * 12);
            var g = glyphs[i] = new(BinaryPrimitives.ReadInt16LittleEndian(r), BinaryPrimitives.ReadInt16LittleEndian(r[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(r[4..]), BinaryPrimitives.ReadUInt16LittleEndian(r[6..]), BinaryPrimitives.ReadInt32LittleEndian(r[8..]));
            if (g.Data + g.Width * g.Height > d.Length) throw new InvalidDataException("font glyph outside its data");
            height = Math.Max(height, g.Y + g.Height);
        }
        return new GameFont
        {
            Glyphs = glyphs, First = d[tail + 3], YOffset = (sbyte)d[tail + 5], Spacing = (sbyte)d[tail + 7],
            Height = height, LineHeight = height + (sbyte)d[tail + 9], Pixels = d,
        };
    }

    /// <summary>Glyph index of a cp1252 character; the engine shows the first glyph for characters outside the font.</summary>
    public int Index(byte c)
    {
        // the big number font (222 glyphs instead of 224) lacks '/', so every digit would show the next one
        if (Glyphs.Count == 222 && c >= '/') c--;
        return c < First || c >= First + Glyphs.Count ? 0 : c - First;
    }

    int Advance(byte c) { var g = Glyphs[Index(c)]; return g.X + g.Width + Spacing; }

    /// <summary>0x4a2ba0</summary>
    public int Measure(ReadOnlySpan<byte> text)
    {
        if (text.IsEmpty) return 0;
        int w = -Spacing;
        foreach (byte c in text) w += Advance(c);
        return Math.Max(w, 0);
    }

    /// <summary>Glyphs of one line with their x offsets.</summary>
    public IEnumerable<(int Index, int X)> Layout(byte[] text)
    {
        int x = 0;
        foreach (byte c in text) { yield return (Index(c), x); x += Advance(c); }
    }

    /// <summary>Word wrap of 0x41e6e0: breaks at blanks, '\n' starts a new line.</summary>
    public List<byte[]> Wrap(byte[] text, int width)
    {
        var lines = new List<byte[]>();
        int start = 0;
        while (start < text.Length)
        {
            int end = -1, next = text.Length, p = start;
            while (true)
            {
                while (p < text.Length && text[p] is not ((byte)' ' or (byte)'\t' or (byte)'\n')) p++;
                // a word wider than the line stays whole (the engine would stop drawing there)
                if (end >= 0 && Measure(text.AsSpan(start, p - start)) > width) break;
                end = p; next = Math.Min(p + 1, text.Length);
                if (p >= text.Length || text[p] == '\n') break;
                p++;
            }
            lines.Add(text[start..end]);
            start = next;
        }
        return lines;
    }
}
