using System.Threading.Tasks;
using DW.Formats;

static class ArchiveTests
{
    public static void EveryEntryReads(GameData d)
    {
        foreach (var b in new[] { d.Art, d.Missions })
            Parallel.For(0, b.Groups.Count, g =>
            {
                for (int i = 0; i < b.Groups[g].Length; i++)
                    Check.That(b.Read(g, i).Length == b.Groups[g][i].Size || b.Groups[g][i].Offset == 0, $"{g}/{i} size");
            });
    }

    public static void EveryMaterialDecodes(GameData d) => Parallel.For(0, d.Art.Groups.Count, g =>
    {
        for (int i = 0; i < d.Art.Groups[g].Length; i++)
        {
            if (d.Art.Groups[g][i].Type != ResType.Material) continue;
            var m = MaterialDef.Parse(d.Art.Read(g, i));
            if (m.PictureId == 0) continue;
            var pic = Picture.Parse(d.Art.Read(m.PictureId));
            if (!pic.HasPixels) continue; // header-only placeholders (flags 0xb3, 0x73)
            var pal = pic.Bpp == 8 ? Picture.ParsePalette(d.Art.Read(m.PaletteId)) : null;
            Check.That(pic.ToRgba(pal, false).Length == pic.Width * pic.Height * 4, $"{g}/{i} {m.Name}");
        }
    });
}
