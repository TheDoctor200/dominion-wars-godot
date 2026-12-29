using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;
using Num = System.Numerics;

namespace DW.Game.Space;

/// <summary>Sky, light, planets, nebulae and asteroids of a map. Add* take the layout's original values.</summary>
public partial class SpaceEnvironment : Node3D
{
    readonly Node3D _ball = new();
    readonly StormLights _storm = new();
    readonly Ambient _ambient = new();
    readonly List<Light3D> _lights = [];
    readonly Godot.Environment _environment;
    readonly Color _even;
    Color _haze;
    bool _known;
    readonly List<(Node3D Node, float Step)> _turning = [];
    readonly List<(Node3D Node, MeshInstance3D Halo, float Size)> _halos = [];

    public SpaceEnvironment() : this(0, 0, 0) { }

    /// <param name="uniBall">0..10: star sphere around the camera, archive groups 75.. (0x48a4e0)</param>
    /// <param name="uniParallax">0..14: milky way and nebula panels around the map centre, groups 86..</param>
    /// <param name="ambient">"Ambient Light Level (ARGB)"</param>
    public SpaceEnvironment(int uniBall, int uniParallax, uint ambient)
    {
        var space = new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Argb(ambient),
                ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled,
                GlowHdrThreshold = 1, GlowHdrScale = 0.3f, GlowIntensity = 1,      // if switched on; what passes: Effects.Shine
            },
        };
        Graphics.Adopt(space);
        (_environment, _even) = (space.Environment, Argb(ambient));
        AddChild(space);
        AddChild(new Lights());
        AddChild(_ball);
        AddChild(_storm);
        AddSky(_ball, 75 + uniBall, -2);
        AddSky(this, 86 + uniParallax, -1);
    }

    /// <summary>Handle of a sky group's model, -1 = none.</summary>
    public static int SkyModel(int group) => Array.FindIndex(Main.Data.Art.Groups[group], e => e.Type == ResType.Model) is >= 0 and var entry ? group << 8 | entry : -1;

    /// <summary>Mist around the camera (<see cref="NebulaTint"/>): it lights the ships in it a little (guess: how much).</summary>
    public Color Haze { private get; set; }

    /// <summary>Takes the light of all planets and lights the owner has added by now; done by itself in the first frame.</summary>
    public void Surroundings()
    {
        foreach (var n in GetChildren())
            if (n is ModelNode m && ModelCatalog.Find(m.MeshId) is { } e && m.Bounds.Size.Length() * m.Basis.Scale.X > m.Position.Length() * 0.1f)      // no rocks
                _ambient.Add(e.Handle, m.Transform, _lights);
        _ambient.Apply(_environment, _lights);
        _known = true;
    }

    // drawn before everything else and never in front of anything (0x402dd0)
    void AddSky(Node3D parent, int group, int priority)
    {
        int handle = SkyModel(group);
        if (handle < 0) return;
        _ambient.Add(handle, Transform3D.Identity, _lights);
        for (int part = 0; part < ModelFactory.Load(handle).Parts().Length; part++)
        {
            var mesh = ModelFactory.PartMesh(handle, 0, part);
            // fully drawn whatever the camera's range; the box keeps it from being culled
            var m = new MeshInstance3D { Mesh = mesh, CustomAabb = new Aabb(Vector3.One * -2e6f, Vector3.One * 4e6f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var from = (StandardMaterial3D)mesh.SurfaceGetMaterial(s);
                bool add = from.BlendMode == BaseMaterial3D.BlendModeEnum.Add;
                var mat = new ShaderMaterial { Shader = add ? AddShader : SolidShader, RenderPriority = priority };
                mat.SetShaderParameter("tex", from.AlbedoTexture);
                m.SetSurfaceOverrideMaterial(s, mat);
            }
            parent.AddChild(m);
        }
    }

    static readonly Shader SolidShader = Sky("blend_mix"), AddShader = Sky("blend_add");

    // blend + ALPHA puts both into the transparent pass, where the priority orders ball, panels, then the rest;
    // z = 0 is the far plane (reversed depth)
    static Shader Sky(string blend) => new()
    {
        Code = $$"""
            shader_type spatial;
            render_mode unshaded, {{blend}}, depth_draw_never, cull_back, fog_disabled;
            uniform sampler2D tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
            vec3 linear(vec3 c) { return mix(pow((c + 0.055) / 1.055, vec3(2.4)), c / 12.92, lessThan(c, vec3(0.04045))); }
            void vertex() {
                POSITION = PROJECTION_MATRIX * MODELVIEW_MATRIX * vec4(VERTEX, 1.0);
                POSITION.z = 0.0;
                COLOR.rgb = linear(COLOR.rgb);
            }
            void fragment() { ALBEDO = texture(tex, UV).rgb * COLOR.rgb; ALPHA = 1.0; }
            """,
    };

    /// <summary>Object class 1 except asteroid fields: asteroid, planet, moon, cloud panel or nebula piece.</summary>
    /// <param name="flags">1 = turns, 4 = has a glowing atmosphere</param>
    /// <param name="turn">"Rotational Speed", degrees per tick</param>
    public ModelNode AddPlanet(int meshId, Num.Vector3 position, Num.Vector3 rotation, float scale, int flags, float turn)
    {
        var n = ModelFactory.Create(meshId);
        n.Position = Coords.Position(position);
        n.Basis = Coords.Rotation(rotation.X, rotation.Y, rotation.Z).Scaled(Vector3.One * scale);
        AddChild(n);
        _storm.Watch(meshId);
        if ((flags & 1) != 0) _turning.Add((n, Mathf.DegToRad(-turn)));
        if ((flags & 4) != 0)
        {
            var m = Effects.Additive();
            m.AlbedoColor = Colors.White;
            m.AlbedoTexture = ModelFactory.Texture(0xa01a);   // "Atmosphere1"
            m.BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled;
            m.BillboardKeepScale = true;
            var halo = new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(2, 2), Material = m } };
            AddChild(halo);
            _halos.Add((n, halo, n.Bounds.Size.X / 2 * scale));
        }
        return n;
    }

    /// <summary>Asteroid field (0x48a010): the same seed always gives the same field.</summary>
    /// <remarks>guess: .NET's generator, so single rocks lie elsewhere than in the original</remarks>
    public ModelNode[] AddAsteroids(Num.Vector3 center, float radius, int count, int seed, float scale)
    {
        var rnd = new Random(seed);
        float R() => rnd.NextSingle() * 2 - 1;
        return Enumerable.Range(0, count).Select(_ =>
        {
            var dir = Num.Vector3.Normalize(new Num.Vector3(R(), R(), R() + 1e-6f));
            float dist = Math.Min(rnd.NextSingle() * radius + 4000, radius);
            var turn = new Num.Vector3(rnd.NextSingle(), rnd.NextSingle(), rnd.NextSingle()) * 360;
            return AddPlanet(29 + rnd.Next(5), center + dir * new Num.Vector3(dist, 1000, dist), turn, scale, 1, R() * 0.01f);
        }).ToArray();
    }

    /// <summary>Object class 12.</summary>
    /// <param name="type">D3D light type: 1 point, 2 spot, 3 directional, 4 parallel point</param>
    public Light3D? AddLight(int type, Color color, float range, Num.Vector3 position, Num.Vector3 direction)
    {
        Light3D light;
        if (type == 3)
        {
            // many layouts carry a zero vector: Direct3D then lights nothing
            if (direction.LengthSquared() < 1e-12f) return null;
            var d = Coords.Direction(direction).Normalized();
            light = new DirectionalLight3D { Basis = Basis.LookingAt(d, Mathf.Abs(d.Y) > 0.99f ? Vector3.Right : Vector3.Up) };
        }
        // shortcut: spot and parallel point lights shine all around, the retail maps have only 5 parallel ones and no spots
        else light = new OmniLight3D { OmniRange = range, OmniAttenuation = 0 };
        light.Position = Coords.Position(position);
        light.LightColor = color;
        _lights.Add(light);
        AddChild(light);
        return light;
    }

    /// <summary>Colour of the haze over the whole screen while the camera is inside a nebula region (planet type 4, 0x45cdf0),
    /// to be laid over the picture additively with its alpha.</summary>
    /// <param name="subtype">"Planet Object Subtype" 48..57</param>
    public static Color NebulaTint(int subtype, float distance, float radius)
    {
        var c = subtype switch { 0x32 => 0xff8c3cu, 0x33 => 0x0050ffu, 0x34 => 0xff5a00u, 0x35 => 0xe6b4ffu, _ => 0xffffffu };
        return new Color(Argb(c), distance >= radius ? 0 : Mathf.Clamp(2 * (1 - distance / radius), 0.4f, 1));
    }

    static Color Argb(uint c) => Color.Color8((byte)(c >> 16), (byte)(c >> 8), (byte)c);

    public override void _Process(double delta)
    {
        if (!_known) Surroundings();
        float ticks = (float)delta * Effects.TickRate;
        foreach (var (n, step) in _turning) n.RotateObjectLocal(Vector3.Up, step * ticks);
        _haze = _haze.Lerp(new Color(Haze.R * Haze.A, Haze.G * Haze.A, Haze.B * Haze.A), MathF.Min(1, ticks / 40));
        _environment.AmbientLightColor = (_even.SrgbToLinear() * 2 + _haze.SrgbToLinear() * 0.07f).LinearToSrgb();      // twice: see Ambient.Apply
        if (GetViewport().GetCamera3D() is not { } cam) return;
        _ball.GlobalPosition = cam.GlobalPosition;
        foreach (var (n, halo, size) in _halos)
        {
            // 0x403650: on the near side of the planet, a little larger than it from afar
            var to = cam.GlobalPosition - n.GlobalPosition;
            float d = to.Length(), s = d / 128 + size - (d < 64000 ? (64000 - d) * 0.11f : 0);
            halo.Visible = s > 0;
            halo.GlobalPosition = n.GlobalPosition + to / d * size;
            halo.Scale = Vector3.One * Math.Max(s, 0.01f);
        }
    }
}
