using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DW.Formats;
using DW.Game.Space;
using DW.Sim;
using Godot;

namespace DW.Game;

/// <summary>Loads everything a mission can show before it starts, so that nothing is read, built or compiled at its first use in the middle of a fight.
/// No script creates ships during a mission: those that turn up later are in the battle from the start, hidden.
/// A new effect: add its pictures to <see cref="Effects.Pictures"/> and, if its material differs from all others, one to <see cref="Samples"/>.</summary>
static class Preload
{
    /// <summary>Archive and decoding on other threads, then meshes, materials and textures here, a little in every frame.</summary>
    /// <param name="progress">gets 0..1</param>
    public static async Task Run(SceneTree tree, Battle battle, Action<float> progress)
    {
        var ships = battle.World.Ships.Select(s => ModelCatalog.MeshOfShipType(s.ObjectType)).Distinct().Select(ModelCatalog.Find).OfType<ModelCatalog.Entry>().ToArray();
        var overlays = ships.SelectMany(e => ModelCatalog.Overlays(e.MeshId) is var (glows, lights) ? glows.Concat(lights) : []);
        int[] wrecks = [.. ships.SelectMany(e => Enumerable.Range(0, 4).SelectMany(i => ModelCatalog.Debris(e.MeshId, i))).Distinct()];
        var bodies = battle.World.Objects.Select(o => ModelCatalog.Find(o.MeshId)).OfType<ModelCatalog.Entry>().Select(e => e.Handle);
        var sky = new[] { 75 + battle.Layout.UniBall, 86 + battle.Layout.UniParallax }.Select(SpaceEnvironment.SkyModel).Where(h => h >= 0);
        int[] models = [.. ships.Select(e => e.Handle).Concat(overlays).Concat(wrecks.Select(ModelCatalog.Find).OfType<ModelCatalog.Entry>().Select(e => e.Handle)).Concat(bodies).Concat(sky).Distinct().Where(h => !ModelFactory.Has(h))];
        int[] effects = [.. Effects.Pictures().Concat(battle.World.Objects.Any(o => o.Kind == MapObjectKind.Nebula) ? Effects.Haze() : []).Distinct()];

        var parsed = new ConcurrentDictionary<int, Model>();
        var decoded = new ConcurrentDictionary<MaterialDef, (Picture, byte[], bool)>();
        int done = 0, all = 0;
        // no Godot objects in there: the engine crashes if the player quits while other threads make some
        var reading = Task.Run(() =>
        {
            Parallel.ForEach(models, h => parsed[h] = Model.Parse(Main.Data.Art.Read((uint)h << 16)));
            var names = parsed.SelectMany(m => m.Value.Materials.Select(x => x.Texture).OfType<string>().Distinct().Select(t => ModelFactory.FindTexture(t, m.Key))).OfType<MaterialDef>();
            MaterialDef[] pictures = [.. names.Concat(effects.Select(h => MaterialDef.Parse(Main.Data.Art.Read((uint)h << 16)))).Distinct().Where(m => !Textures.Has(m))];
            all = pictures.Length;
            Parallel.ForEach(pictures, m => { decoded[m] = m.Decode(Main.Data.Art); Interlocked.Increment(ref done); });
        });
        while (!reading.IsCompleted) { progress(0.4f * done / Math.Max(all, 1)); await Frame(tree); }
        await reading;

        foreach (var (h, m) in parsed) ModelFactory.Add(h, m);
        List<Action> work = [.. decoded.Select(d => (Action)(() => Textures.Add(d.Key, d.Value))), .. effects.Select(h => (Action)(() => ModelFactory.Texture(h)))];
        foreach (var e in ships)
            foreach (var (state, part) in from state in Enumerable.Range(0, 4) from part in Enumerable.Range(0, 4) select (state, part))
                work.Add(() =>
                {
                    var mesh = ModelFactory.PartMesh(e.Handle, state, part);
                    if (state >= 2) Embers.SpotOf(mesh);
                });
        work.AddRange(ships.Select(e => (Action)(() => Damage.Prepare(e.MeshId))));
        work.AddRange(wrecks.Select(id => (Action)(() => ModelFactory.Create(id).Free())));
        work.AddRange(Effects.LightSources().Select(h => (Action)(() => Lights.ColorOf(h))));
        long since = Stopwatch.GetTimestamp();
        for (int i = 0; i < work.Count; i++)
        {
            work[i]();
            if (Stopwatch.GetElapsedTime(since).TotalMilliseconds < 25) continue;
            progress(0.4f + 0.6f * i / work.Count);
            await Frame(tree);
            since = Stopwatch.GetTimestamp();
        }
    }

    public static async Task Frame(SceneTree tree) => await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

    /// <summary>One of each kind of material that is not in the first picture of a mission anyway. Drawn once, unseen, they make the driver build
    /// their shaders, which takes 20 to 50 ms each the first time.</summary>
    public static Node3D Samples(Battle battle)
    {
        var all = new Node3D();
        all.AddChild(Effects.Explode(Explosion.Impact, 10));         // sprite and light
        all.AddChild(Damage.Sample());
        all.AddChild(Effects.Beam(0x18, Vector3.Zero, Vector3.One));
        all.AddChild(new TransportEffect(Race.Federation, 10));
        all.AddChild(Effects.Shockwave(0)!);
        all.AddChild(Effects.Shockwave(1)!);
        if (battle.World.Ships.FirstOrDefault(s => ModelCatalog.Find(ModelCatalog.MeshOfShipType(s.ObjectType)) != null) is not { } ship) return all;
        foreach (float opacity in new[] { 1, 0.4f })                 // wrecked with holes and embers, cloaked
        {
            var node = ModelFactory.Create(ModelCatalog.MeshOfShipType(ship.ObjectType));
            for (int i = 0; i < 4; i++) node.SetPart((ShipPart)i, 3);
            if (opacity < 1) node.Opacity = opacity;
            all.AddChild(node);
            if (opacity == 1) Effects.ShieldHit(node, ship.Class, false, Vector3.Back * 1000, Vector3.Zero, 1);
        }
        return all;
    }
}
