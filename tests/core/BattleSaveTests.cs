using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DW.Formats;
using DW.Sim;

static class BattleSaveTests
{
    /// <summary>A battle that was saved and loaded goes on exactly like the one that was not.</summary>
    public static void LoadedBattlesGoOnTheSame(GameData d)
    {
        var ships = new ShipData(d);
        var pods = Pod.LoadAll(d.Missions);
        var text = d.Strings;
        // F1, F6 (a shared platform id), F10 (planet), D11, D18 (docks), D20 (planet), free for all, conquest; seconds before and after
        var cases = new[] { (0, 60, 120), (5, 90, 60), (9, 60, 90), (10, 150, 60), (17, 120, 60), (19, 60, 90), (20, 120, 60), (24, 60, 60) };
        var lines = new string[cases.Length];
        System.Threading.Tasks.Parallel.For(0, cases.Length, new() { MaxDegreeOfParallelism = 4 }, i =>
        {
            var (entry, before, after) = cases[i];
            var b = BattleTests.Start(d, ships, pods, text, entry, entry < 20, [.. Enumerable.Repeat(ships.Class(entry < 10 ? "Galaxy" : "Galor").Index, 6)]);
            // the last missions: people on their way to the planet
            bool landing = entry is 9 or 19;
            var ground = landing ? b.World.ShipById(entry == 9 ? 44 : 45) : null;
            Run(b, before * 60 - 1);             // between two orders of the player
            // into a fight, if there is one
            for (int t = 0; t < 60 * 60 * 5 && b.World.Shots.Count < 2; t++) Run(b, 1);
            if (landing)
            {
                b.Fleet[0].Pos = ground!.Pos + new System.Numerics.Vector3(ground.Class.Radius + 3000, 0, 0);
                b.Fleet[0].BeamOver(ground, CompType.SecurityCrew, 3);
                for (int t = 0; t < 600 && ground.CrewCount(0) == 0; t++) b.Tick();
                Check.That(ground.CrewCount(0) > 0, $"{b.Layout.LayoutName}: nobody landed");
            }
            b.Fleet.Find(s => s.Alive)?.MoveTo(new(510000, World.Center, 505000));     // an order in the queue
            var clock = Stopwatch.StartNew();
            var file = BattleSave.Save(b, ships, pods);
            long save = clock.ElapsedMilliseconds;
            clock.Restart();
            var c = BattleSave.Load(file, ships, pods);
            long load = clock.ElapsedMilliseconds;
            Same(b, c, "after loading");
            int shots = b.World.Shots.Count, tick = b.World.TickCount;
            for (int s = 0; s < after; s++)
            {
                Run(b, 60); Run(c, 60);
                Same(b, c, $"{s + 1} s later");
            }
            Check.That(b.World.TickCount == tick + after * 60, "time stands still");
            Check.That(save < 2000 && load < 2000, $"slow: {save} / {load} ms");
            lines[i] = $"     {b.Layout.LayoutName,-12} saved at {tick / 60} s with {shots} shots, {b.World.Ships.Count} ships: {file.Length / 1024} KB, save {save} ms, load {load} ms";

            void Same(Battle x, Battle y, string when)
            {
                string at = $"{b.Layout.LayoutName} {when}: ";
                Check.That(x.World.Ships.Count == y.World.Ships.Count && x.Objectives.SequenceEqual(y.Objectives) && x.Status == y.Status, at + "objectives");
                foreach (var (p, q) in x.World.Ships.Zip(y.World.Ships))
                {
                    Check.That(p.Pos == q.Pos && p.Yaw == q.Yaw && p.HullIntegrity.Equals(q.HullIntegrity) && p.ShieldFore == q.ShieldFore && p.TargetId == q.TargetId, $"{at}{p}");
                    Check.That(x.Scripts.Brain(p.Id)!.Cells.AsSpan().SequenceEqual(y.Scripts.Brain(q.Id)!.Cells), $"{at}script of {p}");
                }
                // and everything else
                Check.That(BattleSave.Save(x, ships, pods).AsSpan().SequenceEqual(BattleSave.Save(y, ships, pods)), at + "state differs");
            }
        });
        foreach (var l in lines) Console.WriteLine(l);

        static void Run(Battle b, int ticks)
        {
            for (int t = 0; t < ticks; t++) { if (b.World.TickCount % 60 == 30) BattleTests.Play(b); b.Tick(); }
        }
    }

    /// <summary>Damaged files are refused with one kind of exception, also when their checksum is right.</summary>
    public static void DamagedBattlesAreRefused(GameData d)
    {
        var ships = new ShipData(d);
        var pods = Pod.LoadAll(d.Missions);
        var b = BattleTests.Start(d, ships, pods, d.Strings, 0, true, [ships.Class("Galaxy").Index]);
        for (int i = 0; i < 600; i++) b.Tick();
        var file = BattleSave.Save(b, ships, pods);
        BattleSave.Load(file, ships, pods);
        Refused([], "empty");
        Refused(file[..50], "header only");
        Refused(file[..(file.Length / 2)], "half");
        Refused(file[..^1], "one byte short");
        Refused([.. file, 0], "one byte more");
        foreach (int at in new[] { 0, 10, 40, 68, file.Length / 2, file.Length - 1 }) { var f = file.ToArray(); f[at] ^= 1; Refused(f, $"byte {at}"); }

        // somebody who knows the format: contents changed, checksum made to fit
        byte[] plain;
        using (var z = new System.IO.Compression.DeflateStream(new MemoryStream(file[68..]), System.IO.Compression.CompressionMode.Decompress))
        using (var m = new MemoryStream()) { z.CopyTo(m); plain = m.ToArray(); }
        Refused(Forge(p => p[..^4]), "forged, short");
        Refused(Forge(p => { p[3] = 0x7f; return p; }), "forged, object count");
        Refused(Forge(p => { p[4] = p[5] = 0xff; return p; }), "forged, type");
        var rnd = new Random(5);
        int refused = 0;
        for (int i = 0; i < 60; i++)
        {
            var f = Forge(p => { for (int k = 0; k < 20; k++) p[rnd.Next(p.Length)] = (byte)rnd.Next(256); return p; });
            // changed numbers may make a playable battle; anything but InvalidDataException is a crash
            try { BattleSave.Load(f, ships, pods); } catch (InvalidDataException) { refused++; }
        }
        Console.WriteLine($"     {refused} of 60 forged files refused");

        byte[] Forge(Func<byte[], byte[]> change)
        {
            using var m = new MemoryStream();
            using (var z = new System.IO.Compression.DeflateStream(m, System.IO.Compression.CompressionLevel.Fastest)) z.Write(change(plain.ToArray()));
            var rest = m.ToArray();
            return [.. file[..36], .. SHA256.HashData(rest), .. rest];
        }
        void Refused(byte[] f, string what)
        {
            try { BattleSave.Load(f, ships, pods); } catch (InvalidDataException) { return; }
            throw new Exception($"{what}: accepted");
        }
    }
}
