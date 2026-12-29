using System;
using DW.Formats;
using Godot;

namespace DW.Game.Space;

/// <summary>Ellipsoid around the ship (0x404130) showing 11 pictures, the last one first because the exe counts the ticks left (0x483b8c).
/// The original's whole bubble stays, dimmed; new is the bright spot where the shot struck, with a ripple running off from it.</summary>
partial class ShieldEffect : MeshInstance3D
{
    const int Ticks = 45, Frames = 11, Spots = 6, SpotTicks = 50;
    readonly ShaderMaterial _material = new() { Shader = Look };
    readonly int _first;
    readonly Vector4[] _hits = new Vector4[Spots];   // direction from the centre, w = strength
    readonly float[] _ages = new float[Spots];       // 0..1
    float _time = Ticks * 0.6f;                      // of the bubble; a hit winds it back to 0 within a few ticks, a jump would flicker under fire
    bool _rising = true;
    int _next;

    public ShieldEffect() : this(new ShipClass { ShieldSize = new(1, 1, 1) }, 0x9116) { }

    public ShieldEffect(ShipClass ship, int first)
    {
        _first = first;
        Mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 48, Rings = 24, Material = _material };
        CastShadow = ShadowCastingSetting.Off;
        Position = Coords.Direction(ship.ShieldOffset);
        Scale = new Vector3(ship.ShieldSize.X, ship.ShieldSize.Y, ship.ShieldSize.Z);
        _material.SetShaderParameter("size", Scale);
        _material.SetShaderParameter("bright", ModelFactory.Texture(first + Frames - 1));
        Array.Fill(_ages, 1);
    }

    /// <param name="from">where the shot comes from and where it goes, in the space of the ship</param>
    public void Hit(Vector3 from, Vector3 to, float strength)
    {
        // first crossing of the line with the unit sphere, else the point nearest to the centre
        Vector3 a = (from - Position) / Scale, d = ((to - from) / Scale).Normalized();
        float b = a.Dot(d), root = b * b - a.LengthSquared() + 1;
        var at = (a + d * (root > 0 && a.LengthSquared() > 1 ? -b - MathF.Sqrt(root) : -b)).Normalized();
        _rising = true;
        _hits[_next] = new Vector4(at.X, at.Y, at.Z, strength);
        _ages[_next] = 0;
        _next = (_next + 1) % Spots;
        float size = MathF.Min(Scale.X, Scale.Z);
        // from the shield onto the hull below it
        if (IsInsideTree()) Lights.Add(this, () => ToGlobal(at), Lights.ColorOf(_first + Frames - 1), 0.7f * strength, size * 0.4f, size * 2.5f, Ticks);
        _Process(0);         // a node added in the middle of a frame is drawn once before its own turn: white without its pictures
    }

    public override void _Process(double delta)
    {
        float ticks = (float)delta * Effects.TickRate;
        if (_rising) _rising = (_time = MathF.Max(0, _time - ticks * 7)) > 0; else _time += ticks;
        bool spots = false;
        for (int i = 0; i < Spots; i++) spots |= (_ages[i] = MathF.Min(1, _ages[i] + ticks / SpotTicks)) < 1;
        if (_time >= Ticks && !spots) { QueueFree(); return; }
        _material.SetShaderParameter("tex", ModelFactory.Texture(_first + (int)(Math.Max(Ticks - _time, 0) * (Frames - 1) / Ticks)));
        _material.SetShaderParameter("hits", _hits);
        _material.SetShaderParameter("ages", _ages);
    }

    static readonly Shader Look = new()
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
            uniform sampler2D tex : source_color, filter_linear_mipmap, repeat_enable;
            uniform sampler2D bright : source_color, filter_linear_mipmap, repeat_enable;
            uniform vec3 size;
            uniform vec4 hits[6];
            uniform float ages[6];
            varying vec3 at;
            void vertex() { at = VERTEX * size; }
            void fragment() {
                float reach = min(size.x, size.z), spot = 0.0;
                for (int i = 0; i < 6; i++) {
                    float left = 1.0 - ages[i], d = distance(at, hits[i].xyz * size) / reach;
                    float core = exp(-d * d * 14.0) * left;
                    float ring = exp(-pow((d - ages[i] * 1.4) * 9.0, 2.0)) * 0.55;
                    spot += hits[i].w * left * left * (core + ring);
                }
                vec3 light = texture(bright, UV).rgb;
                // the far side shows only where it is struck
                ALBEDO = texture(tex, UV).rgb * (FRONT_FACING ? 0.4 : 0.0) + (light * 1.4 + textureLod(bright, UV, 8.0).rgb * 1.6) * min(spot, 1.2);
            }
            """,
    };
}
