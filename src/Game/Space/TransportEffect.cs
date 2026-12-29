using DW.Formats;
using Godot;

namespace DW.Game.Space;

/// <summary>Somebody is beamed away or arrives. Not in the original, which only plays sounds (0x4962e0, 0x4967f0): a small shimmering column of its own
/// shockwave speckles in the colour of the race.</summary>
public partial class TransportEffect : MeshInstance3D
{
    const float Ticks = 80;
    static readonly QuadMesh Quad = new() { Size = new Vector2(1, 2) };
    readonly ShaderMaterial _material = new() { Shader = Look };
    readonly Color _color;
    float _age;

    public TransportEffect() : this(Race.Federation, 100) { }

    /// <param name="size">width in metres, twice as high</param>
    public TransportEffect(Race race, float size)
    {
        _color = race switch
        {
            Race.Klingon => new(1, 0.35f, 0.2f), Race.Cardassian => new(1, 0.7f, 0.3f), Race.Romulan => new(0.4f, 1, 0.5f),
            Race.JemHadar => new(0.7f, 0.5f, 1), Race.Breen => new(0.4f, 0.9f, 0.9f), _ => new(0.55f, 0.75f, 1),
        };
        Mesh = Quad;
        MaterialOverride = _material;
        CastShadow = ShadowCastingSetting.Off;
        Scale = Vector3.One * size;
        _material.SetShaderParameter("speckles", ModelFactory.Texture(0x901f));
        _material.SetShaderParameter("color", _color);
    }

    public override void _Ready() => Lights.Add(this, () => GlobalPosition, _color, 0.35f, Scale.X * 0.5f, Scale.X * 3, (int)Ticks);

    public override void _Process(double delta)
    {
        if ((_age += (float)delta * Effects.TickRate / Ticks) >= 1) QueueFree(); else _material.SetShaderParameter("age", _age);
    }

    static readonly Shader Look = new()
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;
            uniform sampler2D speckles : filter_linear_mipmap, repeat_enable;
            uniform vec3 color;
            uniform float age;
            void vertex() {
                // upright, turned to the camera
                vec3 side = normalize(cross(INV_VIEW_MATRIX[2].xyz, vec3(0.0, 1.0, 0.0)));
                float size = length(MODEL_MATRIX[1].xyz);
                POSITION = PROJECTION_MATRIX * VIEW_MATRIX * vec4(MODEL_MATRIX[3].xyz + (side * VERTEX.x + vec3(0.0, VERTEX.y, 0.0)) * size, 1.0);
            }
            void fragment() {
                vec2 p = UV * 2.0 - 1.0;
                float column = exp(-p.x * p.x * 7.0) * smoothstep(1.0, 0.5, abs(p.y));
                float life = smoothstep(0.0, 0.2, age) * smoothstep(1.0, 0.45, age);
                vec2 at = UV * vec2(0.14, 0.28);
                float spark = texture(speckles, at + vec2(0.0, age * 0.12)).r * 0.7 + texture(speckles, at * 1.3 - vec2(0.31, age * 0.17)).r * 0.7;
                ALBEDO = (color * (0.16 + spark) + vec3(spark * spark * 0.4)) * column * life;
            }
            """,
    };
}
