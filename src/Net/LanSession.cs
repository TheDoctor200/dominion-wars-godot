using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using DW.Formats;
using DW.Sim;

namespace DW.Net;

/// <summary>A ship a player has bought: class, string id of the name, captain and devices of the <see cref="Roster"/>.</summary>
public sealed record LanShip(int Class, int Name, int Captain, int[] Devices)
{
    public const int MaxDevices = 128;
}

/// <summary>A human player in the lobby. The slot is the team.</summary>
public sealed class LanPlayer
{
    public string Name = "";
    public bool Ready;
    /// <summary>What the fleet costs.</summary>
    public int Points;
    internal LanShip[] Fleet = [];
}

/// <summary>The battle everybody builds for himself.</summary>
public sealed record LanStart(int Seed, SkirmishState Setup, IReadOnlyDictionary<int, LanShip[]> Fleets)
{
    public Battle Begin(GameData d, ShipData ships, IReadOnlyDictionary<string, Pod> pods, Func<int, string> text) =>
        new(ships, pods, LanSession.Layout(d, Setup), null, text, Seed, 0.5f, Setup,
            Fleets.ToDictionary(f => f.Key, f => (IReadOnlyList<FleetShip>)[.. f.Value.Select(s => new FleetShip(s.Class, text(s.Name), s.Captain, s.Devices))]));
}

public enum LanState { Joining, Lobby, Battle, Over }
public enum LanEnd : byte { None, NoAnswer, OtherVersion, OtherData, Full, Started, Dropped, HostLeft, Lost, Desync, Malformed }

/// <summary>
/// One player's end of a LAN game, host or not. Lockstep: every PC runs the same <see cref="Battle"/>; the host collects the players' commands and tells everybody every
/// <see cref="TurnTicks"/> ticks which ones to run, so only those go over the network. Nobody runs ahead of the host, and the host stops for who falls behind.
/// No threads: <see cref="Poll"/> does everything, called every frame.
/// </summary>
public sealed class LanSession : IDisposable
{
    public const int TurnTicks = 3, SumTicks = 60;
    /// <summary>Ticks the host may be ahead of the slowest player.</summary>
    const int MaxLead = 120;
    const int MaxPeers = 12, FromClient = 4096, FromHost = 32768, MaxOrders = 16, MaxTurn = 200;
    /// <summary>Seconds: without a word; until a player who is waited for can be, and is, dropped (0x4679c0 waits for a button only); for loading.</summary>
    public const double Silence = 30, DropAfter = 10, GiveUp = 40, Loading = 90;

    sealed class Peer(Link link)
    {
        public readonly Link Link = link;
        public int Slot = -1, Tick = -1, Orders;
        public double Since, Chat;
        public readonly Queue<(int Tick, ulong Sum)> Sums = [];
    }

    readonly GameData data;
    readonly Roster roster;
    readonly byte[] build, hash;
    readonly Socket? listener;
    readonly LanAnswers? answers;
    readonly List<Peer> peers = [];                  // host: everybody else; client: the host
    readonly List<(Link Link, double Until)> leaving = [];
    readonly string name;
    double now, pinged, stalled = -1;
    bool changed;

    public bool IsHost { get; }
    /// <summary>The own slot, which is the team.</summary>
    public int Me { get; private set; } = -1;
    public string Game { get; private set; }
    public LanState State { get; private set; } = LanState.Joining;
    public LanEnd End { get; private set; }
    /// <summary>The host changes it and calls <see cref="Changed"/>. A slot for people without a player is open to join.</summary>
    public SkirmishState Setup { get; private set; } = new();
    public LanPlayer?[] Players { get; private set; } = new LanPlayer?[World.MaxTeams];
    /// <summary>Counts what has changed in the lobby.</summary>
    public int Version { get; private set; }
    public LanStart? Started { get; private set; }
    /// <summary>What was said since the owner last cleared it; slot -1: the game itself.</summary>
    public readonly List<(int Slot, string Name, string Text)> Chat = [];

    LanSession(GameData data, Roster roster, IReadOnlyDictionary<string, Pod> pods, string name, string game, bool host)
    {
        (this.data, this.roster, Game, IsHost) = (data, roster, Lan.Clean(game, Lan.MaxGame), host);
        this.name = Lan.Clean(name, Lan.MaxName) is { Length: > 0 } n ? n : "Player";
        (build, hash) = (Lan.Build, Lan.DataHash(data, pods));
        if (!host) return;
        listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true, Blocking = false };
        listener.Bind(new IPEndPoint(Lan.Any, Lan.Port));
        listener.Listen(MaxPeers);
        try { answers = new LanAnswers(); } catch (SocketException) { }      // still reachable by its address
        (Me, State) = (0, LanState.Lobby);
        Players[0] = new() { Name = this.name };
        foreach (var s in Setup.Slots) s.State = SlotState.Computer;
        Setup.Slots[0].State = SlotState.Human;
    }

    /// <summary>Opens a game. Throws a <see cref="SocketException"/> when the port is taken.</summary>
    public static LanSession Host(GameData data, Roster roster, IReadOnlyDictionary<string, Pod> pods, string name, string game) => new(data, roster, pods, name, game, true);

    public static LanSession Join(GameData data, Roster roster, IReadOnlyDictionary<string, Pod> pods, string name, IPEndPoint host)
    {
        var s = new LanSession(data, roster, pods, name, "", false);
        if (!Lan.IsLocal(host.Address)) { s.Stop(LanEnd.NoAnswer); return s; }
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        Link.Prepare(socket);
        try { socket.Connect(host); } catch (SocketException e) when (e.SocketErrorCode is SocketError.WouldBlock or SocketError.InProgress) { }
        catch (SocketException) { socket.Dispose(); s.Stop(LanEnd.NoAnswer); return s; }
        s.connecting = socket;
        return s;
    }
    Socket? connecting;

    public static MissionLayout Layout(GameData d, SkirmishState s) => MissionLayout.Parse(Encoding.Latin1.GetString(d.Missions.Read(2, Skirmish.LayoutEntry(s))));

    // ---------------------------------------------------------------- every frame

    /// <param name="time">seconds, from any start</param>
    public void Poll(double time)
    {
        now = time;
        if (State == LanState.Over) return;
        if (connecting != null && !Connected()) return;
        if (IsHost) Accept();
        foreach (var p in peers.ToArray())
        {
            try { for (int i = 0; i < 64 && p.Link.Next(now) is { } m; i++) { if (IsHost) FromPlayer(p, m); else FromHostTo(m); if (State == LanState.Over) return; } }
            catch (Exception e) when (e is IOException or InvalidDataException) { Lose(p, LanEnd.Malformed); continue; }
            if (p.Link.Closed) Lose(p, IsHost ? LanEnd.None : LanEnd.HostLeft);
            else if (now - p.Link.Heard > (p.Slot < 0 && IsHost ? 5 : Silence)) Lose(p, LanEnd.Lost);
            if (State == LanState.Over) return;
        }
        for (int i = leaving.Count - 1; i >= 0; i--)
        {
            var (link, until) = leaving[i];
            try { while (link.Next(now) != null) { } } catch (InvalidDataException) { link.Dispose(); }
            if (link.Closed || now > until) { link.Dispose(); leaving.RemoveAt(i); }
        }
        answers?.Poll(now, w =>
        {
            w.Write(build); w.Write(hash); w.Write((ushort)Lan.Port); w.Text(Game, Lan.MaxGame);
            w.Write((byte)Setup.Mode); w.Write((byte)Setup.Map); w.Write((byte)Setup.Credits);
            w.Write((byte)Players.Count(p => p != null)); w.Write((byte)Enumerable.Range(0, Slots).Count(i => Setup.Slots[i].State == SlotState.Human)); w.Write(State == LanState.Lobby && Free() >= 0);
        });
        if (changed) { changed = false; Tell(Wire.Pack(Msg.Lobby, WriteLobby)); Version++; }
        if (now - pinged > 1) { pinged = now; Tell(Wire.Pack(Msg.Ping)); }
        if (State == LanState.Battle && IsHost) Hurry();
        foreach (var p in peers) p.Link.Flush();
    }

    bool Connected()
    {
        if (stalled < 0) stalled = now;
        if (connecting!.Poll(0, SelectMode.SelectError) || now - stalled > 5) { connecting.Dispose(); connecting = null; Stop(LanEnd.NoAnswer); return false; }
        if (!connecting.Poll(0, SelectMode.SelectWrite)) return false;
        var p = new Peer(new Link(connecting, FromHost) { Heard = now });
        connecting = null;
        stalled = -1;
        peers.Add(p);
        p.Link.Send(Wire.Pack(Msg.Hello, w => { w.Write(LanAnswers.Magic); w.Write(Lan.Protocol); w.Write(build); w.Write(hash); w.Text(name, Lan.MaxName); }));
        return true;
    }

    void Accept()
    {
        while (listener!.Poll(0, SelectMode.SelectRead))
        {
            Socket s;
            try { s = listener.Accept(); } catch (SocketException) { return; }
            if (s.RemoteEndPoint is not IPEndPoint from || !Lan.IsLocal(from.Address) || peers.Count + leaving.Count >= MaxPeers) { s.Dispose(); continue; }
            Link.Prepare(s);
            peers.Add(new Peer(new Link(s, FromClient) { Heard = now }));
        }
    }

    void Tell(byte[] message) { foreach (var p in peers) if (p.Slot >= 0 || !IsHost) p.Link.Send(message); }

    void Stop(LanEnd why)
    {
        if (State == LanState.Over) return;
        (State, End) = (LanState.Over, why);
        Close();
    }

    void Close()
    {
        listener?.Dispose(); answers?.Dispose(); connecting?.Dispose();
        foreach (var p in peers) p.Link.Dispose();
        foreach (var (link, _) in leaving) link.Dispose();
        peers.Clear(); leaving.Clear();
    }

    /// <summary>Leaves; the others are told.</summary>
    public void Dispose()
    {
        if (State == LanState.Over) return;
        if (IsHost) Tell(Wire.Pack(Msg.End, w => w.Write((byte)LanEnd.HostLeft)));
        Stop(LanEnd.None);
    }

    /// <summary>A peer is gone, or has to go.</summary>
    void Lose(Peer p, LanEnd why)
    {
        if (!peers.Remove(p)) return;
        if (!IsHost) { p.Link.Dispose(); Stop(why); return; }
        if (why != LanEnd.None && !p.Link.Closed)
        {
            p.Link.Send(Wire.Pack(Msg.End, w => w.Write((byte)why)));
            leaving.Add((p.Link, now + 1));          // closing at once could overtake the message
        }
        if (p.Slot < 0) return;
        string who = Players[p.Slot]!.Name;
        Say(-1, $"Player {who} has left the game.");
        if (State == LanState.Battle) pending.Add(new(CommandKind.Leave, p.Slot, OrderCode.None, 0, 0, 0, 0, []));
        Players[p.Slot] = null;
        changed = true;
    }

    // ---------------------------------------------------------------- lobby

    int Slots => slots > 0 ? slots : slots = Layout(data, Setup).TeamCount;
    int slots;
    int Free() => Enumerable.Range(0, Slots).FirstOrDefault(i => Setup.Slots[i].State == SlotState.Human && Players[i] == null, -1);

    /// <summary>Host: after a change of <see cref="Setup"/>. Whoever sits on a slot the map doesn't have moves or has to go.</summary>
    public void Changed(bool ready = false)
    {
        slots = 0;
        for (int i = 1; i < World.MaxTeams; i++)
        {
            if (Players[i] is not { } p) continue;
            if (!ready) p.Ready = false;
            if (i < Slots && Setup.Slots[i].State == SlotState.Human) continue;
            var peer = peers.Find(x => x.Slot == i)!;
            int to = Free();
            if (to < 0) { Lose(peer, i < Slots ? LanEnd.Dropped : LanEnd.Full); continue; }
            (Players[to], Players[i], peer.Slot) = (p, null, to);
            (Setup.Slots[to].Race, Setup.Slots[to].Team) = (Setup.Slots[i].Race, Setup.Slots[i].Team);
            peer.Link.Send(Wire.Pack(Msg.Welcome, w => w.Write((byte)to)));
        }
        for (int i = 0; i < World.MaxTeams; i++) if (Setup.Slots[i].State == SlotState.Human) Setup.Slots[i].Race = Math.Min(Setup.Slots[i].Race, Skirmish.PlayerRaces - 1);
        changed = true;
    }

    /// <summary>Host: sends a player away. The slot stays open.</summary>
    public void Kick(int slot) { if (IsHost && peers.Find(p => p.Slot == slot) is { } p) Lose(p, LanEnd.Dropped); }

    /// <summary>The own race, team, fleet and whether it is final.</summary>
    public void Choose(int race, int team, bool ready, IReadOnlyList<LanShip> fleet)
    {
        if (State != LanState.Lobby) return;
        (Setup.Slots[Me].Race, Setup.Slots[Me].Team) = (race, team);
        if (IsHost) { Take(0, race, team, ready, [.. fleet]); return; }
        Tell(Wire.Pack(Msg.Choice, w => { w.Write((byte)race); w.Write((byte)team); w.Write(ready); w.Ships(fleet); }));
    }

    void Take(int slot, int race, int team, bool ready, LanShip[] fleet)
    {
        var p = Players[slot]!;
        (Setup.Slots[slot].Race, Setup.Slots[slot].Team) = (race, team);
        p.Points = CostOf(roster, fleet);
        // the host may just have lowered the credits
        p.Ready = ready && fleet.Length > 0 && p.Points <= Skirmish.Money[Setup.Credits];
        p.Fleet = fleet;
        changed = true;
    }

    public static int CostOf(Roster r, IReadOnlyList<LanShip> fleet) => fleet.Sum(s => r.Ships[s.Class].Cost + r.CostOf(r.Captains[s.Captain]) + s.Devices.Sum(d => r.Devices[d].Cost));

    /// <summary>Host: everybody is ready and there is somebody to fight.</summary>
    public bool CanStart => IsHost && State == LanState.Lobby && Players.All(p => p is not { Ready: false })
        && Enumerable.Range(0, Slots).Count(i => Players[i] != null || Setup.Slots[i].State == SlotState.Computer) > 1;

    /// <summary>Host. The computers' ships are those of the slots.</summary>
    public void Start(int seed)
    {
        if (!CanStart) return;
        var s = Copy(Setup);
        for (int i = 0; i < s.Slots.Length; i++)
        {
            if (i >= Slots || s.Slots[i].State == SlotState.Human && Players[i] == null) s.Slots[i].State = SlotState.Closed;
            if (s.Slots[i].State != SlotState.Computer) s.Slots[i].Ships = [];
        }
        var fleets = Enumerable.Range(0, World.MaxTeams).Where(i => Players[i] != null).ToDictionary(i => i, i => Players[i]!.Fleet);
        Tell(Wire.Pack(Msg.Start, w =>
        {
            w.Write(seed); w.Setup(s); w.Write((byte)fleets.Count);
            foreach (var (slot, fleet) in fleets) { w.Write((byte)slot); w.Ships(fleet); }
        }));
        foreach (var p in peers.Where(p => p.Slot < 0).ToArray()) Refuse(p, LanEnd.Started);
        foreach (var p in peers) p.Since = now;
        (Started, State) = (new(seed, s, fleets), LanState.Battle);
    }

    static SkirmishState Copy(SkirmishState s) => new() { Mode = s.Mode, Map = s.Map, Credits = s.Credits, Victory = s.Victory, Slots = [.. s.Slots.Select(x => new SkirmishSlot { State = x.State, Race = x.Race, Team = x.Team, Ships = [.. x.Ships] })] };

    public void Talk(string text)
    {
        text = Lan.Clean(text, Lan.MaxChat);
        if (text.Length == 0 || State is LanState.Joining or LanState.Over) return;
        if (IsHost) Say(Me, text); else Tell(Wire.Pack(Msg.Chat, w => w.Text(text, Lan.MaxChat)));
    }

    /// <summary>Host: to everybody; slot -1: the game itself.</summary>
    void Say(int slot, string text)
    {
        Hear(slot, slot < 0 ? "" : Players[slot]!.Name, text);
        Tell(Wire.Pack(Msg.Chat, w => { w.Write((byte)(slot + 1)); w.Text(slot < 0 ? "" : Players[slot]!.Name, Lan.MaxName); w.Text(text, Lan.MaxChat); }));
    }

    void Hear(int slot, string who, string text) { if (Chat.Count < 100) Chat.Add((slot, who, text)); }

    void WriteLobby(BinaryWriter w)
    {
        w.Text(Game, Lan.MaxGame);
        w.Setup(Setup);
        foreach (var p in Players)
        {
            w.Write(p != null);
            if (p != null) { w.Text(p.Name, Lan.MaxName); w.Write(p.Ready); w.Write(p.Points); }
        }
    }

    // ---------------------------------------------------------------- messages

    void Refuse(Peer p, LanEnd why)
    {
        p.Link.Send(Wire.Pack(Msg.Refuse, w => w.Write((byte)why)));
        peers.Remove(p);
        leaving.Add((p.Link, now + 1));
    }

    void FromPlayer(Peer p, BinaryReader r)
    {
        var type = (Msg)r.ReadByte();
        if (p.Slot < 0)
        {
            if (type != Msg.Hello || r.ReadUInt32() != LanAnswers.Magic) throw Wire.Bad("no greeting");
            // everything after the version may be different in another one
            if (r.ReadUInt16() != Lan.Protocol || !r.Exactly(build.Length).AsSpan().SequenceEqual(build)) { Refuse(p, LanEnd.OtherVersion); return; }
            if (!r.Exactly(hash.Length).AsSpan().SequenceEqual(hash)) { Refuse(p, LanEnd.OtherData); return; }
            string who = r.Text(Lan.MaxName);
            r.End();
            if (State != LanState.Lobby) { Refuse(p, LanEnd.Started); return; }
            if (Free() is not (>= 0 and var slot)) { Refuse(p, LanEnd.Full); return; }
            p.Slot = slot;
            Players[slot] = new() { Name = who.Length > 0 ? who : "Player" };
            Setup.Slots[slot].Race = Math.Min(Setup.Slots[slot].Race, Skirmish.PlayerRaces - 1);
            p.Link.Send(Wire.Pack(Msg.Welcome, w => w.Write((byte)slot)));
            changed = true;
            return;
        }
        switch (type)
        {
            case Msg.Choice:
                int race = r.Range(Skirmish.PlayerRaces - 1), team = r.Range(8);
                bool ready = r.ReadBoolean();
                var fleet = r.Ships(roster, race);
                r.End();
                if (State == LanState.Lobby) Take(p.Slot, race, team, ready, fleet);
                break;
            case Msg.Chat:
                string text = r.Text(Lan.MaxChat);
                r.End();
                if (text.Length == 0 || now - p.Chat < 0.2) break;
                p.Chat = now;
                Say(p.Slot, text);
                break;
            case Msg.Orders:
                var list = r.Commands(MaxOrders);
                r.End();
                if (list.Any(c => c.Kind == CommandKind.Leave)) throw Wire.Bad("leave");
                // whoever sends it, it is about the own ships
                if (State == LanState.Battle && (p.Orders += list.Length) <= MaxTurn) pending.AddRange(list.Select(c => c with { Team = p.Slot }));
                break;
            case Msg.Ack:
                int at = r.ReadInt32();
                bool sum = r.ReadBoolean();
                ulong value = sum ? r.ReadUInt64() : 0;
                r.End();
                if (at < p.Tick || at > tick) throw Wire.Bad($"tick {at}");
                if (at > p.Tick) p.Since = now;
                p.Tick = at;
                if (sum && sums.TryGetValue(at, out ulong mine) && mine != value) { Tell(Wire.Pack(Msg.End, w => w.Write((byte)LanEnd.Desync))); Stop(LanEnd.Desync); }
                break;
            case Msg.Ping: r.End(); break;
            default: throw Wire.Bad($"{type} from a player");
        }
    }

    void FromHostTo(BinaryReader r)
    {
        var type = (Msg)r.ReadByte();
        switch (type)
        {
            case Msg.Refuse or Msg.End:
                Stop((LanEnd)r.Range((int)LanEnd.Malformed));
                return;
            case Msg.Welcome when State is LanState.Joining or LanState.Lobby:
                Me = r.Range(World.MaxTeams - 1);
                State = LanState.Lobby;
                break;
            case Msg.Lobby:
                string game = r.Text(Lan.MaxGame);
                var setup = r.Setup(roster);
                var players = new LanPlayer?[World.MaxTeams];
                for (int i = 0; i < players.Length; i++) if (r.ReadBoolean()) players[i] = new() { Name = r.Text(Lan.MaxName), Ready = r.ReadBoolean(), Points = r.ReadInt32() };
                if (State == LanState.Lobby && players[Me] == null) throw Wire.Bad("lobby without me");
                (Game, Setup, Players) = (game, setup, players);
                Version++;
                break;
            case Msg.Start when State == LanState.Lobby:
                int seed = r.ReadInt32();
                var battle = r.Setup(roster);
                var fleets = new Dictionary<int, LanShip[]>();
                for (int n = r.Range(World.MaxTeams); n > 0; n--)
                {
                    int slot = r.Range(World.MaxTeams - 1);
                    if (battle.Slots[slot].State != SlotState.Human || !fleets.TryAdd(slot, r.Ships(roster, battle.Slots[slot].Race))) throw Wire.Bad($"fleet {slot}");
                }
                if (!fleets.ContainsKey(Me)) throw Wire.Bad("start without me");
                (Started, State) = (new(seed, battle, fleets), LanState.Battle);
                break;
            case Msg.Chat:
                int who = r.Range(World.MaxTeams) - 1;
                Hear(who, r.Text(Lan.MaxName), r.Text(Lan.MaxChat));
                break;
            case Msg.Turn when State == LanState.Battle:
                turns.Enqueue(r.Commands(byte.MaxValue));
                if (turns.Count > 40 * World.TicksPerSecond) throw Wire.Bad("too many turns");
                break;
            case Msg.Waiting when State == LanState.Battle:
                (waitingFor, waitingSince) = (r.ReadByte(), now);
                break;
            case Msg.Ping: break;
            default: throw Wire.Bad($"{type} from the host");
        }
        r.End();
    }

    // ---------------------------------------------------------------- battle

    readonly List<Command> pending = [];             // host: for the next turn
    readonly Queue<Command[]> turns = [];            // client: from the host
    readonly Dictionary<int, ulong> sums = [];       // host
    int tick;                                        // ticks begun
    double waitingSince = -1;
    int waitingFor;
    bool loaded;                                     // host

    /// <summary>A command of this player. It is carried out when the turn with it comes.</summary>
    public void Send(Command c)
    {
        if (State != LanState.Battle || !c.Valid) return;
        if (IsHost) { if (pending.Count < MaxTurn) pending.Add(c with { Team = Me }); }
        else Tell(Wire.Pack(Msg.Orders, w => w.Commands([c])));
    }

    /// <summary>Client: whole ticks that can be run at once.</summary>
    public int Backlog => turns.Count * TurnTicks + (TurnTicks - tick % TurnTicks) % TurnTicks;

    /// <summary>Whether the next tick may be run now, and what has to be carried out before it.</summary>
    public bool Next(out IReadOnlyList<Command> commands)
    {
        commands = [];
        if (State != LanState.Battle) return false;
        if (tick % TurnTicks != 0) { tick++; return true; }
        if (IsHost)
        {
            if (peers.Exists(p => p.Slot >= 0 && Behind(p))) return false;
            // what doesn't fit waits for the next turn
            var turn = pending.Take(MaxTurn).ToArray();
            pending.RemoveRange(0, turn.Length);
            foreach (var p in peers) p.Orders = 0;
            Tell(Wire.Pack(Msg.Turn, w => w.Commands(turn)));
            commands = turn;
        }
        else if (turns.TryDequeue(out var turn)) commands = turn;
        else return false;
        tick++;
        waitingSince = -1;
        return true;
    }

    bool Behind(Peer p) => p.Tick < 0 || tick - p.Tick > MaxLead;

    /// <summary>After every tick, and once with 0 when the battle is ready.</summary>
    public void Ticked(int done, Battle battle)
    {
        ulong? sum = done % SumTicks == 0 ? battle.Checksum() : null;
        if (IsHost)
        {
            loaded = true;
            if (sum is not { } s) return;
            sums[done] = s;
            sums.Remove(done - 10 * SumTicks);
        }
        else if (sum != null || done % TurnTicks == 0) Tell(Wire.Pack(Msg.Ack, w => { w.Write(done); w.Write(sum != null); if (sum is { } x) w.Write(x); }));
    }

    /// <summary>Host: tells who is waited for, and goes on without who is gone too long.</summary>
    void Hurry()
    {
        var late = peers.Where(p => p.Slot >= 0 && Behind(p)).ToList();
        if (late.Count == 0 && loaded) { stalled = -1; return; }
        if (stalled < 0) (stalled, waitingSince) = (now, now - 1);
        if (now - stalled < 1) return;
        waitingFor = late.Sum(p => 1 << p.Slot) | (loaded ? 0 : 1);
        if (now - waitingSince >= 1) { waitingSince = now; Tell(Wire.Pack(Msg.Waiting, w => w.Write((byte)waitingFor))); }
        foreach (var p in late) if (now - Math.Max(p.Since, stalled) > (p.Tick < 0 ? Loading : GiveUp)) Lose(p, LanEnd.Dropped);
    }

    /// <summary>Teams everybody waits for (bits), 0: none. A client that hears nothing waits for the host.</summary>
    public int WaitingFor => State != LanState.Battle ? 0 : IsHost ? stalled >= 0 && now - stalled >= 1 ? waitingFor : 0
        : now - waitingSince < 2.5 && waitingSince >= 0 ? waitingFor : peers.Count > 0 && now - peers[0].Link.Heard > 2.5 ? 1 : 0;

    /// <summary>Host: seconds until <see cref="Drop"/> is allowed.</summary>
    public int DropIn => (int)Math.Ceiling(Math.Max(0, stalled + DropAfter - now));

    /// <summary>Host: goes on without the players who are waited for.</summary>
    public void Drop()
    {
        if (!IsHost || State != LanState.Battle || stalled < 0 || now < stalled + DropAfter) return;
        foreach (var p in peers.Where(p => p.Slot >= 0 && Behind(p)).ToArray()) Lose(p, LanEnd.Dropped);
    }
}
