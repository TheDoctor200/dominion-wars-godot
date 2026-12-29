using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;
using Num = System.Numerics;

namespace DW.Game.Space;

/// <summary>The four ship parts that take damage separately, in the order of the model's nodes.</summary>
public enum ShipPart { Hull2, Hull1, Engine1, Engine2 }

/// <summary>Builds Godot nodes from original models. Meshes, materials and textures are shared between instances.</summary>
public static class ModelFactory
{
    static readonly Dictionary<int, Model> Models = [];
    static readonly Dictionary<(int Handle, int State, int Part), ArrayMesh> Meshes = [];
    static readonly Dictionary<(Model.Material, int Group, bool Unlit, bool Burning), Material> Materials = [];
    static readonly Dictionary<StandardMaterial3D, Color> Engines = [];     // materials of the engine glows, with their own colour
    static readonly Dictionary<int, Texture2D> ByHandle = [];
    static readonly Lazy<MaterialIndex> ByName = new(() => new MaterialIndex(Main.Data.Art));

    /// <summary>Model by layout "Object Mesh ID"; an empty node for ids without a model.</summary>
    public static ModelNode Create(int meshId) => new(meshId);

    /// <param name="handle">group &lt;&lt; 8 | entry</param>
    public static Model Load(int handle)
    {
        if (!Models.TryGetValue(handle, out var m)) Models[handle] = m = Model.Parse(Main.Data.Art.Read((uint)handle << 16));
        return m;
    }

    /// <summary>For <see cref="Preload"/>, which parses on other threads.</summary>
    public static bool Has(int handle) => Models.ContainsKey(handle);
    public static void Add(int handle, Model model) => Models.TryAdd(handle, model);

    /// <summary>Texture of a material (0x1c) resource. Quick enough to ask for it in every frame.</summary>
    /// <param name="handle">group &lt;&lt; 8 | entry</param>
    public static Texture2D Texture(int handle)
    {
        if (!ByHandle.TryGetValue(handle, out var t)) ByHandle[handle] = t = Textures.Get(MaterialDef.Parse(Main.Data.Art.Read((uint)handle << 16))).Texture;
        return t;
    }

    /// <summary>The material resource a model's texture name stands for.</summary>
    public static MaterialDef? FindTexture(string name, int modelHandle) => ByName.Value.Find(name, modelHandle >> 8);

    /// <summary>Texture a model's material names, null if it was never shipped.</summary>
    public static Texture2D? TextureOf(string name, int modelHandle) => FindTexture(name, modelHandle) is { } m ? Textures.Get(m).Texture : null;

    /// <summary>Mesh of one part; vertices are already placed in the model's space, in Godot coordinates.</summary>
    public static ArrayMesh PartMesh(int handle, int state, int part)
    {
        if (Meshes.TryGetValue((handle, state, part), out var mesh)) return mesh;
        var model = Load(handle);
        // a damaged part is drawn where the intact one sits (0x4ac860)
        mesh = Build(model, handle, model.Parts(0, state)[part], model.Parts()[part].World, state >= 2);
        return Meshes[(handle, state, part)] = mesh;
    }

    static ArrayMesh Build(Model model, int handle, Model.Node node, Num.Matrix4x4 world, bool burning)
    {
        var positions = node.Positions.Select(p => Coords.Direction(Num.Vector3.Transform(p, world))).ToArray();
        var colors = node.Colors.Select(c => Color.Color8((byte)(c >> 16), (byte)(c >> 8), (byte)c)).ToArray();
        var uvs = node.Uvs.Select(t => new Vector2(t.X, t.Y)).ToArray();
        var mesh = new ArrayMesh();
        // the original shows counter-clockwise faces, Godot clockwise ones
        var surfaces = node.Surfaces.Where(s => s.Indices.Length > 0).Select(s => (s.Material, Index: Enumerable.Range(0, s.Indices.Length).Select(i => (int)s.Indices[i % 3 == 0 ? i : i / 3 * 3 + 3 - i % 3]).ToArray())).ToArray();
        var normals = node.Unlit ? [] : Normals.Of(surfaces.SelectMany(s => s.Index).Select(i => positions[i]).ToArray());
        int corner = 0;
        foreach (var (material, index) in surfaces)
        {
            var a = new Godot.Collections.Array();
            a.Resize((int)Mesh.ArrayType.Max);
            var look = MaterialFor(model.Materials[material], handle, node.Unlit, burning);
            if (node.Unlit)
            {
                a[(int)Mesh.ArrayType.Vertex] = positions;
                a[(int)Mesh.ArrayType.TexUV] = uvs;
                a[(int)Mesh.ArrayType.Index] = index;
                a[(int)Mesh.ArrayType.Color] = colors;
            }
            else
            {
                var (v, uv, n) = (index.Select(i => positions[i]).ToArray(), index.Select(i => uvs[i]).ToArray(), normals[corner..(corner += index.Length)]);
                a[(int)Mesh.ArrayType.Vertex] = v;
                a[(int)Mesh.ArrayType.TexUV] = uv;
                a[(int)Mesh.ArrayType.Normal] = n;
                if (burning && look is StandardMaterial3D { AlbedoTexture: { } texture }) Embers.Remember(mesh, v, n, uv, texture);
            }
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, a);
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, look);
        }
        return mesh;
    }

    /// <summary>The mesh is an engine glow: see <see cref="Effects.Shine"/>.</summary>
    public static void AddEngine(ArrayMesh mesh)
    {
        for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            if (mesh.SurfaceGetMaterial(i) is StandardMaterial3D m && Engines.TryAdd(m, m.AlbedoColor)) m.AlbedoColor = Effects.Shine(m.AlbedoColor);
    }

    /// <summary>The glow option has changed.</summary>
    public static void ShineEngines() { foreach (var (m, color) in Engines) m.AlbedoColor = Effects.Shine(color); }

    static Material MaterialFor(Model.Material m, int handle, bool unlit, bool burning)
    {
        if (Materials.TryGetValue((m, handle >> 8, unlit, burning), out var known)) return known;
        var g = new StandardMaterial3D
        {
            AlbedoColor = new Color(m.Diffuse.X, m.Diffuse.Y, m.Diffuse.Z),
            // Direct3D's vertex highlight (power 25) is barely visible in the original: a dull surface
            Roughness = 0.7f, MetallicSpecular = 0.3f,
            TextureRepeat = m.WrapU || m.WrapV,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
        if (m.Texture != null && FindTexture(m.Texture, handle) is { } t)
        {
            (g.AlbedoTexture, bool keyed) = Textures.Get(t);
            if (keyed)
            {
                g.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                g.AlphaScissorThreshold = 0.5f;
            }
        }
        else if (m.Texture != null) GD.PushWarning($"no texture {m.Texture}");
        if (unlit)
        {
            g.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
            g.VertexColorUseAsAlbedo = g.VertexColorIsSrgb = true;
            g.AlbedoColor = Colors.White;   // the vertex colour replaces the material's
        }
        if (m.Additive)
        {
            g.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            g.BlendMode = BaseMaterial3D.BlendModeEnum.Add;
            g.DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled;
            g.SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled;   // would show the black parts of a cloud as a grey sheet
        }
        if (burning && !unlit && !m.Additive && g.AlbedoTexture != null) g.NextPass = Embers.Pass(g.AlbedoTexture);
        return Materials[(m, handle >> 8, unlit, burning)] = g;
    }
}

/// <summary>One object: a model; on ships also damage states, engine glow and lights. Always the finest level of detail (at most 1900 triangles):
/// the original changes to coarser ones and then to nothing with the distance (<see cref="ModelCatalog.Entry.Ranges"/>).</summary>
public partial class ModelNode : Node3D
{
    public int MeshId { get; }
    /// <summary>box around the model in local coordinates</summary>
    public Aabb Bounds { get; private set; }
    readonly int _handle = -1;
    readonly List<(MeshInstance3D Mesh, int Part)> _parts = [];
    readonly List<(MeshInstance3D Mesh, ShipPart Part, bool Glow)> _overlays = [];
    readonly Node3D _body = new();
    Embers? _embers;
    float _opacity = 1;

    public ModelNode() : this(1) { }

    public ModelNode(int meshId)
    {
        MeshId = meshId;
        AddChild(_body);
        if (ModelCatalog.Find(meshId) is not { } entry) return;
        _handle = entry.Handle;
        var model = ModelFactory.Load(_handle);
        for (int part = 0; part < model.Parts().Length; part++)
        {
            var m = new MeshInstance3D { Mesh = ModelFactory.PartMesh(_handle, 0, part), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            _body.AddChild(m);
            _parts.Add((m, part));
            // the box stored in the file lacks the first part's scale (mesh 18, 499)
            Bounds = part == 0 ? m.Mesh.GetAabb() : Bounds.Merge(m.Mesh.GetAabb());
        }
        var (glows, lights) = ModelCatalog.Overlays(meshId);
        foreach (int h in glows) AddOverlay(h, true);
        foreach (int h in lights) AddOverlay(h, false);

        void AddOverlay(int handle, bool glow)
        {
            var overlay = ModelFactory.Load(handle);
            for (int i = 0; i < overlay.Parts().Length; i++)
            {
                var m = new MeshInstance3D
                {
                    Mesh = ModelFactory.PartMesh(handle, 0, i), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                };
                if (glow) ModelFactory.AddEngine((ArrayMesh)m.Mesh);
                _body.AddChild(m);
                _overlays.Add((m, PartOf(handle, overlay.Parts()[i].Name), glow));
            }
        }
    }

    // the node names agree with the parts the exe tests per ship type (0x42c530, 0x42d9f0), except for these
    static ShipPart PartOf(int handle, string name)
    {
        switch (handle)
        {
            case 0x2723 or 0x2725 or 0x2629 or 0x3f29 or 0x4018: return ShipPart.Engine1;
            case 0x2724 or 0x262a or 0x331d or 0x3f2a or 0x4416: return ShipPart.Engine2;
            case 0x291e or 0x262b or 0x2d1f or 0x242c or 0x381b or 0x401a or 0x3b1c or 0x4417: return ShipPart.Hull1;
            case 0x291f or 0x3d1c or 0x4514 or 0x4a22: return ShipPart.Hull2;
        }
        name = name.ToLowerInvariant();
        return name.Contains("e1") || name.Contains("engine1") ? ShipPart.Engine1
            : name.Contains("e2") || name.Contains("engine2") ? ShipPart.Engine2
            : name.Contains("h1") || name.Contains("hull1") || name.Contains("hull 1") ? ShipPart.Hull1 : ShipPart.Hull2;
    }

    /// <param name="state">0 intact .. 3 wrecked</param>
    /// <param name="glow">engine glow on (the part works)</param>
    /// <param name="lights">windows and running lights on (less than 45 % of the strength lost)</param>
    /// <param name="failing">the engine glow falters</param>
    public void SetPart(ShipPart part, int state, bool glow = true, bool lights = true, bool failing = false)
    {
        foreach (var p in _parts)
            if (p.Part == (int)part) p.Mesh.Mesh = ModelFactory.PartMesh(_handle, state, p.Part);
        foreach (var o in _overlays)
            if (o.Part == part) o.Mesh.Visible = o.Glow ? glow : lights;
        if (_embers == null && (state >= 2 || failing)) AddChild(_embers = new Embers(this));
        _embers?.Set(part, state, failing);
    }

    internal IEnumerable<MeshInstance3D> PartMeshes(ShipPart part) => _parts.Where(p => p.Part == (int)part).Select(p => p.Mesh);
    internal IEnumerable<MeshInstance3D> EngineGlows(ShipPart part) => _overlays.Where(o => o.Part == part && o.Glow).Select(o => o.Mesh);

    /// <summary>1 = solid. A cloaked ship is drawn at 0.4 for those who may see it (0x41c220).</summary>
    public float Opacity
    {
        get => _opacity;
        set
        {
            _opacity = value;
            foreach (var m in _parts.Select(p => p.Mesh).Concat(_overlays.Select(o => o.Mesh))) m.Transparency = 1 - value;
        }
    }

    /// <summary>length factor along the nose, used by the warp jump</summary>
    public float Stretch { set => _body.Scale = new Vector3(1, 1, value); }
}
