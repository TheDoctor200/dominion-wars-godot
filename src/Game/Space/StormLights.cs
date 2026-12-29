using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Space;

/// <summary>Lightning inside nebula panels (0x45ccf0): a bright spot wanders over the vertices and fades to a quarter of the
/// brightness. All panels of one kind share their mesh and flash together, as in the original.</summary>
partial class StormLights : Node
{
    // mesh id -> longest pause, longest run, fading per tick
    static readonly Dictionary<int, (int Pause, int Run, int Fade)> Kinds = new()
    {
        [37] = (2, 10, 16), [35] = (4, 5, 12), [36] = (2, 8, 10), [574] = (24, 2, 3), [577] = (20, 3, 2), [581] = (4, 20, 8),
        [572] = (24, 2, 3), [586] = (24, 2, 3), [589] = (2, 10, 16), [590] = (4, 6, 12), [594] = (1, 16, 24), [595] = (2, 12, 18),
    };

    sealed class Panel
    {
        public required ArrayMesh Mesh;
        public required (int Pause, int Run, int Fade) Kind;
        public required byte[] Level;
        public required byte[] Data;   // attribute buffer: rgba8, 2 floats uv
        public int Pause, Run, Spot;
    }

    readonly Dictionary<int, Panel> _panels = [];
    float _time;

    public void Watch(int meshId)
    {
        if (_panels.ContainsKey(meshId) || !Kinds.TryGetValue(meshId, out var kind)) return;
        int handle = ModelCatalog.Find(meshId)!.Value.Handle;
        var uvs = ModelFactory.Load(handle).Parts()[0].Uvs;
        var data = new byte[uvs.Length * 12];
        for (int i = 0; i < uvs.Length; i++)
        {
            BitConverter.TryWriteBytes(data.AsSpan(i * 12 + 4), uvs[i].X);
            BitConverter.TryWriteBytes(data.AsSpan(i * 12 + 8), uvs[i].Y);
            data[i * 12 + 3] = 255;
        }
        _panels[meshId] = new Panel { Mesh = ModelFactory.PartMesh(handle, 0, 0), Kind = kind, Level = Enumerable.Repeat((byte)255, uvs.Length).ToArray(), Data = data };
    }

    public override void _Process(double delta)
    {
        _time += (float)delta * Effects.TickRate;
        if (_time < 1) return;
        for (; _time >= 1; _time--)
            foreach (var p in _panels.Values) Tick(p);
        foreach (var p in _panels.Values)
        {
            for (int i = 0; i < p.Level.Length; i++) p.Data[i * 12] = p.Data[i * 12 + 1] = p.Data[i * 12 + 2] = p.Level[i];
            for (int s = 0; s < p.Mesh.GetSurfaceCount(); s++) p.Mesh.SurfaceUpdateAttributeRegion(s, 0, p.Data);
        }
    }

    static void Tick(Panel p)
    {
        var rnd = Random.Shared;
        if (p.Run > 0)
        {
            p.Level[p.Spot] = 255;
            p.Spot = Math.Clamp(p.Spot + rnd.Next(2) - rnd.Next(2), 0, p.Level.Length - 1);
            p.Run--;
        }
        else if (p.Pause > 0) p.Pause--;
        else (p.Pause, p.Run, p.Spot) = (rnd.Next(p.Kind.Pause), rnd.Next(p.Kind.Run) + 1, rnd.Next(p.Level.Length - 1));
        for (int i = 0; i < p.Level.Length; i++) p.Level[i] = (byte)Math.Max(p.Level[i] - p.Kind.Fade, 0x40);
    }
}
