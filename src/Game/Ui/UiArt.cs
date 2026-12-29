using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>A picture of the interface. X/Y are the picture's own offsets, added when it is drawn.</summary>
public sealed class UiPic
{
    public required Texture2D Texture;
    public required byte[] Rgba;
    public required int X, Y, W, H;
    public bool Opaque(int x, int y) => x >= 0 && y >= 0 && x < W && y < H && Rgba[(y * W + x) * 4 + 3] != 0;
}

/// <summary>Interface pictures by the engine's 16-bit ids (group &lt;&lt; 8 | entry of ds9blt).</summary>
public static class UiArt
{
    static readonly Dictionary<(uint, uint), UiPic> Cache = [];

    /// <summary>The Dominion's screens and panels use groups 192..208 instead of 175..191 (flag 0x71386c, set by the campaign or the player's side).</summary>
    public static bool Dominion;

    static uint Id(int id) => (uint)(Dominion && id >= 0xaf00 ? id + 0x1100 : id) << 16;

    /// <summary>False for the empty entries of the ship pictures.</summary>
    public static bool Has(int id) => Main.Data.Art.Groups[id >> 8] is var g && (id & 0xff) < g.Length && g[id & 0xff].Type is ResType.Material or ResType.Picture;

    /// <param name="palette">id of the palette; by default the one before the picture in its group</param>
    public static UiPic Get(int id, int palette = -1)
    {
        uint pic = Id(id), pal = palette < 0 ? 0 : Id(palette);
        if (Cache.TryGetValue((pic, pal), out var p)) return p;
        return Cache[(pic, pal)] = Load(pic, pal);
    }

    /// <summary>Picture from another archive (briefing maps in ds9dat).</summary>
    public static UiPic From(Bolt archive, int group, int entry)
    {
        int pal = System.Array.FindLastIndex(archive.Groups[group], entry, e => e.Type == ResType.Palette);
        return Make(Picture.Parse(archive.Read(group, entry)), pal < 0 ? null : archive.Read(group, pal), false, false);
    }

    static UiPic Load(uint id, uint palette)
    {
        var art = Main.Data.Art;
        var group = art.Groups[(int)(id >> 24)];
        int entry = (int)(id >> 16 & 0xff);
        if (group[entry].Type == ResType.Material)
        {
            var m = MaterialDef.Parse(art.Read(id));
            return Load(m.PictureId, m.PaletteId);
        }
        if (palette == 0)
        {
            int p = System.Array.FindLastIndex(group, entry, e => e.Type == ResType.Palette);
            if (p < 0) p = System.Array.FindIndex(group, e => e.Type == ResType.Palette);
            palette = (id & 0xff000000) | (uint)p << 16;
        }
        var pic = Picture.Parse(art.Read(id));
        // 0x40 / 0x80: no pixels, a mirrored copy of the picture whose id follows the header fields (0x40f630)
        bool flipX = (pic.Flags & 0x40) != 0, flipY = (pic.Flags & 0x80) != 0;
        if (flipX || flipY) pic = Picture.Parse(art.Read(System.BitConverter.ToUInt32(pic.Data, 18) & 0xffff0000));
        return Make(pic, pic.Bpp == 8 ? art.Read(palette) : null, flipX, flipY);
    }

    static UiPic Make(Picture pic, byte[]? palette, bool flipX, bool flipY)
    {
        var rgba = pic.ToRgba(palette == null ? null : Picture.ParsePalette(palette), (pic.Flags & 2) != 0);
        var img = Image.CreateFromData(pic.Width, pic.Height, false, Image.Format.Rgba8, rgba);
        if (flipX) img.FlipX();
        if (flipY) img.FlipY();
        return new UiPic { Texture = ImageTexture.CreateFromImage(img), Rgba = img.GetData(), X = pic.X, Y = pic.Y, W = pic.Width, H = pic.Height };
    }
}
