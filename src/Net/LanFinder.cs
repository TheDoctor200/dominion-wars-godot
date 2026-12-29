using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DW.Formats;
using DW.Sim;

namespace DW.Net;

/// <summary>A game somebody on the LAN has open.</summary>
/// <param name="Problem">why it can't be joined, <see cref="LanEnd.None"/> if it can</param>
public sealed record LanGame(IPEndPoint Address, string Name, int Mode, int Map, int Credits, int Players, int MaxPlayers, LanEnd Problem) { internal double Seen; }

/// <summary>The host's answers to who looks for games.</summary>
sealed class LanAnswers : IDisposable
{
    public const uint Magic = 0x4c4c5744; // DWLL
    readonly Socket socket = Open(Lan.Port);
    readonly byte[] buffer = new byte[64];

    internal static Socket Open(int port)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        // otherwise an answer nobody waits for any more makes the next Receive fail (SIO_UDP_CONNRESET)
        if (OperatingSystem.IsWindows()) s.IOControl(unchecked((int)0x9800000c), [0, 0, 0, 0], null);
        try { s.Bind(new IPEndPoint(Lan.Any, port)); } catch { s.Dispose(); throw; }
        return s;
    }

    /// <summary>The next datagram from this network, up to some per call.</summary>
    internal static IEnumerable<(IPEndPoint From, int Length)> Receive(Socket s, byte[] buffer)
    {
        for (int i = 0; i < 32; i++)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n;
            try { n = s.ReceiveFrom(buffer, ref from); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.MessageSize) { continue; }
            catch (SocketException) { yield break; }
            if (from is IPEndPoint p && Lan.IsLocal(p.Address)) yield return (p, n);
        }
    }

    public void Poll(double now, Action<BinaryWriter> describe)
    {
        byte[]? answer = null;
        foreach (var (from, n) in Receive(socket, buffer))
        {
            if (n != 6 || BitConverter.ToUInt32(buffer) != Magic) continue;
            if (answer == null)
            {
                var m = new MemoryStream();
                var w = new BinaryWriter(m);
                w.Write(Magic); w.Write(Lan.Protocol);
                describe(w);
                answer = m.ToArray();
            }
            try { socket.SendTo(answer, from); } catch (SocketException) { }
        }
    }

    public void Dispose() => socket.Dispose();
}

/// <summary>Looks for games on the LAN while it lives: asks everybody once a second.</summary>
public sealed class LanFinder(GameData data, IReadOnlyDictionary<string, Pod> pods) : IDisposable
{
    readonly Socket socket = LanAnswers.Open(0);
    readonly byte[] buffer = new byte[512], build = Lan.Build, hash = Lan.DataHash(data, pods);
    readonly IPEndPoint[] targets = Targets();
    double asked = double.MinValue;

    public List<LanGame> Games { get; } = [];

    static IPEndPoint[] Targets()
    {
        if (Lan.Loopback) return [new(IPAddress.Loopback, Lan.Port)];
        // the general broadcast only leaves through one of the network cards
        var own = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => Lan.IsLocal(a.Address)).Select(a => new IPAddress([.. a.Address.GetAddressBytes().Zip(a.IPv4Mask.GetAddressBytes(), (x, m) => (byte)(x | ~m))]));
        return [.. own.Append(IPAddress.Broadcast).Distinct().Select(a => new IPEndPoint(a, Lan.Port))];
    }

    public void Poll(double now)
    {
        if (now - asked >= 1)
        {
            asked = now;
            socket.EnableBroadcast = true;
            foreach (var t in targets) try { socket.SendTo([.. BitConverter.GetBytes(LanAnswers.Magic), .. BitConverter.GetBytes(Lan.Protocol)], t); } catch (SocketException) { }
        }
        foreach (var (from, n) in LanAnswers.Receive(socket, buffer))
        {
            LanGame g;
            try { g = Parse(from, new BinaryReader(new MemoryStream(buffer, 0, n))) with { Seen = now }; } catch (Exception e) when (e is IOException or InvalidDataException) { continue; }
            int i = Games.FindIndex(x => x.Address.Equals(g.Address));
            if (i >= 0) Games[i] = g; else if (Games.Count < 32) Games.Add(g);
        }
        Games.RemoveAll(g => now - g.Seen > 4);
    }

    LanGame Parse(IPEndPoint from, BinaryReader r)
    {
        if (r.ReadUInt32() != LanAnswers.Magic) throw Wire.Bad("no answer");
        if (r.ReadUInt16() != Lan.Protocol) return new(from, from.Address.ToString(), 0, 0, 0, 0, 0, LanEnd.OtherVersion);
        bool sameBuild = r.Exactly(build.Length).AsSpan().SequenceEqual(build), sameData = r.Exactly(hash.Length).AsSpan().SequenceEqual(hash);
        var at = new IPEndPoint(from.Address, r.ReadUInt16());
        string name = r.Text(Lan.MaxGame);
        int mode = r.Range(Skirmish.Modes.Length - 1);
        return new(at, name, mode, r.Range(Skirmish.Modes[mode].Maps.Length - 1), r.Range(Skirmish.Money.Length - 1), r.Range(8), r.Range(8),
            !sameBuild ? LanEnd.OtherVersion : !sameData ? LanEnd.OtherData : r.ReadBoolean() ? LanEnd.None : LanEnd.Full);
    }

    public void Dispose() => socket.Dispose();
}
