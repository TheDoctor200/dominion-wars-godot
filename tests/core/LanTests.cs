using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using DW.Formats;
using DW.Net;
using DW.Sim;

/// <summary>LAN games over loopback, with a clock of their own.</summary>
static class LanTests
{
    /// <summary>The network needs real time.</summary>
    static void Breathe() { long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10000; while (Stopwatch.GetTimestamp() < until) Thread.Sleep(0); }
    static int port = 20000 + Environment.ProcessId % 5000;
    static int NextPort() => port++;      // not one of the system's: those can be reserved for UDP

    /// <summary>Between a player and the host: everything arrives late, sometimes much later, and in pieces.</summary>
    sealed class Wire : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly int host;
        readonly Random rnd;
        readonly double delay, jitter;
        readonly (Socket From, Socket To, Queue<(double At, byte[] Data)> Data)[] ways = new (Socket, Socket, Queue<(double, byte[])>)[2];
        readonly double[] last = new double[2];
        public bool Dead;
        public IPEndPoint Address => (IPEndPoint)listener.LocalEndpoint;
        public Wire(int host, double delay, double jitter, int seed) { (this.host, this.delay, this.jitter, rnd) = (host, delay, jitter, new Random(seed)); listener.Start(); }
        public void Poll(double now)
        {
            if (ways[0].From == null)
            {
                if (!listener.Pending()) return;
                Socket a = listener.AcceptSocket(), b = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                b.Connect(IPAddress.Loopback, host);
                a.NoDelay = b.NoDelay = true;
                (ways[0], ways[1]) = ((a, b, []), (b, a, []));
            }
            for (int w = 0; w < 2; w++)
            {
                var (from, to, data) = ways[w];
                try
                {
                    while (from.Available > 0)
                    {
                        var buffer = new byte[rnd.Next(1, 3000)];
                        int n = from.Receive(buffer);
                        last[w] = Math.Max(last[w], now + delay + rnd.NextDouble() * jitter + (rnd.Next(200) == 0 ? 0.5 : 0));
                        data.Enqueue((last[w], buffer[..n]));
                    }
                    while (!Dead && data.TryPeek(out var d) && d.At <= now) to.Send(data.Dequeue().Data);
                }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }
        }
        public void Cut() { foreach (var w in ways) w.From?.Dispose(); }
        public void Dispose() { Cut(); listener.Dispose(); }
    }

    sealed class World1(GameData d)
    {
        public readonly ShipData Ships = new(d);
        public readonly Dictionary<string, Pod> Pods = Pod.LoadAll(d.Missions);
        public readonly Roster Roster = new(d);
        public readonly Strings Text = d.Strings;
    }

    static LanShip[] Fleet(Roster r, int race, int money, Random rnd) => [.. Skirmish.BuyFleet(r, race, money, rnd).Select(f => new LanShip(f.Ship, f.Name, f.Captain, [.. f.Devices]))];

    /// <summary>What a player may click, and some of what no interface would send.</summary>
    static Command Any(Battle b, int team, Random rnd)
    {
        var own = b.World.Ships.Where(s => s.IsPlayer && s.TeamId == team && s.Alive).ToList();
        var some = own.Where(_ => rnd.Next(2) == 0).ToList();
        if (rnd.Next(10) == 0) some = b.World.Ships;                 // other people's too
        var t = b.World.Ships[rnd.Next(b.World.Ships.Count)];
        var foes = b.World.Ships.Where(s => s.Alive && b.World.IsEnemy(team, s.TeamId)).ToList();
        if (foes.Count > 0 && rnd.Next(2) == 0) t = foes[rnd.Next(foes.Count)];
        float x = t.Pos.X + rnd.Next(-9000, 9000), z = t.Pos.Z + rnd.Next(-9000, 9000);
        return rnd.Next(12) switch
        {
            0 or 1 or 2 => new(OrderCode.Attack, some, team, t.Id, -1),
            3 => new(OrderCode.MoveTo, some, team, x, 0, z),
            4 => new(CommandKind.Formation, team, OrderCode.None, x, 0, z, 0, [.. some.Take(20).Select(s => s.Id)]),
            5 => new(OrderCode.SetTransportTarget, some, team, t.Id),
            6 => new(OrderCode.SelectForTransport, some, team, 0, rnd.Next(5, 8), rnd.Next(-1, 4)),
            7 => new(OrderCode.SelectForRetrieval, some, team, 2, rnd.Next(4)),
            8 => new(OrderCode.Dock, some, team, t.Id),
            9 => new(OrderCode.UseDevice, some, team, rnd.Next(6)),
            _ => new((OrderCode)rnd.Next(1, 37), some, team, rnd.Next(5), rnd.Next(3), rnd.Next(3)),
        };
    }

    /// <summary>Three people and computers in every mode, two of them over a bad line: the battles stay the same to the last bit. One player's line is cut, later the host leaves.</summary>
    public static void MatchesStayTheSame(GameData d)
    {
        Lan.Loopback = true;
        var g = new World1(d);
        var lines = new string[Skirmish.Modes.Length / 2];
        for (int mode = 0; mode < lines.Length; mode++)            // one port at a time
        {
            Lan.Port = NextPort();
            var rnd = new Random(mode);
            using var host = LanSession.Host(d, g.Roster, g.Pods, "Ann", "Test");
            using var near = new Wire(Lan.Port, 0.001, 0.004, 1);
            using var far = new Wire(Lan.Port, 0.06, 0.12, 2);
            double now = 0;
            host.Setup.Mode = mode;
            host.Setup.Map = Skirmish.Modes[mode].Maps.Length - 1;
            host.Setup.Victory = Skirmish.Modes[mode].Options.Length - 1;
            host.Setup.Slots[1].State = host.Setup.Slots[2].State = SlotState.Human;
            for (int i = 3; i < 8; i++) (host.Setup.Slots[i].Race, host.Setup.Slots[i].Ships) = (i % 4, Skirmish.BuyShips(g.Roster, i % 4, 75000, rnd));
            host.Changed();
            LanSession[] all = [host, LanSession.Join(d, g.Roster, g.Pods, "Bob", near.Address), LanSession.Join(d, g.Roster, g.Pods, "Eve\n\x01[b]with a long name", far.Address)];
            void Frame() { now += 1 / 60.0; Breathe(); near.Poll(now); far.Poll(now); foreach (var s in all) s.Poll(now); }
            void Until(Func<bool> done, string what) { for (int i = 0; !done(); i++) { Check.That(i < 60000, $"mode {mode}: {what} never happens"); Frame(); } }
            Until(() => all.All(s => s.State == LanState.Lobby && s.Players.Count(p => p != null) == 3), "the lobby");
            Check.That(all[1].Me != all[2].Me && all.All(s => s.Players[all[2].Me]!.Name == "Eve[b]with a lon"), $"names {string.Join('|', all[0].Players.Select(p => p?.Name))}");
            foreach (var s in all) s.Choose((s.Me + 1) % 4, 0, true, Fleet(g.Roster, (s.Me + 1) % 4, 100000, rnd));
            Until(() => host.CanStart, "ready");
            all[2].Talk("hello");
            host.Start(mode + 5);
            Until(() => all.All(s => s.Started != null), "the start");
            Until(() => all.All(s => s.Chat.Exists(c => c.Text == "hello" && c.Slot == all[2].Me)), "the talk");
            var battles = all.Select((s, n) => s.Started!.Begin(d, g.Ships, g.Pods, i => n == 1 ? "x" : g.Text[i])).ToArray();     // languages differ
            for (int i = 0; i < 3; i++) all[i].Ticked(0, battles[i]);
            int[] ticks = new int[3];
            double[] time = new double[3];
            int length = 60 * 150, cut = 60 * 90;
            void Run(int until)
            {
                for (int frame = 0; Enumerable.Range(0, 3).Any(i => all[i].State == LanState.Battle && ticks[i] < until); frame++)
                {
                    Check.That(frame < 200000, $"mode {mode}: stuck at {string.Join(' ', ticks)}");
                    Frame();
                    for (int i = 0; i < 3; i++)
                    {
                        if (all[i].State != LanState.Battle) continue;
                        time[i] = Math.Min(time[i] + 1, 3);
                        for (; time[i] >= 1 && ticks[i] < until && all[i].Next(out var commands); time[i]--)
                        {
                            foreach (var c in commands) battles[i].Execute(c);
                            battles[i].Tick();
                            Check.That(battles[i].Scripts.LastError == null, $"mode {mode}: {battles[i].Scripts.LastError}");
                            all[i].Ticked(++ticks[i], battles[i]);
                        }
                        if (rnd.Next(10) == 0) all[i].Send(Any(battles[i], all[i].Me, rnd));
                    }
                }
            }
            void Same(params int[] who)
            {
                var sums = who.Select(i => battles[i].Checksum()).Distinct().Count();
                Check.That(all.All(s => s.End != LanEnd.Desync) && sums == 1 && who.All(i => ticks[i] == ticks[0]), $"mode {mode}: {sums} different battles at {string.Join(' ', ticks)}, {string.Join(' ', all.Select(s => s.End))}");
                // without the names, which are in the player's language
                var saves = who.Where(i => i != 1).Select(i => BattleSave.Save(battles[i], g.Ships, g.Pods)).ToArray();
                Check.That(saves.All(s => s.AsSpan().SequenceEqual(saves[0])), $"mode {mode}: the battles differ in what the checksum doesn't cover");
            }
            Run(cut);
            Same(0, 1, 2);
            int left = all[1].Me;
            near.Cut();
            Until(() => host.Players[left] == null, "the cut");
            Run(length);
            Same(0, 2);
            Check.That(!battles[2].IsHuman(left) && battles[2].World.Ships.All(s => !(s.IsPlayer && s.TeamId == left)) && all[1].State == LanState.Over, $"mode {mode}: the player who left is still there");
            // the far line hangs: the host waits, may drop the player, and goes on
            far.Dead = true;
            Until(() => { if (host.Next(out var c)) { foreach (var x in c) battles[0].Execute(x); battles[0].Tick(); host.Ticked(++ticks[0], battles[0]); } return host.WaitingFor == 1 << all[2].Me; }, "the wait");
            host.Drop();
            Check.That(host.Players[all[2].Me] != null, "dropped too early");
            Until(() => host.DropIn == 0, "the drop");
            host.Drop();
            Check.That(host.Next(out _) && host.Players[all[2].Me] == null, "the host doesn't go on");
            Until(() => all[2].State == LanState.Over, "the end for the dropped player");
            lines[mode] = $"     {battles[0].Layout.LayoutName}: {length / 60} s, {battles[0].World.Ships.Count(s => s.Alive)}/{battles[0].World.Ships.Count} ships left, points {(battles[0].Scores == null ? "-" : string.Join(' ', battles[0].Scores!))}, client ended with {all[2].End}";
        }
        foreach (var l in lines) Console.WriteLine(l);
    }

    /// <summary>A simulation that went another way is noticed within a second and ends the game for all.</summary>
    public static void DifferencesEndTheGame(GameData d)
    {
        var g = new World1(d);
        var (host, client, frame) = Pair(d, g);
        using var h = host; using var c = client;
        host.Setup.Slots[2].Ships = Skirmish.BuyShips(g.Roster, 2, 75000, new Random(1));
        foreach (var s in new[] { host, client }) s.Choose(0, 0, true, Fleet(g.Roster, 0, 75000, new Random(1)));
        for (int i = 0; i < 5000 && !host.CanStart; i++) frame();
        host.Start(1);
        for (int i = 0; i < 5000 && client.Started == null; i++) frame();
        var all = new[] { host, client };
        var battles = all.Select(s => s.Started!.Begin(d, g.Ships, g.Pods, i => "")).ToArray();
        int[] ticks = [0, 0];
        for (int i = 0; i < 2; i++) all[i].Ticked(0, battles[i]);
        for (int i = 0; i < 20000 && client.State == LanState.Battle; i++)
        {
            frame();
            for (int k = 0; k < 2; k++) if (all[k].Next(out _)) { battles[k].Tick(); all[k].Ticked(++ticks[k], battles[k]); }
            if (ticks[1] == 200) battles[1].World.Ships[3].Pos.X += 0.1f;
        }
        Check.That(host.End == LanEnd.Desync && client.End == LanEnd.Desync && ticks[1] < 400, $"{host.End} {client.End} at {ticks[1]}");
    }

    static (LanSession Host, LanSession Client, Action Frame) Pair(GameData d, World1 g)
    {
        Lan.Loopback = true;
        Lan.Port = NextPort();
        var host = LanSession.Host(d, g.Roster, g.Pods, "Ann", "Test");
        host.Setup.Slots[1].State = SlotState.Human;
        host.Changed();
        var client = LanSession.Join(d, g.Roster, g.Pods, "Bob", new(IPAddress.Loopback, Lan.Port));
        double now = 0;
        void Frame() { now += 1 / 60.0; Breathe(); host.Poll(now); client.Poll(now); }
        for (int i = 0; i < 5000 && client.State != LanState.Lobby; i++) Frame();
        Check.That(client.State == LanState.Lobby && client.Me == 1, $"not in the lobby: {client.State} {client.End}");
        return (host, client, Frame);
    }

    public static void GamesAreFound(GameData d)
    {
        var g = new World1(d);
        var (host, client, frame) = Pair(d, g);
        using (client)
        using (host)
        using (var finder = new LanFinder(d, g.Pods))
        {
            for (int i = 0; i < 300 && finder.Games.Count == 0; i++) { frame(); finder.Poll(i / 60.0); Thread.Sleep(1); }
            Check.That(finder.Games is [{ Name: "Test", Players: 2, MaxPlayers: 2, Problem: LanEnd.Full } one] && one.Address.Port == Lan.Port, $"found: {string.Join(' ', finder.Games)}");
            // the third doesn't get in
            using var third = LanSession.Join(d, g.Roster, g.Pods, "Cat", finder.Games[0].Address);
            for (int i = 0; i < 5000 && third.State != LanState.Over; i++) { frame(); third.Poll(i / 60.0); }
            Check.That(third.End == LanEnd.Full, $"third: {third.End}");
            client.Dispose();
            for (int i = 0; i < 5000 && host.Players[1] != null; i++) frame();
            Check.That(host.Players[1] == null && host.Chat.Exists(c => c.Text.Contains("Bob")), "the player who left is still in the lobby");
        }
        Check.That(new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "172.31.9.9", "192.168.1.1", "169.254.3.4" }.All(a => Lan.IsLocal(IPAddress.Parse(a))), "own addresses");
        Check.That(!new[] { "8.8.8.8", "172.15.0.1", "172.32.0.1", "192.169.1.1", "11.0.0.1", "169.253.0.1", "0.0.0.0", "255.255.255.255", "224.0.0.1", "::1", "fe80::1" }.Any(a => Lan.IsLocal(IPAddress.Parse(a))), "foreign addresses");
        using var outside = LanSession.Join(d, g.Roster, g.Pods, "Bob", new(IPAddress.Parse("192.0.2.1"), 1));
        Check.That(outside.End == LanEnd.NoAnswer, "a foreign address is called");
    }

    /// <summary>Random bytes, cut and changed messages, at every stage: the sender is thrown out, everybody else plays on.</summary>
    public static void GarbageIsRefused(GameData d)
    {
        var g = new World1(d);
        var (host, client, frame) = Pair(d, g);
        using var h = host; using var c = client;
        host.Setup.Slots[2].State = host.Setup.Slots[3].State = SlotState.Human;
        host.Changed();
        var rnd = new Random(7);
        byte[] Framed(byte[] b) => [(byte)b.Length, (byte)(b.Length >> 8), .. b];
        byte[] hello = [1, .. BitConverter.GetBytes(0x4c4c5744u), .. BitConverter.GetBytes(Lan.Protocol), .. Lan.Build, .. Lan.DataHash(d, g.Pods), 3, (byte)'E', (byte)'v', (byte)'e'];
        var fleet = Fleet(g.Roster, 0, 100000, rnd);
        byte[] choice = [2, 0, 1, 1, (byte)fleet.Length, .. fleet.SelectMany(s => (byte[])[.. U(s.Class), .. U(s.Name), .. U(s.Captain), (byte)s.Devices.Length, .. s.Devices.SelectMany(U)])];
        byte[] order = [4, 1, 0, 2, (byte)OrderCode.MoveTo, .. BitConverter.GetBytes(5f), .. BitConverter.GetBytes(5f), .. BitConverter.GetBytes(5f), .. BitConverter.GetBytes(5f), 1, 7, 0];
        byte[] chat = [3, 2, (byte)'h', (byte)'i'], ack = [5, 0, 0, 0, 0, 0], ping = [6];
        byte[] Change(byte[] b) { b = [.. b]; for (int n = rnd.Next(1, 4); n > 0; n--) b[rnd.Next(b.Length)] = (byte)rnd.Next(256); return b; }
        byte[][] good = [choice, order, chat, ack, ping];
        int refused = 0, thrown = 0, kept = 0;
        for (int i = 0; i < 600; i++)
        {
            byte[] bytes = (i % 6) switch
            {
                0 => Junk(rnd.Next(1, 5000)),
                1 => Framed(hello[..rnd.Next(1, hello.Length)]),
                2 => Framed(Change(hello)),
                3 => [.. Framed(hello), .. Framed(Change(good[rnd.Next(good.Length)]))],
                4 => [.. Framed(hello), .. Framed(good[rnd.Next(good.Length)] is var m ? m[..rnd.Next(1, m.Length + 1)] : [])],
                _ => [.. Framed(hello), .. Framed([(byte)rnd.Next(1, 24), .. Junk(rnd.Next(300))])],
            };
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            s.Connect(IPAddress.Loopback, Lan.Port);
            s.Send(bytes);
            bool gone = false;
            for (int f = 0; f < 100 && !gone; f++) { frame(); gone = s.Poll(0, SelectMode.SelectRead) && Drain(s); }
            if (gone) thrown++; else kept++;
            s.Dispose();
            for (int f = 0; f < 2000 && host.Players[2] != null; f++) { frame(); }
            Check.That(host.State == LanState.Lobby && client.State == LanState.Lobby && host.Players[1]?.Name == "Bob" && host.Players[2] == null, $"round {i}: {host.State} {client.State} {client.End}");
        }
        Check.That(thrown > 200, $"only {thrown} of 600 thrown out");

        // the other way round: a host that talks nonsense only loses its player
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        byte[] welcome = [17, 1];
        for (int i = 0; i < 300; i++)
        {
            using var p = LanSession.Join(d, g.Roster, g.Pods, "Bob", (IPEndPoint)listener.LocalEndpoint);
            using var s = listener.AcceptSocket();
            s.Send(i % 3 == 0 ? Junk(rnd.Next(1, 5000)) : i % 3 == 1 ? [.. Framed(welcome), .. Framed([(byte)rnd.Next(16, 24), .. Junk(rnd.Next(400))])] : [.. Framed(welcome), .. Framed(Junk(rnd.Next(1, 40)))]);
            if (i % 2 == 0) s.Shutdown(SocketShutdown.Send);
            for (double t = 0; t < 40 && p.State != LanState.Over; t += 0.1) p.Poll(t);
            Check.That(p.State == LanState.Over, $"client round {i}: {p.State}");
            refused++;
        }
        Console.WriteLine($"     host: {thrown} thrown out, {kept} harmless; client: {refused}");

        byte[] Junk(int n) { var b = new byte[n]; rnd.NextBytes(b); return b; }
        byte[] U(int x) => BitConverter.GetBytes((ushort)x);
        bool Drain(Socket s) { var b = new byte[4096]; try { int n; while (s.Available > 0) s.Receive(b); if (!s.Poll(0, SelectMode.SelectRead)) return false; n = s.Receive(b); return n == 0; } catch (SocketException) { return true; } }
    }
}
