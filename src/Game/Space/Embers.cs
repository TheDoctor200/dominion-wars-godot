using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DW.Game.Space;

/// <summary>Glow of the damaged parts of one ship. The original paints embers and torn plating into the textures of the damage states 2 and 3;
/// here exactly those pixels give light, in patches that swell and die. Everything follows from the state of the part, so a loaded battle shows it too.</summary>
partial class Embers : Node
{
    sealed class Part
    {
        public int State;
        public bool Failing;
        public float Heat;                   // 0..1.5
        public Glow? Glow;
    }

    readonly ModelNode _ship;
    readonly Part[] _parts = [new(), new(), new(), new()];
    readonly float _seed = Random.Shared.NextSingle() * 1000;
    float _time;

    public Embers() : this(null!) { }
    public Embers(ModelNode ship) => _ship = ship;

    /// <param name="failing">its engines still run, but badly</param>
    public void Set(ShipPart part, int state, bool failing)
    {
        var p = _parts[(int)part];
        bool worse = state > p.State && _time > 0;           // not on a ship that comes into view like this
        (p.State, p.Failing) = (state, failing);
        if (p.Glow != null) p.Glow.Over = true;
        p.Glow = null;
        if (state >= 2 && SpotOf(_ship.PartMeshes(part).First().Mesh) is { } spot)
            p.Glow = Lights.Add(_ship, () => _ship.ToGlobal(spot.At), new Color(1, 0.45f, 0.12f), state == 3 ? 0.7f : 0.45f, spot.Size, spot.Size * 5);
        if (p.Glow != null) p.Glow.Level = 0;
        if (worse && state >= 2) p.Heat = 1.5f; else if (_time == 0) p.Heat = state >= 2 ? 0.8f : 0;
        foreach (var m in _ship.PartMeshes(part)) m.SetInstanceShaderParameter("seed", _seed + (int)part * 37);
        if (!failing) foreach (var m in _ship.EngineGlows(part)) m.Transparency = 1 - _ship.Opacity;
    }

    public override void _Process(double delta)
    {
        _time += (float)delta;
        if (!_ship.IsVisibleInTree()) return;
        for (int i = 0; i < 4; i++)
        {
            var p = _parts[i];
            float t = _time + _seed + i * 37;
            if (p.State >= 2)
            {
                // red-hot after the hit, then it smoulders on. guess: half a minute
                p.Heat = Mathf.MoveToward(p.Heat, 0.8f, (float)delta * 0.025f);
                foreach (var m in _ship.PartMeshes((ShipPart)i)) m.SetInstanceShaderParameter("heat", p.Heat);
                if (p.Glow != null) p.Glow.Level = p.Heat * _ship.Opacity * (0.35f + 0.65f * Lights.Noise(t * 1.7f) * (0.6f + 0.4f * Lights.Noise(t * 9)));
            }
            if (!p.Failing) continue;
            // runs, falters for a moment, catches again
            float level = Mathf.SmoothStep(0.3f, 0.5f, Lights.Noise(t * 1.3f) * 0.75f + Lights.Noise(t * 7) * 0.25f);
            level = 0.15f + level * (0.6f + 0.25f * Lights.Noise(t * 11));
            foreach (var m in _ship.EngineGlows((ShipPart)i)) m.Transparency = 1 - level * _ship.Opacity;
        }
    }

    /// <summary>How much a colour (sRGB) of a damage texture is ember: orange to yellow, saturated. Red paint, tan plating and grey are not.</summary>
    static float Mask(Color c)
    {
        c = c.SrgbToLinear();
        return Mathf.SmoothStep(0.8f, 0.95f, 1 - c.B / (c.R + 0.001f)) * Mathf.SmoothStep(0.02f, 0.15f, c.R) * Mathf.SmoothStep(0.02f, 0.08f, (c.G - c.B) / (c.R + 0.001f));
    }

    static readonly Dictionary<Mesh, List<(Vector3[] V, Vector3[] N, Vector2[] Uv, Texture2D Texture)>> Sources = [];
    static readonly Dictionary<Mesh, (Vector3, float)?> Spots = [];

    /// <summary>Keeps what <see cref="SpotOf"/> needs; reading it back from the mesh would stall the graphics card.</summary>
    public static void Remember(Mesh mesh, Vector3[] v, Vector3[] n, Vector2[] uv, Texture2D texture)
    {
        if (!Sources.TryGetValue(mesh, out var list)) Sources[mesh] = list = [];
        list.Add((v, n, uv, texture));
    }

    /// <summary>Middle of the biggest cluster of embers on a mesh, lifted off the hull so that a light there reaches the plating around it.</summary>
    public static (Vector3 At, float Size)? SpotOf(Mesh mesh)
    {
        if (Spots.TryGetValue(mesh, out var known)) return known;
        var all = new List<(Vector3 At, Vector3 Normal, float Weight)>();
        foreach (var (v, n, uv, texture) in Sources.GetValueOrDefault(mesh, []))
        {
            var img = Textures.Pixels(texture);
            for (int i = 0; i + 2 < v.Length; i += 3)
            {
                var t = (uv[i] + uv[i + 1] + uv[i + 2]) / 3;
                float mask = Mask(img.GetPixel(Mathf.PosMod((int)(t.X * img.GetWidth()), img.GetWidth()), Mathf.PosMod((int)(t.Y * img.GetHeight()), img.GetHeight())));
                if (mask > 0.05f) all.Add(((v[i] + v[i + 1] + v[i + 2]) / 3, n[i], mask * (v[i + 1] - v[i]).Cross(v[i + 2] - v[i]).Length()));
            }
        }
        if (all.Count == 0) return Spots[mesh] = null;
        float size = Mathf.Clamp(mesh.GetAabb().Size.Length() * 0.12f, 20, 100), best = 0;
        Vector3 at = default;
        foreach (var x in all)
        {
            float sum = 0;
            foreach (var y in all) sum += y.Weight * MathF.Exp(-x.At.DistanceSquaredTo(y.At) / (size * size)) * MathF.Max(0, x.Normal.Dot(y.Normal));
            if (sum > best) (best, at) = (sum, x.At + x.Normal * size);
        }
        return Spots[mesh] = (at, size);
    }

    /// <summary>Second pass over a damage texture that adds the light of its embers.</summary>
    public static ShaderMaterial Pass(Texture2D texture)
    {
        var m = new ShaderMaterial { Shader = Look };
        m.SetShaderParameter("tex", texture);
        return m;
    }

    static readonly Shader Look = new()
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_back, shadows_disabled;
            uniform sampler2D tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
            instance uniform float heat = 0.0;
            instance uniform float seed = 0.0;
            varying vec3 at;
            float hash(vec3 p) { p = fract(p * 0.3183099 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
            float noise(vec3 p) {
                vec3 i = floor(p), f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
                    mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
            }
            void vertex() { at = VERTEX; }
            void fragment() {
                vec3 c = texture(tex, UV).rgb;
                // the same as Embers.Mask
                float mask = smoothstep(0.8, 0.95, 1.0 - c.b / (c.r + 0.001)) * smoothstep(0.02, 0.15, c.r) * smoothstep(0.02, 0.08, (c.g - c.b) / (c.r + 0.001));
                float patches = noise(vec3(at.x + seed, at.y, at.z + TIME * 14.0) / 45.0);          // places of 45 m, each for some seconds
                float quick = noise(vec3(at.xz / 20.0, seed + TIME * 5.0));
                ALBEDO = c * mask * heat * smoothstep(0.3, 0.75, patches) * (0.7 + 0.5 * quick);
                ALPHA = 1.0;
            }
            """,
    };
}
