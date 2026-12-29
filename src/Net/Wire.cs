using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DW.Formats;
using DW.Sim;

namespace DW.Net;

/// <summary>What LAN games agree on: addresses, texts, versions.</summary>
public static class Lan
{
    /// <summary>TCP for the game, UDP for finding it. Has to be allowed in the host's firewall.</summary>
    public const int DefaultPort = 28400;
    public const ushort Protocol = 1;
    public const int MaxName = 16, MaxGame = 24, MaxChat = 80;       // the original's lines end at 35, ours have more room

    /// <summary>Development: only this machine (--lan=PORT), so no firewall asks. Set before anything is opened.</summary>
    public static bool Loopback;
    public static int Port = DefaultPort;

    internal static IPAddress Any => Loopback ? IPAddress.Loopback : IPAddress.Any;

    /// <summary>Private, link-local and loopback IPv4 addresses. Nobody else gets an answer.</summary>
    public static bool IsLocal(IPAddress a)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] is 10 or 127 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254;
    }

    /// <summary>What may be shown of a text from the network.</summary>
    public static string Clean(string s, int max)
    {
        s = new string([.. s.Where(c => c is >= ' ' and <= 'ÿ' and not (>= '\x7f' and <= '\xa0'))]).Trim();
        return s.Length > max ? s[..max] : s;
    }

    /// <summary>Different for every build: a changed simulation goes its own way after a while.</summary>
    public static byte[] Build => typeof(Battle).Module.ModuleVersionId.ToByteArray();

    /// <summary>Everything of the installation the simulation depends on: ships and captains, scripts, maps, hit shapes. Languages may differ.</summary>
    public static byte[] DataHash(GameData d, IReadOnlyDictionary<string, Pod> pods)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(File.ReadAllBytes(d.PathOf("rs/Missions/shipcapt.mis")));
        foreach (var (name, p) in pods.OrderBy(p => p.Key.ToLowerInvariant(), StringComparer.Ordinal))
        {
            h.AppendData(Encoding.Latin1.GetBytes(name.ToLowerInvariant()));
            h.AppendData(MemoryMarshal.AsBytes(p.Code.AsSpan()));
            h.AppendData(MemoryMarshal.AsBytes(p.Cells.AsSpan()));
        }
        foreach (var (_, first, count) in MissionTable.Multiplayer) for (int i = 0; i < count; i++) h.AppendData(d.Missions.Read(2, first + i));
        foreach (int ship in Enumerable.Range(0x11, 48)) if (ModelCatalog.Find(ModelCatalog.MeshOfShipType(ship)) is { } e) h.AppendData(d.Art.Read(e.Resource));
        return h.GetHashAndReset();
    }
}

/// <summary>Reading and writing messages. Nothing that arrives is trusted: every count and index has a range, texts a length, and what doesn't fit throws.</summary>
static class Wire
{
    public static byte[] Pack(Msg type, Action<BinaryWriter>? body = null)
    {
        var m = new MemoryStream();
        var w = new BinaryWriter(m);
        w.Write((byte)type);
        body?.Invoke(w);
        return m.ToArray();
    }

    public static InvalidDataException Bad(string what) => new("bad message: " + what);

    public static void Text(this BinaryWriter w, string s, int max)
    {
        s = Lan.Clean(s, max);
        w.Write((byte)s.Length);
        w.Write(Encoding.Latin1.GetBytes(s));
    }

    public static string Text(this BinaryReader r, int max) => Lan.Clean(Encoding.Latin1.GetString(r.Exactly(r.Range(max))), max);
    public static byte[] Exactly(this BinaryReader r, int n) => r.ReadBytes(n) is var b && b.Length == n ? b : throw new EndOfStreamException();
    /// <summary>A byte 0..max.</summary>
    public static int Range(this BinaryReader r, int max) => r.ReadByte() is var b && b <= max ? b : throw Bad($"{b} > {max}");
    public static int Short(this BinaryReader r, int max) => r.ReadUInt16() is var b && b <= max ? b : throw Bad($"{b} > {max}");
    public static void End(this BinaryReader r) { if (r.BaseStream.Position != r.BaseStream.Length) throw Bad("too long"); }

    public static void Ships(this BinaryWriter w, IReadOnlyList<LanShip> ships)
    {
        w.Write((byte)ships.Count);
        foreach (var s in ships)
        {
            w.Write((ushort)s.Class); w.Write((ushort)s.Name); w.Write((ushort)s.Captain); w.Write((byte)s.Devices.Length);
            foreach (int d in s.Devices) w.Write((ushort)d);
        }
    }

    /// <summary>Only what the shop of this race has (0x45ac80), and no captain twice.</summary>
    public static LanShip[] Ships(this BinaryReader r, Roster roster, int race)
    {
        var ships = new LanShip[r.Range(6)];
        if (ships.Length == 0) return ships;
        var offer = Skirmish.Offers(roster, race);
        for (int i = 0; i < ships.Length; i++)
        {
            var s = ships[i] = new(r.Short(ushort.MaxValue), r.Short(ushort.MaxValue), r.Short(ushort.MaxValue), new int[r.Range(LanShip.MaxDevices)]);
            for (int d = 0; d < s.Devices.Length; d++) s.Devices[d] = r.Short(roster.Devices.Count - 1);
            if (offer.Ships.Find(o => o.Ship == s.Class) is not { } o || !o.Names.Contains(s.Name)) throw Bad($"ship {s.Class} {s.Name}");
            if (!offer.Captains.Contains(s.Captain) || !roster.CanCommand(roster.Captains[s.Captain], roster.Ships[s.Class]) || ships.Take(i).Any(x => x.Captain == s.Captain)) throw Bad($"captain {s.Captain}");
            // the instant modes give devices of race 8, which the shop doesn't have
            if (s.Devices.Any(d => roster.Devices[d] is not { Cost: >= 0 } v || v.Race < 8 && v.Race != race)) throw Bad("device");
            foreach (var (kind, most) in new[] { (5, roster.Ships[s.Class].MaxRed), (6, roster.Ships[s.Class].MaxYellow), (7, roster.Ships[s.Class].MaxBlue) })
                if (roster.Ships[s.Class].Devices.Concat(s.Devices).Count(d => roster.Devices[d].Crew == kind) > Math.Max(most, roster.Ships[s.Class].Devices.Count(d => roster.Devices[d].Crew == kind))) throw Bad("crew");
        }
        return ships;
    }

    public static void Setup(this BinaryWriter w, SkirmishState s)
    {
        w.Write((byte)s.Mode); w.Write((byte)s.Map); w.Write((byte)s.Credits); w.Write((byte)s.Victory);
        foreach (var x in s.Slots)
        {
            w.Write((byte)x.State); w.Write((byte)x.Race); w.Write((byte)x.Team);
            w.Write((byte)x.Ships.Count);
            foreach (var (cls, name) in x.Ships) { w.Write((ushort)cls); w.Write((ushort)name); }
        }
    }

    public static SkirmishState Setup(this BinaryReader r, Roster roster)
    {
        int mode = r.Range(Skirmish.Modes.Length - 1);
        var s = new SkirmishState { Mode = mode, Map = r.Range(Skirmish.Modes[mode].Maps.Length - 1), Credits = r.Range(Skirmish.Money.Length - 1), Victory = r.Range(Skirmish.Modes[mode].Options.Length - 1) };
        foreach (var x in s.Slots)
        {
            x.State = (SlotState)r.Range((int)SlotState.Closed);
            x.Race = r.Range(x.State == SlotState.Human ? Skirmish.PlayerRaces - 1 : Skirmish.Races.Length - 1);
            x.Team = r.Range(8);
            for (int n = r.Range(6); n > 0; n--) x.Ships.Add((r.Short(roster.Ships.Count - 1), r.Short(5000)));
        }
        return s;
    }

    public static void Commands(this BinaryWriter w, IReadOnlyCollection<Command> list)
    {
        w.Write((byte)list.Count);
        foreach (var c in list)
        {
            w.Write((byte)c.Kind); w.Write((byte)c.Team); w.Write((byte)c.Code);
            w.Write(c.A); w.Write(c.B); w.Write(c.C); w.Write(c.D);
            w.Write((byte)c.Ships.Length);
            foreach (int id in c.Ships) w.Write((ushort)id);
        }
    }

    public static Command[] Commands(this BinaryReader r, int max)
    {
        var list = new Command[r.Range(max)];
        for (int i = 0; i < list.Length; i++)
        {
            var kind = (CommandKind)r.Range((int)CommandKind.Leave);
            int team = r.Range(World.MaxTeams - 1);
            var code = (OrderCode)r.ReadByte();
            float a = r.ReadSingle(), b = r.ReadSingle(), c = r.ReadSingle(), d = r.ReadSingle();
            var ships = new int[r.Range(Command.MaxShips)];
            for (int s = 0; s < ships.Length; s++) ships[s] = r.ReadUInt16();
            list[i] = new(kind, team, code, a, b, c, d, ships);
            if (!list[i].Valid) throw Bad($"command {kind} {code}");
        }
        return list;
    }
}

enum Msg : byte { Hello = 1, Choice, Chat, Orders, Ack, Ping, Refuse = 16, Welcome, Lobby, Start, Turn, Waiting, End }

/// <summary>A connection that never blocks: frames of a 16 bit length and that many bytes.</summary>
sealed class Link(Socket socket, int maxFrame) : IDisposable
{
    const int MaxUnsent = 1 << 20;
    readonly byte[] _in = new byte[2 * (maxFrame + 2)];
    readonly List<byte> _out = [];
    int _start, _end;

    public EndPoint? Peer { get; } = Try(() => socket.RemoteEndPoint);
    public bool Closed { get; private set; }
    /// <summary>When something last arrived, in the time of <see cref="LanSession.Poll"/>.</summary>
    public double Heard;

    static T? Try<T>(Func<T?> f) { try { return f(); } catch (SocketException) { return default; } }

    public static void Prepare(Socket s) => (s.Blocking, s.NoDelay) = (false, true);

    public void Send(byte[] message)
    {
        if (Closed) return;
        if (message.Length > ushort.MaxValue) throw new ArgumentException("message too long");
        _out.Add((byte)message.Length); _out.Add((byte)(message.Length >> 8));
        _out.AddRange(message);
        Flush();
        if (_out.Count > MaxUnsent) Dispose();           // it doesn't read any more
    }

    public void Flush()
    {
        while (!Closed && _out.Count > 0)
        {
            int n = socket.Send(CollectionsMarshal.AsSpan(_out), SocketFlags.None, out var error);
            if (error == SocketError.WouldBlock) return;
            if (error != SocketError.Success) { Dispose(); return; }
            _out.RemoveRange(0, n);
        }
    }

    /// <summary>The next whole message, or null. Throws when its length can't be right.</summary>
    public BinaryReader? Next(double now)
    {
        if (Frame() is { } ready) return ready;
        if (Closed) return null;
        Buffer.BlockCopy(_in, _start, _in, 0, _end -= _start);
        _start = 0;
        int n = socket.Receive(_in.AsSpan(_end), SocketFlags.None, out var error);
        if (error == SocketError.WouldBlock) return null;
        if (error != SocketError.Success || n == 0) { Dispose(); return null; }
        _end += n;
        Heard = now;
        return Frame();
    }

    BinaryReader? Frame()
    {
        if (_end - _start < 2) return null;
        int length = _in[_start] | _in[_start + 1] << 8;
        if (length == 0 || length > maxFrame) throw Wire.Bad($"{length} bytes");
        if (_end - _start < 2 + length) return null;
        var body = new MemoryStream(_in.AsSpan(_start + 2, length).ToArray());
        _start += 2 + length;
        return new BinaryReader(body);
    }

    public void Dispose()
    {
        if (Closed) return;
        Closed = true;
        try { socket.Shutdown(SocketShutdown.Send); } catch (SocketException) { }
        socket.Dispose();
    }
}
