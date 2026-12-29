using System;
using System.Collections.Generic;
using Godot;

namespace DW.Game.Space;

/// <summary>A light that belongs to something short-lived: a shot, a burst, a shield, a burning hole. Only <see cref="Lights"/> turns it into a real one.</summary>
sealed class Glow
{
    internal required Node3D Owner;
    internal required Func<Vector3> At;
    internal required Color Color;
    /// <summary>brightness at Near metres (1 = full sunlight) and the distance where it ends</summary>
    internal required float Strength, Near, Range;
    /// <summary>ticks until it has died down</summary>
    internal float Life = float.PositiveInfinity;
    /// <summary>the owner's own flicker, 0..1</summary>
    public float Level = 1;
    /// <summary>dies down from now on</summary>
    public bool Over;
    internal float Age, Fade = 1, Weight = -1, Energy, Score;
    internal Vector3 Pos;
    internal OmniLight3D? Lamp;
}

/// <summary>Turns the most important glows into lights. Every one fades in and out, also when it gets or loses its lamp, so nothing pops.
/// The original has eight Direct3D lights with the same brightness up to their range (0x406c70); here they weaken with distance,
/// or a single shot would light a ship from bow to stern like a lamp in a room.</summary>
public partial class Lights : Node3D
{
    const int Most = 24, Lamps = 32;         // lit at a time; the rest is for those fading out
    const float In = 3, Out = 12;            // ticks
    static Lights? _current;
    readonly List<Glow> _glows = [];
    readonly Stack<OmniLight3D> _free = [];

    /// <param name="at">world position; asked for only while the owner is in the tree. When the owner is gone the light dies down.</param>
    internal static Glow Add(Node3D owner, Func<Vector3> at, Color color, float strength, float near, float range, float life = float.PositiveInfinity)
    {
        var g = new Glow { Owner = owner, At = at, Color = color, Strength = strength, Near = near, Range = range, Life = life };
        _current?._glows.Add(g);
        return g;
    }

    public override void _EnterTree() => _current = this;
    public override void _ExitTree() { if (_current == this) _current = null; }

    public override void _Ready()
    {
        for (int i = 0; i < Lamps; i++)
        {
            var l = new OmniLight3D { OmniAttenuation = 1, LightSpecular = 0.3f, Visible = false };
            AddChild(l);
            _free.Push(l);
        }
    }

    public override void _Process(double delta)
    {
        if (GetViewport().GetCamera3D() is not { } cam) return;
        float ticks = (float)delta * Effects.TickRate;
        Vector3 eye = cam.GlobalPosition, ahead = -cam.GlobalBasis.Z;
        for (int i = _glows.Count - 1; i >= 0; i--)
        {
            var g = _glows[i];
            g.Age += ticks;
            bool there = !g.Over && IsInstanceValid(g.Owner) && g.Owner.IsInsideTree() && g.Age < g.Life;
            if (there) g.Pos = g.At(); else g.Fade -= ticks / Out;
            if (g.Fade <= 0) { Drop(g); _glows.RemoveAt(i); continue; }
            float left = float.IsInfinity(g.Life) ? 1 : MathF.Max(0, 1 - g.Age / g.Life);
            g.Energy = g.Strength * g.Level * g.Fade * left * left * MathF.Min(1, (g.Age + 1) / In);
            if (there && !g.Owner.IsVisibleInTree()) g.Energy = 0;
            var to = g.Pos - eye;
            g.Score = g.Energy * g.Range / (to.Length() + g.Range) * (to.Dot(ahead) < -g.Range ? 0.2f : 1) * (g.Lamp != null ? 1.3f : 1);
        }
        _glows.Sort(static (a, b) => b.Score.CompareTo(a.Score));
        for (int i = 0; i < _glows.Count; i++)
        {
            var g = _glows[i];
            bool lit = i < Most && g.Score > 0;
            g.Weight = g.Weight < 0 ? lit ? 1 : 0 : Mathf.MoveToward(g.Weight, lit ? 1 : 0, ticks / Out);
            float energy = g.Energy * g.Weight;
            if (energy < 0.004f) { Drop(g); continue; }
            if (g.Lamp == null)
            {
                if (!_free.TryPop(out g.Lamp)) { g.Weight = 0; continue; }
                (g.Lamp.LightColor, g.Lamp.OmniRange, g.Lamp.Visible) = (g.Color, g.Range, true);
            }
            g.Lamp.Position = g.Pos;
            g.Lamp.LightEnergy = energy * g.Near;      // the engine divides by the distance
        }
    }

    void Drop(Glow g)
    {
        if (g.Lamp == null) return;
        g.Lamp.Visible = false;
        _free.Push(g.Lamp);
        g.Lamp = null;
    }

    static readonly Dictionary<int, Color> Colors = [];

    /// <summary>Colour of the light a picture gives off: the mean of its bright parts, at full brightness. The white cores count less, they are white only because the picture ends there.</summary>
    public static Color ColorOf(int handle)
    {
        if (Colors.TryGetValue(handle, out var known)) return known;
        var img = Textures.Pixels(ModelFactory.Texture(handle));
        Vector3 sum = default;
        for (int y = 0; y < img.GetHeight(); y++)
            for (int x = 0; x < img.GetWidth(); x++)
            {
                var c = img.GetPixel(x, y);
                sum += new Vector3(c.R, c.G, c.B) * c.A * c.Luminance * (0.1f + c.S);
            }
        float max = MathF.Max(sum.X, MathF.Max(sum.Y, sum.Z));
        return Colors[handle] = max > 0 ? new Color(sum.X / max, sum.Y / max, sum.Z / max) : Godot.Colors.White;
    }

    /// <summary>Smooth noise in 0..1 that never repeats visibly; each seed runs on its own.</summary>
    public static float Noise(float t)
    {
        static float At(int i) { uint h = (uint)i * 2654435761u; h = (h ^ h >> 15) * 2246822519u; return (h >> 8) / 16777216f; }
        int n = (int)MathF.Floor(t);
        float f = t - n;
        return Mathf.Lerp(At(n), At(n + 1), f * f * (3 - 2 * f));
    }
}

/// <summary>Light of an explosion or shot that dies down (0x406c70).</summary>
/// <param name="fade">brightness lost per tick</param>
partial class LightFlash(Color color, float range, float fade) : Node3D
{
    public LightFlash() : this(Colors.White, 1000, 0.02f) { }
    float _left = 1 / fade;
    bool _lit;

    public override void _Process(double delta)
    {
        if (!_lit)      // not in _Ready: the burst has no picture yet
        {
            _lit = true;
            // the exe's flashes are white; a burst lights more like the fire it shows. guess: half and half
            var c = GetParent() is SpriteEffect { Picture: > 0 } s ? color.Lerp(Lights.ColorOf(s.Picture), 0.5f) : color;
            Lights.Add(this, () => GlobalPosition, c, 0.8f, MathF.Min(range * 0.12f, 400), MathF.Min(range, 5000), _left);
        }
        if ((_left -= (float)delta * Effects.TickRate) < 0) QueueFree();
    }
}
