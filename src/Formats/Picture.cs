using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DW.Formats;

/// <summary>Picture (0x13): 24-byte header, then 8-bit indices or RGB555/565 pixels.</summary>
public sealed class Picture
{
    public required int Width, Height, Bpp, X, Y;
    public required byte Flags;
    public required byte[] Data;      // whole resource; pixels start at 24

    public static Picture Parse(byte[] d) => new()
    {
        Flags = d[0], Bpp = d[5],
        X = BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(6)), Y = BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(8)),
        Width = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(10)), Height = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(12)),
        Data = d,
    };

    public bool HasPixels => Data.Length - 24 >= Width * Height * ((Bpp + 7) / 8);

    /// <param name="palette">256 * RGB; needed for 8-bit pictures.</param>
    /// <param name="keyed">palette index 0 (or 16-bit value 0) becomes transparent</param>
    public byte[] ToRgba(byte[]? palette, bool keyed)
    {
        if (!HasPixels) throw new InvalidDataException($"picture {Width}x{Height} flags {Flags:x} is not raw");
        if (Bpp == 8 && palette == null) throw new ArgumentNullException(nameof(palette));
        var o = new byte[Width * Height * 4];
        for (int i = 0; i < Width * Height; i++)
        {
            int v, q = i * 4;
            if (Bpp == 8)
            {
                v = Data[24 + i];
                o[q] = palette![v * 3]; o[q + 1] = palette[v * 3 + 1]; o[q + 2] = palette[v * 3 + 2];
            }
            else
            {
                v = Data[24 + i * 2] | Data[25 + i * 2] << 8;
                int r = v >> (Bpp == 15 ? 10 : 11) & 31, g = v >> 5 & (Bpp == 15 ? 31 : 63), b = v & 31;
                o[q] = (byte)(r * 255 / 31); o[q + 1] = (byte)(g * 255 / (Bpp == 15 ? 31 : 63)); o[q + 2] = (byte)(b * 255 / 31);
            }
            o[q + 3] = keyed && v == 0 ? (byte)0 : (byte)255;
        }
        return o;
    }

    /// <summary>Palette (0x0f): u32 first, u16 last, then RGB triples. Returns a full 768-byte table.</summary>
    public static byte[] ParsePalette(byte[] d)
    {
        var pal = new byte[768];
        int first = BinaryPrimitives.ReadInt32LittleEndian(d);
        d.AsSpan(6, Math.Min(d.Length - 6, 768 - first * 3)).CopyTo(pal.AsSpan(first * 3));
        return pal;
    }
}

/// <summary>Material (0x1c): u32 ?, u32 flags, u32 picture id, u32 palette id, u32 ?, u32 ?, name.</summary>
public readonly record struct MaterialDef(uint Flags, uint PictureId, uint PaletteId, string Name)
{
    public static MaterialDef Parse(byte[] d) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(4)), BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(8)),
        BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(12)), Encoding.Latin1.GetString(d, 24, d.Length - 24).TrimEnd('\0'));

    /// <summary>Its picture as RGBA. Palette index 0 is transparent if the material or the picture says so (0x4a9670).</summary>
    public (Picture Picture, byte[] Rgba, bool Keyed) Decode(Bolt art)
    {
        var pic = Picture.Parse(art.Read(PictureId));
        bool keyed = (Flags & 1) != 0 || (pic.Flags & 2) != 0;
        return (pic, pic.ToRgba(pic.Bpp == 8 ? Picture.ParsePalette(art.Read(PaletteId)) : null, keyed), keyed);
    }
}

/// <summary>Finds the materials of an archive by the texture names in the models.</summary>
public sealed class MaterialIndex
{
    readonly Dictionary<string, List<(int Group, MaterialDef Material)>> _byName = [];

    public MaterialIndex(Bolt art)
    {
        for (int g = 0; g < art.Groups.Count; g++)
            for (int i = 0; i < art.Groups[g].Length; i++)
                if (art.Groups[g][i].Type == ResType.Material)
                {
                    var m = MaterialDef.Parse(art.Read(g, i));
                    string name = m.Name.Trim().ToLowerInvariant();
                    if (!_byName.TryGetValue(name, out var all)) _byName[name] = all = [];
                    all.Add((g, m));
                }
    }

    /// <param name="group">of the model. The original takes the material loaded last (0x4aac90), which is the one of the model's own group; the same
    /// picture has a transparent colour in one group and none in another (asteroids, ion storm, Akira wreck)</param>
    public MaterialDef? Find(string name, int group)
    {
        // "vts0_galaxyclassa_l1" was never shipped, its full-size texture was
        if (!_byName.TryGetValue(name, out var all) && !_byName.TryGetValue(name.Replace("_l1", ""), out all)) return null;
        int own = all.FindIndex(m => m.Group == group);
        return all[Math.Max(own, 0)].Material;
    }
}
