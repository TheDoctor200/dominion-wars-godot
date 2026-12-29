using System;
using System.Linq;
using System.Numerics;

namespace DW.Formats;

/// <summary>What shots can hit on a ship: the box around its model, one box per section, and the coarsest mesh, which decides between
/// sections whose boxes overlap. All arguments and results are ship-local. Sections: command, hull, left engine, right engine.</summary>
public sealed class HitShape
{
    readonly Matrix4x4 place, inverse;       // placement of the first part; the boxes are stored without it (0x4ac240, 0x482970)
    readonly Vector3 min, max;
    readonly Model.Node[] boxes, meshes;

    HitShape(Model m)
    {
        (min, max) = (m.BoundsMin, m.BoundsMax);
        place = m.Roots[0].Children[0].Local;
        Matrix4x4.Invert(place, out inverse);
        boxes = Sections(0);
        meshes = Sections(2);

        // 0x4759c0: the hull is the parent of the other three parts
        Model.Node[] Sections(int lod) => m.Roots[lod].Children[0] is var hull ? [hull.Children[0], hull, hull.Children[2], hull.Children[1]] : [];
    }

    /// <summary>Null for ship types without a model of three levels of detail.</summary>
    public static HitShape? Load(GameData data, int shipType) =>
        ModelCatalog.Find(ModelCatalog.MeshOfShipType(shipType)) is { } e && Model.Parse(data.Art.Read(e.Resource)) is { HasLods: true, LodCount: 3 } m ? new HitShape(m) : null;

    /// <summary>0x482840.</summary>
    public Vector3 Center(int section) => Vector3.Transform((boxes[section].BoundsMin + boxes[section].BoundsMax) / 2, place);

    /// <summary>A point on the middle line of the box's top or bottom, 0x40b720.</summary>
    public Vector3 Edge(bool top, float along) => Vector3.Transform(new Vector3(0, top ? max.Y : min.Y, min.Z + (max.Z - min.Z) * along), place);

    public bool Crosses(Vector3 a, Vector3 b) => Crosses(Vector3.Transform(a, inverse), Vector3.Transform(b, inverse), min, max);

    public bool Crosses(Vector3 a, Vector3 b, int section) =>
        Crosses(Vector3.Transform(a, inverse), Vector3.Transform(b, inverse), boxes[section].BoundsMin, boxes[section].BoundsMax);

    /// <summary>Distance along the ray a -> b to the section's mesh in model units, infinite when it passes by. Only front faces count
    /// (0x407300, 0x4534f0).</summary>
    public float Trace(Vector3 a, Vector3 b, int section)
    {
        a = Vector3.Transform(a, inverse);
        var dir = Vector3.Normalize(Vector3.Transform(b, inverse) - a);
        var n = meshes[section];
        foreach (var s in n.Surfaces)
            for (int i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                Vector3 p = n.Positions[s.Indices[i]], e1 = n.Positions[s.Indices[i + 2]] - p, e2 = n.Positions[s.Indices[i + 1]] - p;
                var h = Vector3.Cross(dir, e2);
                float det = Vector3.Dot(h, e1);
                if (det <= 0.0001f) continue;
                float u = Vector3.Dot(a - p, h);
                if (u < 0 || u > det) continue;
                var q = Vector3.Cross(a - p, e1);
                float v = Vector3.Dot(q, dir);
                if (v < 0 || u + v > det) continue;
                if (Vector3.Dot(q, e2) / det is >= 0 and var t) return t;
            }
        return float.PositiveInfinity;
    }

    /// <summary>Where the ray a -> b enters the ship's surface; null when it passes by. Only for the picture.</summary>
    public Vector3? Surface(Vector3 a, Vector3 b, Predicate<int> there)
    {
        float t = float.PositiveInfinity;
        for (int i = 0; i < 4; i++) if (there(i)) t = MathF.Min(t, Trace(a, b, i));
        Vector3 from = Vector3.Transform(a, inverse), to = Vector3.Transform(b, inverse);
        return float.IsInfinity(t) ? null : Vector3.Transform(from + Vector3.Normalize(to - from) * t, place);
    }

    /// <summary>Where the ray a -> b enters the shield's ellipsoid; null when it passes by or begins inside. Only for the picture.</summary>
    public static Vector3? Shell(Vector3 a, Vector3 b, Vector3 middle, Vector3 size)
    {
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0) return null;
        Vector3 p = (a - middle) / size, d = Vector3.Normalize((b - a) / size);
        float along = Vector3.Dot(p, d), root = along * along - p.LengthSquared() + 1;
        return root <= 0 || p.LengthSquared() <= 1 || along >= 0 ? null : middle + (p + d * (-along - MathF.Sqrt(root))) * size;
    }

    /// <summary>Segment against box, 0x40cc40.</summary>
    static bool Crosses(Vector3 a, Vector3 b, Vector3 min, Vector3 max)
    {
        Vector3 half = (max - min) / 2, d = (b - a) / 2, c = (min + max) / 2 - (a + b) / 2, e = Vector3.Abs(d);
        var far = Vector3.Abs(c);
        if (far.X > half.X + e.X || far.Y > half.Y + e.Y || far.Z > half.Z + e.Z) return false;
        var k = Vector3.Abs(Vector3.Cross(c, d));
        return k.X <= half.Y * e.Z + half.Z * e.Y && k.Y <= half.X * e.Z + half.Z * e.X && k.Z <= half.X * e.Y + half.Y * e.X;
    }
}
