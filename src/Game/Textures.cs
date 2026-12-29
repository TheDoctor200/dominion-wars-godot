using System.Collections.Generic;
using DW.Formats;
using Godot;

namespace DW.Game;

/// <summary>Cached Godot textures of materials.</summary>
public static class Textures
{
    static readonly Dictionary<(uint Picture, uint Palette, bool Flag, bool Mipmaps), (ImageTexture Texture, bool Keyed)> Cache = [];

    static (uint, uint, bool, bool) Key(MaterialDef m, bool mipmaps) => (m.PictureId, m.PaletteId, (m.Flags & 1) != 0, mipmaps);

    /// <returns>Keyed: parts of the picture are transparent</returns>
    public static (ImageTexture Texture, bool Keyed) Get(MaterialDef m, bool mipmaps = true) =>
        Cache.TryGetValue(Key(m, mipmaps), out var t) ? t : Add(m, m.Decode(Main.Data.Art), mipmaps);

    public static bool Has(MaterialDef m) => Cache.ContainsKey(Key(m, true));

    /// <summary>For <see cref="Preload"/>, which decodes on other threads.</summary>
    public static (ImageTexture Texture, bool Keyed) Add(MaterialDef m, (Picture Picture, byte[] Rgba, bool Keyed) from, bool mipmaps = true)
    {
        var img = Image.CreateFromData(from.Picture.Width, from.Picture.Height, false, Image.Format.Rgba8, from.Rgba);
        // the transparent colour (mostly black) would come back at the edges when the picture is filtered or made smaller
        if (from.Keyed) img.FixAlphaEdges();
        if (mipmaps) img.GenerateMipmaps();
        var t = ImageTexture.CreateFromImage(img);
        Sources[t] = m;
        return Cache[Key(m, mipmaps)] = (t, from.Keyed);
    }

    static readonly Dictionary<Texture2D, MaterialDef> Sources = [];
    static readonly Dictionary<Texture2D, Image> Small = [];

    /// <summary>A small copy to read colours from, decoded again because reading a texture back stalls the graphics card.</summary>
    public static Image Pixels(Texture2D texture)
    {
        if (Small.TryGetValue(texture, out var img)) return img;
        var (pic, rgba, _) = Sources[texture].Decode(Main.Data.Art);
        img = Image.CreateFromData(pic.Width, pic.Height, false, Image.Format.Rgba8, rgba);
        img.Resize(System.Math.Min(pic.Width, 32), System.Math.Min(pic.Height, 32), Image.Interpolation.Trilinear);
        return Small[texture] = img;
    }
}
