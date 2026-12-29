using System;
using System.Collections.Generic;
using Godot;

namespace DW.Game.Space;

/// <summary>A camera-facing additive sprite driven by one of the original effect programs (interpreter 0x48e710).
/// Frees itself when the program ends; looping ones (projectiles) live until the owner frees them.</summary>
public partial class SpriteEffect : Node3D
{
    static readonly QuadMesh Quad = new() { Size = new Vector2(2, 2) };
    readonly StandardMaterial3D _material = Effects.Additive();
    readonly MeshInstance3D _sprite;
    readonly float _parentSize;
    int[] _code;
    int _pc, _op, _delay, _timer, _frame, _end, _wait, _loopStart, _loops, _growth, _growEvery, _growTimer;
    float _size, _target, _time;
    Num _velocity;
    internal int Picture => _frame;

    readonly record struct Num(float X, float Y, float Z);

    public SpriteEffect() : this(7, 100) { }

    /// <param name="script">program number, 0..147</param>
    /// <param name="size">half the edge of the sprite in metres; some programs set their own</param>
    /// <param name="parentSize">radius of the ship it happens on, scales the offsets inside big explosions</param>
    public SpriteEffect(int script, float size, float parentSize = 0)
    {
        _code = Main.Data.Strings.Effects.Get(script);
        (_size, _parentSize) = (size, parentSize > 0 ? parentSize : size);
        _material.BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled;
        _material.BillboardKeepScale = true;
        _sprite = new MeshInstance3D { Mesh = Quad, MaterialOverride = _material, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_sprite);
    }

    public override void _Ready() => Tick();   // the original runs the first step when it spawns the effect

    public override void _Process(double delta)
    {
        for (_time += (float)delta * Effects.TickRate; _time >= 1 && !IsQueuedForDeletion(); _time--) Tick();
    }

    /// <summary>A program played to its end at once: picture (0 = none yet) and growth in metres at every tick.</summary>
    internal static (int[] Pictures, float[] Grown) Record(int script)
    {
        const float size = 1000;             // large enough never to shrink to nothing
        var e = new SpriteEffect(script, size);
        List<int> pictures = [];
        List<float> grown = [];
        for (e.Tick(); !e.IsQueuedForDeletion(); e.Tick()) { pictures.Add(e._frame); grown.Add(e._size - size); }
        return ([.. pictures], [.. grown]);
    }

    void Tick()
    {
        while (!Step()) { }
        _sprite.Scale = Vector3.One * Math.Max(_size, 0.01f);
        Position += new Vector3(_velocity.X, _velocity.Y, -_velocity.Z);
    }

    void Show(int handle)
    {
        _frame = handle;
        _material.AlbedoTexture = ModelFactory.Texture(handle);
        _sprite.Visible = true;
    }

    /// <summary>Runs one instruction; true ends this tick.</summary>
    bool Step()
    {
        switch (_op)   // an instruction that lasts several ticks
        {
            case -4:
                if (_timer++ < _delay) return true;
                _timer = 0;
                int next = _frame + (_end >= _frame ? 1 : -1);
                if (_end >= _frame ? next >= _end - 1 : next <= _end) _op = 0;
                Show(next);
                // the last pictures of a fire are two shades above black, blown up to a ship's size they are visible blocks
                if (_pc < _code.Length && _code[_pc] == -8) _material.AlbedoColor = _material.AlbedoColor with { A = Math.Min(1, Math.Abs(_end - next) / 12f) };
                return true;
            case -14:
                if (_growTimer++ < _growEvery) return true;
                _growTimer = 0;
                _size += _growth;
                if (_growth < 0 ? _size <= _target : _size >= _target) (_size, _op) = (_target, 0);
                return true;
            case -18:
                if (_wait-- == 0) _op = 0;
                return true;
        }
        if (_pc >= _code.Length) return true;
        int A(int i) => _code[_pc + i];
        int op = _code[_pc++];
        switch (op)
        {
            case -1: _delay = A(0); _timer = 0; _pc += 1; return false;                       // ticks each frame stays, minus one
            case -2: Show(A(0)); _pc += 1; return true;
            case -3: Show(Random(A(0), A(1))); _pc += 2; return true;
            case -4: Show(A(0)); _end = A(0) + A(1); _timer = 0; _op = -4; _pc += 2; return true;   // sequence, negative count = backwards
            case -5: _loops = A(0); _loopStart = _pc += 1; return false;                      // -1 = forever
            case -6:
                if (_loops == 0) return true;
                if (_loops > 0) _loops--;
                _pc = _loopStart;
                return false;
            case -7: _code = Main.Data.Strings.Effects.Get(A(0)); _pc = 0; return false;
            case -8: QueueFree(); return true;
            case -9: _pc += 3; return false;   // absolute screen position of a fullscreen test effect (0), unused in the game
            case -11: _velocity = new Num(A(0), A(1), A(2)); _pc += 3; return false;
            case -12: _size = A(0); _pc += 1; return false;
            case -13: _size = Random(A(0), A(1)); _pc += 2; return false;
            case -14: Grow(A(2)); return false;
            case -16: _pc += 1; return false;   // draw flags: 0xe = additive billboard everywhere that matters
            case -18: _wait = A(0); _op = -18; _pc += 1; return true;
            case -19: _wait = Random(A(0), A(1)); _op = -18; _pc += 2; return true;
            case -20: _pc = _code.Length; return true;   // keeps the last frame
            case -21: _loops = Random(A(0), A(1)); _loopStart = _pc += 2; return false;
            case -23: _pc += 2; return false;            // tells the game script which half of the wormhole is showing
            case -24: Grow(Math.Max(1, _size + A(0) * A(2))); return false;   // that many steps
            case -25:
                if (Effects.Shockwave(A(0), A(1) < 0 ? 0 : A(1) * _parentSize, A(2), A(4)) is { } wave)
                {
                    wave.Position = Position;
                    GetParent().CallDeferred(Node.MethodName.AddChild, wave);
                }
                _pc += 6;
                return false;
            case -26: return false;                      // ride along with the parent: make the effect a child of the ship
            case -27: _sprite.Position = new Vector3(A(0), A(1), -A(2)) * (_parentSize * 0.0001f); _pc += 3; return false;
            default: throw new InvalidOperationException($"effect opcode {op}");
        }

        void Grow(float target)
        {
            (_growth, _growEvery, _target, _growTimer, _op) = (A(0), A(1), target, 0, -14);
            _pc += 3;
        }
    }

    static int Random(int a, int b) => System.Random.Shared.Next(a, b + 1);
}
