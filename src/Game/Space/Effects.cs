using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Space;

public enum Explosion
{
    Impact = 0, ImpactGas = 1, Large = 2, Plasma = 3,      // hits; cases of 0x406240
    ShipLost = 125, HullBreaks = 126, Burst = 127,
}

/// <summary>The original's visual effects as ready-made nodes. Place them, add them to the tree; one-shot ones free themselves.
/// Weapon numbers are the exe's weapon types 0x0f..0x2c (0x49aea0).</summary>
public static class Effects
{
    /// <summary>Game ticks per second that programs, shields and jumps count in.</summary>
    public const float TickRate = 60;   // 0x4020f0 steps effects and ships together

    /// <param name="Beam">first of 4 beam textures, 0 for projectiles</param>
    /// <param name="Script">program of the projectile, 0 for beams</param>
    /// <param name="Size">projectile half size (m) or beam width factor</param>
    /// <param name="Shots">projectiles per salvo, 200 m apart</param>
    /// <param name="Muzzle">program of the flash at the emitter, 0 = none</param>
    /// <param name="Light">of the flash, 0x49c2fb</param>
    public readonly record struct WeaponLook(int Beam, int Script, float Size, int Shots, int Muzzle, Color Light);

    static readonly Color Red = new(1, 0, 0), Green = new(0, 1, 0), Blue = new(0, 0, 1), Yellow = new(1, 1, 0), White = new(1, 1, 1);

    public static WeaponLook? Weapon(int type) => type switch
    {
        0x0f => new(0x9299, 0, 4, 1, 52, Green),      // large Klingon disruptor
        0x10 => new(0x9221, 0, 4, 1, 53, Blue),       // Jem'Hadar polaron beam
        0x11 => new(0x93cb, 0, 1.8f, 1, 0, White),    // spiral disruptor
        0x12 => new(0, 144, 60, 1, 0, White),         // Cardassian large wave cannon
        0x13 => new(0x94a1, 0, 4, 1, 0, White),       // Ferengi disabling beam
        0x14 => new(0, 46, 30, 1, 0, White),          // Jem'Hadar torpedo
        0x15 => new(0x928d, 0, 3, 1, 51, Green),      // Klingon disruptor
        0x16 => new(0, 47, 10, 3, 49, Green),         // Klingon cannon
        0x17 => new(0, 45, 60, 1, 0, White),          // Klingon torpedo
        0x18 => new(0x9308, 0, 2.5f, 1, 50, Red),     // phaser type 10
        0x19 or 0x1a => new(0x9314, 0, 3, 1, 0, Yellow), // phasers type 9 and 8
        0x1b => new(0, 43, 30, 1, 44, Red),           // photon torpedo
        0x1c => new(0x9221, 0, 2.5f, 1, 53, Blue),    // polaron beam
        0x1d => new(0, 15, 10, 3, 17, White),         // pulse phaser
        0x1e => new(0, 41, 60, 1, 42, Blue),          // quantum torpedo
        0x1f => new(0, 41, 30, 1, 42, Blue),          // mini quantum torpedo
        0x20 => new(0, 145, 20, 1, 0, Red),           // micro torpedo
        0x21 => new(0x94ad, 0, 4, 1, 146, Green),     // Romulan disruptor
        0x22 => new(0x93cb, 0, 1.4f, 1, 0, White),    // small spiral disruptor
        0x23 => new(0, 143, 30, 1, 0, White),         // Cardassian wave cannon
        0x2c => new(0, 54, 30, 1, 0, Blue),           // Breen weapon
        _ => null,
    };

    /// <summary>Handles of all pictures the effects show; <see cref="Preload"/> gets them ready.</summary>
    public static IEnumerable<int> Pictures() =>
    [
        .. Weapons.Where(w => w.Beam > 0).SelectMany(w => Enumerable.Range(w.Beam, 4)), .. Programs.SelectMany(Main.Data.Strings.Effects.Frames),
        .. Enumerable.Range(0x901f, 5), .. Enumerable.Range(0x902e, 5),        // shockwaves
        .. Enumerable.Range(0x9116, 11), .. Enumerable.Range(0x9137, 11),      // shields
    ];

    static IEnumerable<WeaponLook> Weapons => Enumerable.Range(0x0f, 0x1e).Select(Weapon).OfType<WeaponLook>();
    // shots, muzzles, then hits, sparks, warp and explosions
    static IEnumerable<int> Programs => Weapons.SelectMany(w => (int[])[w.Script, w.Muzzle]).Where(p => p > 0).Concat([7, 8, 9, 10, 11, 12, 14, 40, .. ShipLost, .. HullBreaks, .. Burst, .. Damage.Programs]).Distinct();

    /// <summary>Those of them whose colour <see cref="Lights"/> asks for: a burst and a shot when they begin, beams, shields.</summary>
    public static IEnumerable<int> LightSources() =>
        [.. Weapons.Where(w => w.Beam > 0).Select(w => w.Beam), .. Programs.SelectMany(p => Main.Data.Strings.Effects.Frames(p).Take(3)), 0x9120, 0x9141];

    /// <summary>The mist and streaks over the view inside a nebula.</summary>
    public static IEnumerable<int> Haze() => [.. Enumerable.Range(0x8b69, 21), .. Enumerable.Range(0x8b2a, 21)];

    /// <summary>Beam of a beam weapon; move its ends with <see cref="BeamEffect.From"/> and To, free it when the shot is over.</summary>
    public static BeamEffect Beam(int weapon, Vector3 from, Vector3 to) =>
        new(Weapon(weapon) is { Beam: > 0 } w ? w : throw new ArgumentException($"weapon {weapon:x} is no beam")) { From = from, To = to };

    /// <summary>Looping sprite of a torpedo or bolt; the owner moves and frees it.</summary>
    public static SpriteEffect Projectile(int weapon)
    {
        var s = Weapon(weapon) is { Script: > 0 } w ? new SpriteEffect(w.Script, w.Size) : throw new ArgumentException($"weapon {weapon:x} is no projectile");
        // the small bolts of a salvo of three come close together
        s.Ready += () => Lights.Add(s, () => s.GlobalPosition, Lights.ColorOf(s.Picture), w.Shots > 1 ? 0.5f : 0.9f, 90, 800);
        return s;
    }

    /// <summary>Light of a shot at its emitter; the exe leaves it out farther than 5000 m from the camera.</summary>
    public static Node3D? MuzzleLight(int weapon) => Weapon(weapon) is { } w ? new LightFlash(w.Light, 1000, 0.075f) : null;

    /// <summary>Colour of the light a weapon throws: that of its beam or torpedo.</summary>
    public static Color ColorOf(int weapon) => Weapon(weapon) switch
    {
        { Beam: > 0 } w => Lights.ColorOf(w.Beam),
        { } w => Lights.ColorOf(Array.Find(Main.Data.Strings.Effects.Get(w.Script), x => x > 0x8000)),
        _ => Colors.White,
    };

    /// <summary>Light in the weapon's colour where a shot strikes, that of a torpedo mixed with its fireball; place it a little in front of the hull.</summary>
    public static Node3D Strike(int weapon, bool beam) => beam ? new LightFlash(ColorOf(weapon), 700, 0.035f) : new LightFlash(ColorOf(weapon).Lerp(Lights.ColorOf(0x9952), 0.4f), 1100, 0.025f);

    /// <summary>What a shot does where it ends (0x49c750, 0x49cb90): the same burst on shields and hull. What flies off the hull is in <see cref="Damage"/>.</summary>
    public static Node3D Hit(int weapon, bool beam)
    {
        return Explode(Explosion.Impact, beam || weapon is 0x1b or 0x1d ? Random.Shared.Next(40, 100) : Random.Shared.Next(180, 400));
    }

    /// <summary>A section of a ship is shot off (0x406810); its pieces are in <see cref="Damage"/>.</summary>
    public static Node3D SectionLost(float shipRadius)
    {
        var e = new SpriteEffect(7, Random.Shared.Next(100) + shipRadius * 0.5f);
        e.AddChild(new LightFlash(Colors.White, 1000, 0.02f));
        return e;
    }

    /// <summary>Flash at the emitter, null if the weapon has none.</summary>
    public static SpriteEffect? Muzzle(int weapon) => Weapon(weapon) is { Muzzle: > 0 } w ? new SpriteEffect(w.Muzzle, 30) : null;

    static readonly int[] ShipLost = [136, 137, 138, 139], HullBreaks = [127, 9, 128, 129], Burst = [131, 132, 133, 134, 135];   // 0x4c7a20, 0x4c79fc, 0x4c7a0c

    /// <summary>Explosion with its flash of light and flying sparks (0x406240). The exe uses the ship's radius for HullBreaks,
    /// twice that for Burst and four times for ShipLost; make it a child of the ship if it should ride along.</summary>
    public static Node3D Explode(Explosion kind, float size)
    {
        static int Any(int[] a) => a[Random.Shared.Next(a.Length)];
        int script = kind switch
        {
            Explosion.Impact => 10, Explosion.ImpactGas => 8, Explosion.Large => 9, Explosion.Plasma => 11,
            Explosion.ShipLost => Any(ShipLost), Explosion.HullBreaks => Any(HullBreaks), _ => Any(Burst),
        };
        // large ones shift their parts by the ship's radius
        var e = new SpriteEffect(script, size, kind == Explosion.Burst ? size / 2 : size);
        if (kind != Explosion.ShipLost) e.AddChild(kind <= Explosion.ImpactGas ? new LightFlash(Colors.White, 1000, 0.02f) : new LightFlash(Colors.White, 10000, 0.005f));
        if (kind is Explosion.Large or Explosion.Plasma)
        {
            e.AddChild(new Sparks(35, 12, 40));
            e.AddChild(new Sparks(35, 14, 30));
        }
        return e;
    }

    /// <summary>Expanding wave (0x405fc0): 0 = sphere, 1 = ring facing the camera, -1 = the exe's dice (25 % sphere, 5 % ring, else null).</summary>
    public static Node3D? Shockwave(int kind, float startSize = 0, int sphereTicks = 30, int ringTicks = 50)
    {
        if (kind < 0) kind = Random.Shared.Next(100) switch { < 25 => 0, < 30 => 1, _ => 2 };
        return kind > 1 ? null : new ShockwaveEffect(kind == 1, startSize, kind == 1 ? ringTicks : sphereTicks);
    }

    /// <summary>The ship's shield lights up for 45 ticks, again from the start if it still does, brightest where the shot goes in.</summary>
    /// <param name="from">line of the shot in the space of the ship</param>
    /// <param name="strength">of the spot, 0..1</param>
    public static void ShieldHit(ModelNode ship, ShipClass c, bool dominion, Vector3 from, Vector3 to, float strength)
    {
        if (ship.GetNodeOrNull<ShieldEffect>("Shield") is not { } s || s.IsQueuedForDeletion()) ship.AddChild(s = new ShieldEffect(c, dominion ? 0x9137 : 0x9116) { Name = "Shield" });
        s.Hit(from, to, strength);
    }

    /// <summary>Jump to warp or back: the ship stretches to four times its length and snaps back, with the flash (0x499900,
    /// 0x499a50). Emits Finished; on entering the ship is hidden then.</summary>
    public static WarpEffect Warp(ModelNode ship, float radius, bool enter) => new(ship, radius, enter);

    /// <summary>Fades a ship to (or from) its cloaked look within 210 ticks (0x41c220). The owner hides it from its enemies.</summary>
    public static void Cloak(ModelNode ship, bool on) =>
        ship.CreateTween().TweenMethod(Callable.From((float a) => ship.Opacity = a), on ? 1f : 0.4f, on ? 0.4f : 1f, 210 / TickRate);

    /// <summary>With the glow option (<see cref="Graphics"/>) weapons, explosions and engines get brighter than any lit hull, so that only they
    /// pass the threshold of the glow.</summary>
    internal static Color Shine(Color c) => Graphics.Now.Glow ? new(c.R * 1.35f, c.G * 1.35f, c.B * 1.35f, c.A) : c;

    // shortcut: an effect that is already there when the option changes keeps its brightness, they last a few seconds at most
    internal static StandardMaterial3D Additive() => new()
    {
        AlbedoColor = Shine(Colors.White),
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BlendMode = BaseMaterial3D.BlendModeEnum.Add, DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    };
}

/// <summary>Ribbon between two points that always faces the camera (0x406e90, 0x4047e0).</summary>
public partial class BeamEffect : Node3D
{
    static readonly ArrayMesh Ribbon = MakeRibbon();
    readonly Effects.WeaponLook _look;
    readonly StandardMaterial3D _material = Effects.Additive();
    float _ticks;

    /// <summary>ends in the space of the parent node</summary>
    public Vector3 From, To;

    public BeamEffect() : this(Effects.Weapon(0x18)!.Value) { }

    public BeamEffect(Effects.WeaponLook look)
    {
        _look = look;
        _material.AlbedoTexture = ModelFactory.Texture(look.Beam);
        AddChild(new MeshInstance3D { Mesh = Ribbon, MaterialOverride = _material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
    }

    /// <summary>Lights at the muzzle and the tip, both a little off the hull on the line of the beam.</summary>
    public override void _Ready()
    {
        var color = Lights.ColorOf(_look.Beam);
        Lights.Add(this, () => World(From.MoveToward(To, 50)), color, 0.6f, 50, 450);
        Lights.Add(this, () => World(To.MoveToward(From, 60)), color, 0.7f, 60, 500);
        Vector3 World(Vector3 p) => GetParentNode3D() is { } n ? n.ToGlobal(p) : p;
    }

    public override void _Process(double delta)
    {
        // 4 pictures, a new one every 4 ticks
        _ticks += (float)delta * Effects.TickRate;
        _material.AlbedoTexture = ModelFactory.Texture(_look.Beam + (int)(_ticks / 4) % 4);

        if (GetViewport().GetCamera3D() is not { } cam || From.IsEqualApprox(To)) return;
        var eye = GetParentNode3D() is { } p ? p.ToLocal(cam.GlobalPosition) : cam.GlobalPosition;
        float d = Mathf.Min(eye.DistanceTo(From), eye.DistanceTo(To));
        // widens with distance so that it never gets thinner than a pixel or two
        float half = _look.Size * (d < 5000 ? d * 0.0075f + 2.5f : Mathf.Log(d) * 4.7f);
        var along = To - From;
        var side = along.Cross(eye - From).Normalized() * half;
        if (side.IsZeroApprox()) return;
        // 0x4c5d70: the pictures repeat along the beam, the closer the more often
        _material.Uv1Scale = new Vector3(12.2f * along.Length() / (eye.DistanceTo(From) + eye.DistanceTo(To)), 1, 1);
        Transform = new Transform3D(new Basis(side, along.Cross(side).Normalized(), along), From);
    }

    static ArrayMesh MakeRibbon()
    {
        var a = new Godot.Collections.Array();
        a.Resize((int)Mesh.ArrayType.Max);
        a[(int)Mesh.ArrayType.Vertex] = new Vector3[] { new(-1, 0, 0), new(1, 0, 0), new(1, 0, 1), new(-1, 0, 1) };
        a[(int)Mesh.ArrayType.TexUV] = new Vector2[] { new(0, 0), new(0, 1), new(1, 1), new(1, 0) };
        a[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 0, 2, 3 };
        var m = new ArrayMesh();
        m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, a);
        return m;
    }
}

/// <summary>Sphere "Shockwave1..5" or ring "BlastRing1..5": the growth itself grows by 9 m per tick (0x401ee0 case 6).</summary>
partial class ShockwaveEffect : MeshInstance3D
{
    readonly int _life;
    float _time, _speed, _size;

    public ShockwaveEffect() : this(false, 0, 30) { }

    public ShockwaveEffect(bool ring, float size, int life)
    {
        (_size, _life) = (size, life);
        var m = Effects.Additive();
        m.AlbedoTexture = ModelFactory.Texture((ring ? 0x902e : 0x901f) + Random.Shared.Next(5));
        if (ring)
        {
            m.BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled;
            m.BillboardKeepScale = true;
            Mesh = new QuadMesh { Size = new Vector2(2, 2), Material = m };
        }
        else
        {
            // 0x405140 draws the outside only, lit, but its vertices have no usable normals: only the ambient light is left. guess: how much
            m.CullMode = BaseMaterial3D.CullModeEnum.Back;
            m.AlbedoColor = new Color(0.3f, 0.3f, 0.3f);
            Mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 24, Rings = 12, Material = m };
        }
        Scale = Vector3.One * 0.01f;
    }

    public override void _Process(double delta)
    {
        float ticks = (float)delta * Effects.TickRate;
        _time += ticks;
        if (_time > _life) { QueueFree(); return; }
        _speed += 9 * ticks;
        _size += _speed * ticks;
        Scale = Vector3.One * Math.Max(_size, 0.01f);
    }
}

/// <summary>Small sprites flying apart (0x48e430): 5..9 m, up to 15 m per tick on each axis.</summary>
partial class Sparks : Node3D
{
    readonly Vector3[] _velocity;
    readonly SpriteEffect[] _sparks;
    float _delay;

    public Sparks() : this(35, 14, 30) { }

    /// <param name="delay">ticks before they move (0x48e3c0); they last as long as the program</param>
    public Sparks(int count, int script, int delay)
    {
        _delay = delay;
        _velocity = new Vector3[count];
        _sparks = new SpriteEffect[count];
        for (int i = 0; i < count; i++)
        {
            _velocity[i] = new Vector3(R(), R(), R());
            AddChild(_sparks[i] = new SpriteEffect(script, Random.Shared.Next(5, 10)));
        }
        static float R() => (Random.Shared.NextSingle() - Random.Shared.NextSingle()) * 15;
    }

    public override void _Process(double delta)
    {
        float ticks = (float)delta * Effects.TickRate;
        if (GetChildCount() == 0) { QueueFree(); return; }
        if ((_delay -= ticks) > 0) return;
        for (int i = 0; i < _sparks.Length; i++) if (IsInstanceValid(_sparks[i])) _sparks[i].Position += _velocity[i] * ticks;
    }
}

/// <summary>See <see cref="Effects.Warp"/>.</summary>
public partial class WarpEffect : Node
{
    [Signal] public delegate void FinishedEventHandler();
    readonly ModelNode _ship = null!;
    readonly float _radius;
    readonly bool _enter;
    float _ticks;

    public WarpEffect() { }
    public WarpEffect(ModelNode ship, float radius, bool enter) => (_ship, _radius, _enter) = (ship, radius, enter);

    public override void _Ready()
    {
        if (_enter) return;
        _ship.Visible = true;
        Flash(1);   // behind the arriving ship
    }

    public override void _Process(double delta)
    {
        const float grow = 43, shrink = 7;   // +0.07 per tick up to 4, then -0.42 per tick
        _ticks += (float)delta * Effects.TickRate;
        if (_ticks < grow) { _ship.Stretch = 1 + _ticks * 0.07f; return; }
        if (_ticks < grow + shrink) { _ship.Stretch = 1 + (grow + shrink - _ticks) * 0.42f; return; }
        _ship.Stretch = 1;
        if (_enter)
        {
            Flash(-1);
            _ship.Visible = false;
        }
        EmitSignal(SignalName.Finished);
        QueueFree();
    }

    void Flash(int side)
    {
        var f = new SpriteEffect(40, _radius * 8) { Position = _ship.Transform * new Vector3(0, 0, side * _radius * 5) };
        _ship.GetParent().AddChild(f);
    }
}
