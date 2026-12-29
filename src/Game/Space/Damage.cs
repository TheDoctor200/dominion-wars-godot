using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using DW.Sim;
using Godot;
using Ship = DW.Sim.Ship;

namespace DW.Game.Space;

/// <summary>What damage looks like: sparks and burning on hit sections, smoke of damaged ones, fragments, and wreck pieces that drift away. It only
/// watches the battle. Lasting effects follow from a ship's state in every tick, the others from events. Everything counts in game ticks, so it
/// stops and hurries with the game. All sprites are one MultiMesh per picture size.</summary>
public partial class Damage : Node3D
{
    const int MostSprites = 2400, MostPieces = 150;
    const float Reach = 30000, Close = 8000;             // from the camera (m): nothing beyond the first, fewer fragments beyond the second

    /// <summary>A program of the original (<see cref="EffectScripts"/>) written down tick by tick. Picture -1: nothing to see yet.</summary>
    readonly record struct Run(int[] Picture, float[] Grown);

    struct Sprite
    {
        public Run Run;
        public Wear? Owner;                              // vanishes with this ship
        public bool Rides;                               // Pos is in the ship's space
        public Vector3 Pos, Vel;                         // per tick
        public Vector3 Drift;                            // the part of the speed that does not wear off
        public float Drag, Size, Angle, Spin, Light;
        public int Age, End;
    }

    sealed class Wear(Ship ship, ModelNode node)
    {
        public readonly Ship Ship = ship;
        public readonly ModelNode Node = node;
        public bool Hidden = true, Shown;                // Shown: and near enough to draw
        public bool Near;
        // the burst of sparks after a hit, 0x483430
        public int Section = -1, Kind = 2;
        public float Timer, Wait, Longer;
        public int Mesh => Node.MeshId;
        public float Radius => Ship.Class.Radius;
        public Vector3 Pos => Coords.Position(Ship.Pos);
        public Vector3 Vel => Coords.Direction(Ship.Vel);
        public Basis Turn => Coords.Rotation(Ship.Pitch, Ship.Yaw, Ship.Roll);
        /// <summary>Share of a section's strength that is gone, 1 = destroyed.</summary>
        public float Loss(int section) => Ship.Sections[section] is { Destroyed: false } s ? 1 - s.Hits / s.MaxHits : 1;
    }

    sealed class Piece
    {
        public required ModelNode Node;
        public required Vector3 Middle, Pos, Vel, Axis;
        public required Basis Turn;
        public required float Spin;
        public required int Life;
        public int Age;
    }

    readonly Dictionary<Ship, Wear> _ships = [];
    readonly Sprite[] _sprites = new Sprite[MostSprites];
    int _count;
    readonly List<Piece> _pieces = [];
    readonly MultiMesh[] _sheets;
    readonly float[][] _buffers;
    readonly int[] _used;

    static float Rand() => Random.Shared.NextSingle();
    static float Signed() => (Rand() - Rand()) / 2;      // 0x476dd0
    static Vector3 Any() => new(Signed(), Signed(), Signed());

    public Damage()
    {
        _art ??= new Art();
        _sheets = [.. _art.Sheets.Select(m => new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true, InstanceCount = MostSprites, VisibleInstanceCount = 0,
            Mesh = new QuadMesh { Size = new Vector2(2, 2), Material = m }, CustomAabb = new Aabb(Vector3.One * -1e6f, Vector3.One * 2e6f),
        })];
        _buffers = [.. _sheets.Select(_ => new float[MostSprites * 16])];
        _used = new int[_sheets.Length];
        foreach (var m in _sheets) AddChild(new MultiMeshInstance3D { Multimesh = m, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
    }

    /// <summary>For <see cref="Preload"/>: what is otherwise worked out at the first damage to a ship.</summary>
    public static void Prepare(int mesh)
    {
        _art ??= new Art();
        for (int i = 0; i < 4; i++) { Vertices(mesh, i, false); Vertices(mesh, i, true); }
    }

    /// <summary>One sprite, for <see cref="Preload.Samples"/>.</summary>
    public static Damage Sample()
    {
        var d = new Damage();
        d.Put(Blast, Vector3.Zero, 10, from: 5);
        d.Draw(0);
        return d;
    }

    public void Add(Ship s, ModelNode node) => _ships[s] = new Wear(s, node);

    // ---------------------------------------------------------------- the original's pictures and programs

    const int Fragment = 12, Ember = 14, Blast = 10;
    static readonly int[] Arcs = [33, 34, 35, 36, 37, 38, 39], Klingon = [22, 23, 24, 25, 26, 27], Flashes = [29, 30, 31, 32];   // 0x4c79c0, 0x4c79dc, 0x4c79b0
    internal static readonly int[] Programs = [Blast, Fragment, Ember, 19, 20, 21, .. Klingon, .. Flashes, .. Arcs, 55, 65, 147];
    static Art? _art;

    sealed class Art
    {
        public readonly List<ShaderMaterial> Sheets = [];
        /// <summary>Several runs of the programs that roll dice.</summary>
        public readonly Dictionary<int, Run[]> Runs = [];
        public readonly List<(int Sheet, int Layer)> Pictures = [];
        public readonly Dictionary<(int Mesh, int State, int Part), Vector3[]> Vertices = [];

        public Art()
        {
            var known = new Dictionary<int, int>();
            var images = new List<(int Size, Godot.Collections.Array<Image> Layers)>();
            foreach (int script in Programs)
                Runs[script] = [.. Enumerable.Range(0, script is Fragment or 29 || Arcs.Contains(script) || Klingon.Contains(script) ? 6 : 1).Select(_ => Write(script))];
            foreach (var (size, layers) in images)
            {
                var a = new Texture2DArray();
                a.CreateFromImages(layers);
                var m = new ShaderMaterial { Shader = Billboards };
                m.SetShaderParameter("pictures", a);
                Sheets.Add(m);
            }

            Run Write(int script)
            {
                var (frames, grown) = SpriteEffect.Record(script);
                return new Run([.. frames.Select(Picture)], grown);
            }

            int Picture(int handle)
            {
                if (handle == 0) return -1;
                if (known.TryGetValue(handle, out int i)) return i;
                var image = ModelFactory.Texture(handle).GetImage();
                int sheet = images.FindIndex(s => s.Size == image.GetWidth());
                if (sheet < 0) { sheet = images.Count; images.Add((image.GetWidth(), [])); }
                images[sheet].Layers.Add(image);
                Pictures.Add((sheet, images[sheet].Layers.Count - 1));
                return known[handle] = Pictures.Count - 1;
            }
        }
    }

    // looks like Effects.Additive with a billboard; INSTANCE_CUSTOM: picture, brightness, angle
    static readonly Shader Billboards = new()
    {
        Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
            uniform sampler2DArray pictures : source_color, filter_linear_mipmap, repeat_disable;
            uniform vec3 shine;
            varying flat vec2 look;
            void vertex() {
                look = INSTANCE_CUSTOM.xy;
                float c = cos(INSTANCE_CUSTOM.z), s = sin(INSTANCE_CUSTOM.z);
                VERTEX.xy = mat2(vec2(c, s), vec2(-s, c)) * VERTEX.xy;
                float size = length(MODEL_MATRIX[0].xyz);
                MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0] * size, INV_VIEW_MATRIX[1] * size, INV_VIEW_MATRIX[2] * size, MODEL_MATRIX[3]);
            }
            void fragment() {
                vec4 t = texture(pictures, vec3(UV, look.x));
                ALBEDO = t.rgb * shine;
                ALPHA = t.a * look.y;
            }
            """,
    };

    /// <summary>Vertices of a section in the ship's space (Godot axes).</summary>
    static Vector3[] Vertices(int mesh, int section, bool lost)
    {
        int state = lost ? 3 : 0, part = (int)MissionView.PartOfSection[section];
        if (_art!.Vertices.TryGetValue((mesh, state, part), out var v)) return v;
        var model = ModelFactory.Load(ModelCatalog.Find(mesh)!.Value.Handle);
        var place = model.Parts()[part].World;           // as in ModelFactory.PartMesh
        return _art.Vertices[(mesh, state, part)] = [.. model.Parts(0, state)[part].Positions.Select(p => Coords.Direction(System.Numerics.Vector3.Transform(p, place)))];
    }

    static Vector3 Pick(Vector3[] list) => list[Random.Shared.Next(list.Length)];

    /// <summary>Where a section smokes from. The exe has places for the engines only; the others get a vertex on top that stays the same for the ship.</summary>
    static IEnumerable<Vector3> Leaks(Wear w, int section)
    {
        if (ModelCatalog.Fires(w.Mesh, section) is { Length: > 0 } fires) return fires.Select(Coords.Direction);
        var all = Vertices(w.Mesh, section, w.Ship.Sections[section].Destroyed);
        var dice = new Random(w.Ship.Id * 4 + section);
        return [Enumerable.Range(0, 5).Select(_ => all[dice.Next(all.Length)]).MaxBy(v => v.Y)];
    }

    // ---------------------------------------------------------------- sprites

    /// <param name="from">tick of the program to begin with</param>
    /// <param name="life">ticks from there, the last ones fading; as long as the program lasts if it is shorter</param>
    int Put(int script, Vector3 pos, float size, Vector3 vel = default, Wear? owner = null, bool rides = false, int from = 0, int life = 10000, float drag = 1, Vector3 drift = default, float spin = 0, float light = 1)
    {
        if (_count == MostSprites) return -1;
        var run = _art!.Runs[script];
        var r = run[Random.Shared.Next(run.Length)];
        _sprites[_count] = new Sprite
        {
            Run = r, Owner = owner, Rides = rides, Pos = pos, Vel = vel, Drift = drift, Drag = drag, Size = size, Age = from, End = Math.Min(r.Picture.Length, from + life),
            Light = light, Spin = spin, Angle = spin == 0 ? 0 : Rand() * Mathf.Tau,
        };
        return _count++;
    }

    static bool Move(ref Sprite s)
    {
        if (++s.Age >= s.End) return false;
        s.Angle += s.Spin;
        if (s.Rides) return true;
        s.Pos += s.Vel + s.Drift;
        s.Vel *= s.Drag;
        return true;
    }

    /// <summary>Fragments and embers flying apart as in 0x48e430 (5 to 9 m, up to 15 m per tick on each axis), begun when they start to show.</summary>
    /// <param name="speed">of all of them</param>
    /// <param name="big">times the original size</param>
    void Scatter(Vector3 at, Vector3 speed, int fragments, int embers, float spread = 30, int life = 150, float big = 1)
    {
        for (int i = 0; i < fragments; i++) Put(Fragment, at, (5 + Rand() * 4) * big, speed + Any() * spread, from: 41, life: (int)(life * (0.5f + Rand())), spin: Signed() * 0.3f);
        for (int i = 0; i < embers; i++) Put(Ember, at, (5 + Rand() * 4) * big, speed + Any() * spread, from: 11, life: (int)(life * (0.5f + Rand())));
    }

    // ---------------------------------------------------------------- every tick

    public void Tick(int now, Vector3 eye, Ship? shown)
    {
        for (int i = 0; i < _count;) if (Move(ref _sprites[i])) i++; else _sprites[i] = _sprites[--_count];
        TickPieces(eye);
        foreach (var w in _ships.Values)
        {
            var s = w.Ship;
            w.Hidden = !MissionView.Seen(s) || s.AmCloaked || s.CloakTimer > 0;
            float far = w.Pos.DistanceTo(eye);
            w.Near = far < Close || s == shown;
            bool before = w.Shown;
            w.Shown = !w.Hidden && (far < Reach || s == shown);
            if (!w.Shown || s.AtWarp) continue;
            // coming into view (or loaded): as if it had smoked all the time
            if (!before) for (int ago = 100; ago > 0; ago--) Smoke(w, now - ago, ago);
            Smoke(w, now, 0);
            Burn(w, now);
        }
    }

    /// <summary>0x482f80: plasma from an engine that has lost 30 % of its strength, fire from 60 % on. The exe forgets the right engine (its loop ends after
    /// one round) and stops when the engine is gone; here all sections smoke, two and three times as thick the worse it is, unless the ship
    /// stands still in its own cloud.</summary>
    /// <param name="ago">ticks since then: where the ship was and how far the smoke has come</param>
    void Smoke(Wear w, int now, int ago)
    {
        int every = Math.Max(1, (int)(350 / Math.Max(25, w.Ship.AbsoluteSpeed)));
        for (int i = 0; i < 4; i++)
        {
            float loss = w.Loss(i), r = w.Radius;
            int thick = loss < 0.6f || w.Ship.AbsoluteSpeed < 10 ? 1 : loss < 0.85f ? 2 : 3;
            if (loss <= 0.3f || (now + w.Ship.Id * 5 + i * 3) % Math.Max(1, every / thick) != 0) continue;
            bool fire = loss > 0.6f;
            var turn = w.Turn;
            foreach (var leak in Leaks(w, i))
            {
                // it keeps the ship's speed for a while and falls behind (0x48e320)
                int n = Put(fire ? 55 : 65, w.Pos - w.Vel * ago + turn * leak, r * (fire ? 0.05f + Rand() * 0.05f : 0.04f + Rand() * 0.03f), w.Vel + Any() * (fire ? 1 : 0.05f), w,
                    drag: 0.997f, drift: turn.Z * r * (fire ? 0.0025f : 0.0075f), light: 1.3f / (thick + 0.3f));
                for (int t = 0; n >= 0 && t < ago; t++) if (!Move(ref _sprites[n])) { _count--; break; }
            }
        }
    }

    void Burn(Wear w, int now)
    {
        var s = w.Ship;
        if (s.Dying || s.Wreck)
        {
            if ((now + s.Id) % 32 == 0)                  // 0x483430
            {
                Spark(w, 1, false, w.Kind);
                Spark(w, 3, true, w.Kind);
                Spark(w, 2, true, w.Kind);
            }
        }
        else if (w.Section >= 0)
        {
            // 0x483430: sparks at once, then ever more seldom, for seven seconds
            if (w.Loss(w.Section) == 1 || s.AmDocked) w.Section = -1;
            else if (w.Timer++ >= w.Wait)
            {
                w.Timer = 0;
                w.Wait += w.Longer;
                w.Longer += 0.01f;
                Spark(w, w.Section, false, w.Kind);
                if (w.Wait > 20) w.Section = -1;
            }
        }
        // not in the original: badly damaged sections go on sparking now and then, and something in them blows up
        for (int i = 0; i < 4; i++)
        {
            float loss = w.Loss(i);
            if (loss <= 0.66f) continue;
            if (Rand() < loss * 0.03f) Spark(w, i, loss == 1, 2);
            if (Rand() >= loss * 0.005f) continue;
            var at = Pick(Vertices(w.Mesh, i, loss == 1));
            float size = w.Radius * (0.06f + Rand() * 0.1f);
            Put(Blast, at, size, owner: w, rides: true);
            Lights.Add(w.Node, () => w.Node.ToGlobal(at * 1.1f), Lights.ColorOf(0x9952), 0.5f, size * 2, size * 12, 40);
            Scatter(w.Pos + w.Turn * at, w.Vel + w.Turn * at.Normalized() * 5, w.Near ? 3 : 1, w.Near ? 2 : 0, 8, 80);
        }
    }

    /// <summary>A flash at a random vertex of a section, 0x482a50.</summary>
    /// <param name="kind">by the weapon, 0x486510: 1 Klingon torpedo, 3 Breen weapon, 4 disabling beam, 2 the rest</param>
    void Spark(Wear w, int section, bool lost, int kind)
    {
        var (script, big, more) = (kind, section) switch
        {
            (1, _) => (Klingon[Random.Shared.Next(Klingon.Length)], 0.05f, 0.04f),
            (3, _) => (21, 0.06f, 0.03f),
            (4, _) => (147, 0.06f, 0.03f),
            (_, 0) => (20, 0.06f, 0.02f),
            (_, 1) => (Arcs[Random.Shared.Next(Arcs.Length)], 0.06f, 0.02f),
            _ => (19, 0.04f, 0.05f),
        };
        if (kind != 2 && w.Ship.ObjectType == 0x16) (big, more) = (0.004f, 0.003f);
        var at = Pick(Vertices(w.Mesh, section, lost));
        float size = w.Radius * (big + more * Rand());
        Put(script, at, size, owner: w, rides: true);
        if (Rand() < 0.25f) Put(Flashes[Random.Shared.Next(Flashes.Length)], at, size / 4, owner: w, rides: true);
    }

    // ---------------------------------------------------------------- events

    public void Show(SimEvent e)
    {
        var w = _ships[e.Ship!];
        switch (e.Type)
        {
            case SimEventType.HullHit:
                (w.Section, w.Timer, w.Wait, w.Longer) = (w.Ship.SectionHit, 0, 0, 0);
                w.Kind = (int?)e.Shot?.Def.Type switch { 0x13 => 4, 0x17 => 1, 0x2c => 3, _ => 2 };
                if (e.Shot != null && w.Shown) Impact(w, e.Shot, Coords.Position(MissionView.Entry(w.Ship, e.Shot)));
                break;
            case SimEventType.SectionDestroyed when w.Shown:
                int section = (int)e.Value;
                Break(w, section, false);
                Scatter(w.Pos + w.Turn * Middle(w, section), w.Vel, 10, 0);          // 0x406810, there from the middle of the ship
                break;
            case SimEventType.ShipExploded when w.Shown:
                // not in the original, where the ship is just gone: what was left of it flies apart
                for (int i = 0; i < 4; i++) if (i == 1 || !w.Ship.Sections[i].Destroyed) Break(w, i, true);
                Scatter(w.Pos, w.Vel, 20, 20);
                break;
            case SimEventType.ShipRespawned:
                w.Section = -1;
                w.Shown = false;
                for (int i = 0; i < _count;) if (_sprites[i].Owner == w) _sprites[i] = _sprites[--_count]; else i++;
                break;
        }
    }

    static Vector3 Middle(Wear w, int section)
    {
        var all = Vertices(w.Mesh, section, false);
        return all.Aggregate((a, b) => a + b) / all.Length;
    }

    /// <summary>A shot reaches the hull. The original throws the same five embers wherever a torpedo ends, on shields too, and nothing for beams.
    /// Here fragments leave the hull where the shot meets it, back towards the shooter.</summary>
    void Impact(Wear w, Shot shot, Vector3 pos)
    {
        var from = (Coords.Position(shot.Source.Pos) - pos).Normalized();
        var away = ((pos - w.Pos).Normalized() + from + Vector3.Up * 0.3f).Normalized();
        var (fragments, embers) = shot.IsBeam ? (3, 3) : (14, 10);
        if (!w.Near) (fragments, embers) = (fragments / 3, embers / 3);
        for (int i = 0; i < fragments + embers; i++)
            Scatter(pos, w.Vel + away * (2 + Rand() * 8), i < fragments ? 1 : 0, i < fragments ? 0 : 1, 8, shot.IsBeam ? 50 : 90, 1.7f);
    }

    // ---------------------------------------------------------------- wreck pieces

    /// <summary>The pieces of a section fly off, 0x4280d0: sideways for the engines, up for command and hull, 2 m per tick, turning by up to 0.75 degrees. There they
    /// stand still in space and vanish after 1.5 to 4.5 seconds; here they have the ship's speed and last longer.</summary>
    /// <param name="burst">the ship is gone: slowly in all directions, so that they stay around for a while</param>
    void Break(Wear w, int section, bool burst)
    {
        var turn = w.Turn;
        var side = section switch { 2 => -turn.X, 3 => turn.X, _ => Vector3.Up };    // 0x406810
        foreach (int id in ModelCatalog.Debris(w.Mesh, section))
        {
            var node = ModelFactory.Create(id);
            foreach (var m in node.GetChild(0).GetChildren().OfType<MeshInstance3D>()) m.VisibilityRangeEnd = ModelCatalog.Find(id)!.Value.Ranges[3];
            AddChild(node);
            var middle = node.Bounds.GetCenter();
            // most pieces are modelled around their middle and begin anywhere in the section, the others are where they belong
            var at = middle.Length() > 30 ? middle : Middle(w, section).Lerp(Pick(Vertices(w.Mesh, section, false)), 0.7f);
            _pieces.Add(new Piece
            {
                Node = node, Middle = middle, Pos = w.Pos + turn * at, Vel = burst ? w.Vel * 0.3f + Any() * 4 : w.Vel + (side + Any() * 1.15f) * 2, Turn = turn, Axis = (Any() + Vector3.Right * 0.01f).Normalized(),
                Spin = Mathf.DegToRad(0.2f + Rand() * 1.1f), Life = burst ? Random.Shared.Next(1200, 1800) : Random.Shared.Next(600, 960),
            });
        }
        while (_pieces.Count > MostPieces) Drop(0);
    }

    void Drop(int i) { _pieces[i].Node.QueueFree(); _pieces.RemoveAt(i); }

    void TickPieces(Vector3 eye)
    {
        for (int i = _pieces.Count - 1; i >= 0; i--)
        {
            var p = _pieces[i];
            if (++p.Age >= p.Life) { Drop(i); continue; }
            p.Pos += p.Vel;
            // 0x428320, there as long as the piece exists
            if (p.Age % 16 == 0 && p.Age < 270 && p.Pos.DistanceTo(eye) < Close) Scatter(p.Pos, p.Vel, 2, 0, 12, 60);
        }
    }

    // ---------------------------------------------------------------- every picture

    /// <param name="alpha">position of the picture between the last two ticks</param>
    public void Draw(float alpha)
    {
        const int fade = 90;
        foreach (var p in _pieces)
        {
            var turn = new Basis(p.Axis, (p.Age - 1 + alpha) * p.Spin) * p.Turn;
            p.Node.Transform = new Transform3D(turn, p.Pos - p.Vel * (1 - alpha) - turn * p.Middle);
            if (p.Life - p.Age < fade) p.Node.Opacity = (p.Life - p.Age) / (float)fade;
        }

        Array.Clear(_used);
        for (int i = 0; i < _count; i++)
        {
            ref var s = ref _sprites[i];
            int picture = s.Run.Picture[s.Age];
            if (picture < 0 || s.Owner is { Hidden: true, Ship.Dead: false }) continue;
            if (s.Rides && !s.Owner!.Node.Visible) continue;
            var (sheet, layer) = _art!.Pictures[picture];
            var pos = s.Rides ? s.Owner!.Node.Transform * s.Pos : s.Pos - (s.Vel + s.Drift) * (1 - alpha);
            float size = Math.Max(1, s.Size + s.Run.Grown[s.Age]);
            var b = _buffers[sheet];
            int o = _used[sheet]++ * 16;
            b[o] = b[o + 5] = b[o + 10] = size;
            (b[o + 3], b[o + 7], b[o + 11]) = (pos.X, pos.Y, pos.Z);
            (b[o + 12], b[o + 13], b[o + 14]) = (layer, s.Light * Math.Min(1, (s.End - s.Age) / 15f), s.Angle);
        }
        var shine = Effects.Shine(Colors.White);
        for (int i = 0; i < _sheets.Length; i++)
        {
            _art!.Sheets[i].SetShaderParameter("shine", new Vector3(shine.R, shine.G, shine.B));
            if (_used[i] > 0) _sheets[i].Buffer = _buffers[i];
            _sheets[i].VisibleInstanceCount = _used[i];
        }
    }
}
