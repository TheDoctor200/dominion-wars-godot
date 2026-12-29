using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace DW.Formats;

/// <summary>3D model (0x1b): materials, meshes and a node tree. Coordinates are the original's: left-handed, X right,
/// Y up, Z forward, metres. See docs/MODELS.md.</summary>
public sealed class Model
{
    public readonly record struct Material(uint Flags, string? Texture, Vector4 Diffuse, Vector4 Ambient, Vector4 Specular, float Power)
    {
        /// <summary>drawn ONE/ONE without z-write (material flag 0x400)</summary>
        public bool Additive => (Flags & 0x400) != 0;
        public bool WrapU => (Flags & 0x10) != 0;
        public bool WrapV => (Flags & 0x20) != 0;
    }

    /// <summary>Triangles of one material; Indices point into the node's own vertices.</summary>
    public readonly record struct Surface(int Material, ushort[] Indices);

    public sealed class Node
    {
        public required string Name;
        public required uint Flags;
        public required Vector3 BoundsMin, BoundsMax;
        /// <summary>row-vector matrices as in Direct3D: v * Local * parent</summary>
        public Matrix4x4 Local, World;
        public Node? Parent;
        public readonly List<Node> Children = [];
        public Vector3[] Positions = [], Normals = [];   // Normals is empty on unlit nodes
        public uint[] Colors = [];                       // ARGB, only on unlit nodes
        public Vector2[] Uvs = [];
        public Surface[] Surfaces = [];

        public bool Hidden => (Flags & 2) != 0;
        /// <summary>vertices carry their own colour (FVF 0x1e2), no lighting</summary>
        public bool Unlit => (Flags & 4) != 0;
        public bool HasMesh => Surfaces.Length > 0;

        public IEnumerable<Node> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
    }

    public required string Name { get; init; }
    /// <summary>box as stored; too small for some models</summary>
    public required Vector3 BoundsMin { get; init; }
    public required Vector3 BoundsMax { get; init; }
    public required Material[] Materials { get; init; }
    public required Node[] Roots { get; init; }

    /// <summary>Ship/station layout: the roots are levels of detail, their children damage states 0..3, and a state holds
    /// the parts hull 2, hull 1, engine 1, engine 2 (0x4ac2f0, 0x4ac860).</summary>
    public bool HasLods => Roots.Length > 1 && !Roots[0].HasMesh && Roots[0].Children.Count > 0;
    public int LodCount => HasLods ? Roots.Length : 1;
    public int StateCount => HasLods ? Roots[0].Children.Count : 1;

    /// <summary>Nodes to draw for one level of detail and damage state, in part order for ships.</summary>
    public Node[] Parts(int lod = 0, int state = 0)
    {
        if (!HasLods) return Roots.SelectMany(r => r.SelfAndDescendants()).Where(n => n.HasMesh && !n.Hidden).ToArray();
        var states = Roots[Math.Min(lod, Roots.Length - 1)].Children;
        return states[Math.Min(state, states.Count - 1)].SelfAndDescendants().Where(n => n.HasMesh && !n.Hidden).ToArray();
    }

    public static Model Parse(byte[] file)
    {
        // u32 memory flags, then a memory image whose pointers are offsets from byte 4
        var d = file.AsSpan(4).ToArray();
        int I(int p) => BitConverter.ToInt32(d, p);
        float F(int p) => BitConverter.ToSingle(d, p);
        Vector3 V3(int p) => new(F(p), F(p + 4), F(p + 8));
        Vector4 V4(int p) => new(F(p), F(p + 4), F(p + 8), F(p + 12));
        string Str(int p)
        {
            if (p == 0) return "";
            int e = Array.IndexOf(d, (byte)0, p);
            return Encoding.Latin1.GetString(d, p, e - p);
        }
        if (I(0) != 0x16) throw new InvalidDataException($"model version {I(0):x}");

        var materials = new Material[I(0x18)];
        for (int i = 0, p = I(0x14); i < materials.Length; i++, p += 0xec)
        {
            // the artist's full path; the engine looks the bare name up among the materials (0x1c)
            string path = Str(I(p + 8));
            string name = path[(path.LastIndexOf('\\') + 1)..];
            if (name.LastIndexOf('.') is > 0 and var dot) name = name[..dot];
            materials[i] = new Material((uint)I(p), name == "" ? null : name.Trim().ToLowerInvariant(),
                V4(p + 0x2c), V4(p + 0x3c), V4(p + 0x4c), F(p + 0x6c));
        }

        int nodeTable = I(0x4c);
        var nodes = new Node[I(0x50)];
        Node? At(int ptr) => ptr == 0 ? null : nodes[(ptr - nodeTable) / 0xa8];
        for (int i = 0, p = nodeTable; i < nodes.Length; i++, p += 0xa8)
        {
            var n = nodes[i] = new Node
            {
                Name = Str(I(p + 28)), Flags = (uint)I(p + 24), BoundsMin = V3(p + 48), BoundsMax = V3(p + 60), Local = Matrix4x4.Identity,
            };
            if (I(p + 44) > 0)
            {
                // one key everywhere in the retail data: the node's placement. Quaternion w,x,y,z, position, scale (0x4adb80)
                int k = I(I(p + 40));
                n.Local = Matrix4x4.CreateScale(V3(k + 28))
                    * Matrix4x4.CreateFromQuaternion(new Quaternion(-F(k + 4), -F(k + 8), -F(k + 12), F(k)))
                    * Matrix4x4.CreateTranslation(V3(k + 16));
            }
            if (I(p + 36) > 0) ReadMesh(n, I(p + 32));
        }
        for (int i = 0, p = nodeTable; i < nodes.Length; i++, p += 0xa8)
        {
            nodes[i].Parent = At(I(p));
            for (int c = I(p + 12); c != 0; c = I(c + 8)) nodes[i].Children.Add(At(c)!);
        }
        var roots = new List<Node>();
        for (int r = nodes.Length > 0 ? I(0x54) : 0; r != 0; r = I(r + 8)) roots.Add(At(r)!);
        void Place(Node n, Matrix4x4 parent)
        {
            n.World = n.Local * parent;
            foreach (var c in n.Children) Place(c, n.World);
        }
        foreach (var r in roots) Place(r, Matrix4x4.Identity);

        var model = new Model
        {
            Name = Encoding.Latin1.GetString(d, 8, 12).Split('\0')[0], BoundsMin = V3(0x5c), BoundsMax = V3(0x68),
            Materials = materials, Roots = roots.ToArray(),
        };
        // a level of detail is drawn from its children on, its own placement is never used (0x4ac2f0); the Galaxy's is 62 m off
        if (model.HasLods) foreach (var state in roots.SelectMany(r => r.Children)) Place(state, Matrix4x4.Identity);
        return model;

        void ReadMesh(Node n, int mesh)
        {
            int v = I(mesh), count = I(mesh + 4), g = I(mesh + 8);
            n.Positions = new Vector3[count];
            n.Uvs = new Vector2[count];
            if (n.Unlit) n.Colors = new uint[count]; else n.Normals = new Vector3[count];
            for (int i = 0; i < count; i++, v += 32)
            {
                n.Positions[i] = V3(v);
                if (n.Unlit) n.Colors[i] = (uint)I(v + 16); else n.Normals[i] = V3(v + 12);
                n.Uvs[i] = new Vector2(F(v + 24), F(v + 28));
            }
            n.Surfaces = new Surface[I(mesh + 12)];
            for (int i = 0; i < n.Surfaces.Length; i++, g += 12)
            {
                var idx = new ushort[I(g + 8)];
                Buffer.BlockCopy(d, I(g + 4), idx, 0, idx.Length * 2);
                n.Surfaces[i] = new Surface((I(g) - I(0x14)) / 0xec, idx);
            }
        }
    }
}
