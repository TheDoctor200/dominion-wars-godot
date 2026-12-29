using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using DW.Formats;

static class ModelTests
{
    static IEnumerable<(int Handle, Model Model)> All(GameData data)
    {
        for (int g = 0; g < data.Art.Groups.Count; g++)
            for (int i = 0; i < data.Art.Groups[g].Length; i++)
                if (data.Art.Groups[g][i].Type == ResType.Model) yield return (g << 8 | i, Model.Parse(data.Art.Read(g, i)));
    }

    /// <summary>Glows and lights are separate models around the ship's own zero: the placement of a level of detail must not move the hull away from them (Galaxy: 62 m).</summary>
    public static void LevelsOfDetailDontMoveTheHull(GameData data)
    {
        int moved = 0;
        foreach (var (h, m) in All(data).Where(x => x.Model.HasLods))
            foreach (var root in m.Roots)
            {
                if (root.Local.Translation.Length() > 1) moved++;
                Check.That(root.Children.All(c => c.World == c.Local), $"{h:x} {root.Name}");
            }
        Check.That(moved > 0, "no model tells the difference");
    }

    public static void AllModelsParse(GameData data)
    {
        int count = 0, outward = 0, solids = 0;
        foreach (var (h, m) in All(data))
        {
            count++;
            foreach (var n in m.Roots.SelectMany(r => r.SelfAndDescendants()))
            {
                Check.That(MathF.Abs(n.World.GetDeterminant()) > 1e-9f, $"{h:x} {n.Name}: flat transform");
                foreach (var s in n.Surfaces)
                {
                    Check.That(s.Material >= 0 && s.Material < m.Materials.Length, $"{h:x} {n.Name}: material {s.Material}");
                    Check.That(s.Indices.Length % 3 == 0 && s.Indices.All(i => i < n.Positions.Length), $"{h:x} {n.Name}: index range");
                    if (n.Unlit) continue;
                    // visible faces are counter-clockwise on screen (D3DCULL_CW), so in this left-handed space the
                    // cross product points against the normals. Smoothed normals on flat low-poly parts blur it a little.
                    for (int i = 0; i < s.Indices.Length; i += 3)
                    {
                        var (a, b, c) = (n.Positions[s.Indices[i]], n.Positions[s.Indices[i + 1]], n.Positions[s.Indices[i + 2]]);
                        float dot = Vector3.Dot(Vector3.Cross(b - a, c - a), n.Normals[s.Indices[i]] + n.Normals[s.Indices[i + 1]] + n.Normals[s.Indices[i + 2]]);
                        if (dot != 0) { solids++; if (dot > 0) outward++; }
                    }
                }
                foreach (var v in n.Normals) Check.That(v.Length() < 1.01f, $"{h:x} {n.Name}: normal {v}");
            }
        }
        Check.That(count == 866, $"{count} models");
        Check.That(outward < solids * 0.2f, $"winding: {outward} of {solids} against the rule");
    }

    public static void ShipsHaveLodsAndDamageStates(GameData data)
    {
        for (int type = 18; type < 64; type++)
        {
            int mesh = ModelCatalog.MeshOfShipType(type);
            var m = Model.Parse(data.Art.Read(ModelCatalog.Find(mesh)!.Value.Resource));
            Check.That(m.LodCount == 3 && m.StateCount == 4, $"mesh {mesh}: {m.LodCount} lods, {m.StateCount} states");
            for (int lod = 0; lod < 3; lod++)
                for (int state = 0; state < 4; state++)
                {
                    // names checked on the intact ship only: a few of the others are misnamed
                    string parts = string.Join(' ', m.Parts(lod, state).Select(n => n.Name.ToLowerInvariant()));
                    Check.That(m.Parts(lod, state).Length == 4 && (lod + state > 0 || Regex.IsMatch(parts, @"^\S*h\S*2\S* .*h\S*1.* .*e\S*1.* .*e\S*2")), $"mesh {mesh} lod {lod} state {state}: {parts}");
                }
        }
    }

    /// <summary>Every texture of every model (ships with damage states, wreck pieces, planets, sky) and effect is there and can be decoded.</summary>
    public static void TexturesResolve(GameData data)
    {
        var index = new MaterialIndex(data.Art);
        var missing = new SortedSet<string>();
        var used = new HashSet<MaterialDef>();
        foreach (var (h, model) in All(data))
            foreach (string t in model.Materials.Select(m => m.Texture).OfType<string>())
            {
                var m = index.Find(t, h >> 8);
                if (m != null) used.Add(m.Value);
                if (m?.Name.Trim().ToLowerInvariant() != t) missing.Add($"{h:x} {t}");
            }
        // one texture of the duplicate Galaxy (mesh 600) was never shipped, the original draws it plain white
        Check.That(missing.SequenceEqual(["251e vts0_galaxyclassa_l1"]), "missing: " + string.Join(", ", missing));

        // groups 0x8b..0xa0: effects. Interface groups follow, some of their entries are mirrored copies (UiArt)
        for (int id = 0; id < data.Strings.Effects.Count; id++)
            foreach (int h in data.Strings.Effects.Frames(id)) Check.That(TypeOf(data, h) == ResType.Material, $"program {id}: {h:x} is no material");
        for (int g = 0x8b; g <= 0xa0; g++)
            for (int i = 0; i < data.Art.Groups[g].Length; i++)
                if (data.Art.Groups[g][i].Type == ResType.Material) used.Add(MaterialDef.Parse(data.Art.Read(g, i)));

        var broken = new List<string>();
        foreach (var m in used)
            try
            {
                if (TypeOf(data, (int)(m.PictureId >> 16)) != ResType.Picture || m.Decode(data.Art) is var d && d.Picture.Bpp == 8 && TypeOf(data, (int)(m.PaletteId >> 16)) != ResType.Palette) broken.Add(m.Name);
            }
            catch (Exception e) { broken.Add($"{m.Name}: {e.Message}"); }
        Check.That(broken.Count == 0, "not readable: " + string.Join(", ", broken));

        // the same picture under the same name in several groups: solid asteroids, but with holes in the unused copy
        Check.That((index.Find("ct_astroide", 0x65)!.Value.Flags & 1) == 0 && (index.Find("ct_astroide", 0x62)!.Value.Flags & 1) == 1, "a model takes the material of its own group");
        Check.That(index.Find("vt_whiteglow", 0x20) != null, "glows are shared between the groups");
    }

    public static void CatalogCoversLayouts(GameData data)
    {
        foreach (int id in ModelCatalog.MeshIds) Check.That(TypeOf(data, ModelCatalog.Find(id)!.Value.Handle) == ResType.Model, $"mesh {id}");
        foreach (int id in ModelCatalog.MeshIds)
            foreach (int h in ModelCatalog.Overlays(id).Glows.Concat(ModelCatalog.Overlays(id).Lights)) Check.That(TypeOf(data, h) == ResType.Model, $"overlay {h:x}");
        for (int i = 0; i < data.Missions.Groups[2].Length; i++)
        {
            if (data.Missions.Groups[2][i].Type != ResType.TextFile) continue;
            string text = Encoding.Latin1.GetString(data.Missions.Read(2, i));
            foreach (Match o in Regex.Matches(text, @"(\d+)\s*! Object Class.*?(\d+)\s*! Object Type.*?(\d+)\s*! Object Mesh ID", RegexOptions.Singleline))
            {
                int cls = int.Parse(o.Groups[1].Value), type = int.Parse(o.Groups[2].Value), mesh = int.Parse(o.Groups[3].Value);
                if (cls == 2) Check.That(ModelCatalog.MeshOfShipType(type) == mesh, $"layout {i}: ship type {type} mesh {mesh}");
                if (cls == 1 && mesh != 1) Check.That(ModelCatalog.Find(mesh) != null, $"layout {i}: planet mesh {mesh}");
            }
        }
    }

    public static void WreckTablesAgreeWithExe(GameData data)
    {
        byte[] exe = System.IO.File.ReadAllBytes(data.PathOf("ds9dw.exe"));
        int I(int va) => BitConverter.ToInt32(exe, va - 0x400000);
        float F(int va) => BitConverter.ToSingle(exe, va - 0x400000);
        for (int type = 18; type < 64; type++)
            for (int section = 0; section < 4; section++)
            {
                int mesh = ModelCatalog.MeshOfShipType(type), list = I(0x4d088c + type * 4) + 0x18 + section * 0x54;
                var pieces = Enumerable.Range(0, 21).Select(i => I(list + i * 4)).TakeWhile(i => i >= 0);
                Check.That(ModelCatalog.Debris(mesh, section).Where(i => i != 457).SequenceEqual(pieces), $"type {type} section {section}: pieces");
                if (section < 2) continue;
                int points = I(0x4e8e40 + (type - 18) * 16 + section * 4);
                var fires = Enumerable.Range(0, 9).Select(i => I(points + i * 4)).TakeWhile(p => p != 0).Select(p => new Vector3(F(p), F(p + 4), F(p + 8)));
                Check.That(ModelCatalog.Fires(mesh, section).SequenceEqual(fires), $"type {type} section {section}: fires");
            }
    }

    /// <summary>A shot from ahead at the hull meets the surface on its way, not beside it and not behind the ship.</summary>
    public static void ShotsMeetTheHull(GameData data)
    {
        int met = 0;
        foreach (var c in new ShipData(data).Classes)
        {
            if (c.Shape is not { } shape) continue;
            System.Numerics.Vector3 to = shape.Center(1), from = to + new System.Numerics.Vector3(0, 300, 5000);
            if (shape.Surface(from, to, _ => true) is not { } p) continue;
            met++;
            float all = System.Numerics.Vector3.Distance(from, to), way = System.Numerics.Vector3.Distance(from, p), rest = System.Numerics.Vector3.Dot(p - from, to - from) / all;
            Check.That(way - rest < 1 && way < all + c.Radius * 2, $"{c.Name}: {p}");
            Check.That(shape.Surface(from, from + new System.Numerics.Vector3(0, 0, 1000), _ => true) == null, $"{c.Name}: hit from behind");
        }
        Check.That(met > 30, $"{met} ships hit");
    }

    static ResType TypeOf(GameData data, int handle) => data.Art.Groups[handle >> 8][handle & 0xff].Type;
}
