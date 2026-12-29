using System;
using System.Collections.Generic;
using DW.Formats;
using Godot;
using Num = System.Numerics;

namespace DW.Game.Space;

/// <summary>Light that comes from the surroundings: what the sky panels, nebulae, suns and planets of the map send to its centre from each of the six
/// directions, on top of the layout's even "Ambient Light Level". Read from the original pictures, so an orange nebula fills orange and the
/// side facing a planet gets some of its colour. Goes into the engine as a tiny sky that only gives ambient light.</summary>
sealed class Ambient
{
    // guess: a limit, so that no planet or nebula drowns the lights of the map
    const float Most = 0.1f;
    // guess: scattered light of the map's lights, or the far side of a hull is a hole in a black sky
    const float Scatter = 0.03f;
    static readonly Vector3[] Axes = [Vector3.Right, Vector3.Left, Vector3.Up, Vector3.Down, Vector3.Back, Vector3.Forward];

    readonly Vector3[] _sides = new Vector3[6];      // linear light

    static Vector3 Linear(Color c) { c = c.SrgbToLinear(); return new Vector3(c.R, c.G, c.B); }

    /// <param name="lights">for things that do not shine themselves</param>
    public void Add(int handle, Transform3D place, List<Light3D> lights)
    {
        var model = ModelFactory.Load(handle);
        foreach (var part in model.Parts())
            foreach (var s in part.Surfaces)
            {
                var m = model.Materials[s.Material];
                var img = m.Texture != null && ModelFactory.TextureOf(m.Texture, handle) is { } t ? Textures.Pixels(t) : null;
                var own = part.Unlit ? Vector3.One : Linear(new Color(m.Diffuse.X, m.Diffuse.Y, m.Diffuse.Z));
                for (int i = 0; i + 2 < s.Indices.Length; i += 3)
                {
                    int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                    Vector3 A = At(a), B = At(b), C = At(c), middle = (A + B + C) / 3, area = (B - A).Cross(C - A) / 2;
                    float far = middle.Length();
                    if (far < 1) continue;
                    var to = middle / far;
                    float angle = MathF.Min(area.Dot(-to) / (far * far), 0.5f);      // solid angle, negative seen from behind
                    if (angle <= 0) continue;
                    var light = own;
                    if (img != null)
                    {
                        var uv = (part.Uvs[a] + part.Uvs[b] + part.Uvs[c]) / 3;
                        var p = img.GetPixel(Mathf.PosMod((int)(uv.X * img.GetWidth()), img.GetWidth()), Mathf.PosMod((int)(uv.Y * img.GetHeight()), img.GetHeight()));
                        light *= Linear(p) * p.A;
                    }
                    if (part.Unlit) light *= (Linear(Rgb(part.Colors[a])) + Linear(Rgb(part.Colors[b])) + Linear(Rgb(part.Colors[c]))) / 3;
                    else
                    {
                        Vector3 sum = default, n = area.Normalized();
                        foreach (var l in lights)
                        {
                            var from = l is DirectionalLight3D ? l.Basis.Z : (l.Position - middle).Normalized();
                            if (l is OmniLight3D o && o.Position.DistanceTo(middle) > o.OmniRange) continue;
                            sum += Linear(l.LightColor) * MathF.Max(0, n.Dot(from));
                        }
                        light *= sum;
                    }
                    for (int k = 0; k < 6; k++) _sides[k] += light * (MathF.Max(0, to.Dot(Axes[k])) * angle / MathF.PI);
                }

                Vector3 At(int i) => place * Coords.Direction(Num.Vector3.Transform(part.Positions[i], part.World));
            }
        static Color Rgb(uint c) => Color.Color8((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }

    /// <summary>The environment's even light is mixed half and half with this sky, hence the doubled values.</summary>
    public void Apply(Godot.Environment e, List<Light3D> lights)
    {
        var scatter = Vector3.Zero;
        foreach (var l in lights) scatter += Linear(l.LightColor) * Scatter;
        var sky = new ShaderMaterial { Shader = Look };
        var sides = new Vector3[6];
        for (int i = 0; i < 6; i++)
        {
            var v = _sides[i];
            float max = MathF.Max(v.X, MathF.Max(v.Y, v.Z));
            // bends towards the limit instead of cutting the colour off; a little more from above than from below
            sides[i] = (v * (Most / (Most + max)) + scatter * (i == 2 ? 1.4f : i == 3 ? 0.6f : 1)) * 2;
        }
        sky.SetShaderParameter("sides", sides);
        e.Sky = new Sky { SkyMaterial = sky, RadianceSize = Sky.RadianceSizeEnum.Size32, ProcessMode = Sky.ProcessModeEnum.Quality };
        e.AmbientLightSource = Godot.Environment.AmbientSource.Sky;
        e.AmbientLightSkyContribution = 0.5f;
        if (Main.Arg("trace") != null) GD.Print("ambient ", string.Join(' ', _sides));
    }

    static readonly Shader Look = new()
    {
        Code = """
            shader_type sky;
            uniform vec3 sides[6];
            void sky() {
                vec3 w = EYEDIR * EYEDIR;
                COLOR = w.x * sides[EYEDIR.x > 0.0 ? 0 : 1] + w.y * sides[EYEDIR.y > 0.0 ? 2 : 3] + w.z * sides[EYEDIR.z > 0.0 ? 4 : 5];
            }
            """,
    };
}
