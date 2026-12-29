using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using DW.Formats;
using DW.Game.Ui;
using DW.Net;
using DW.Sim;
using Godot;

namespace DW.Game;

/// <summary>The LAN game this PC takes part in. Keeps the connection going whatever is on the screen, and shows what the others do.
/// Development: --lan=PORT only talks to this machine, on that port, so that no firewall asks.</summary>
public partial class LanPlay : Node
{
    public static LanSession? Session { get; private set; }
    /// <summary>What each player last said, by slot, for the setup screen; in a battle the last lines for the chat window.</summary>
    public static readonly string[] Said = new string[World.MaxTeams];
    public static readonly List<string> Log = [];
    /// <summary>The line being written on the setup screen, which is opened anew when the host changes something.</summary>
    public static string Draft = "";

    static double Now => Time.GetTicksUsec() / 1e6;
    static int _version;
    static (bool Instant, int Credits, int Race)? _known;
    static WaitingDialog? _waiting;

    public LanPlay()
    {
        ProcessMode = ProcessModeEnum.Always;
        if (Main.Arg("lan") is { } port) (Lan.Loopback, Lan.Port) = (true, int.Parse(port));
    }

    public override void _ExitTree() => Leave();

    /// <summary>Null: done; else why not.</summary>
    public static string? Host(string game)
    {
        try { Enter(LanSession.Host(Main.Data, Screens.Roster, MissionView.Pods, UiOptions.PlayerName, game)); }
        catch (SocketException e) { return $"Port {Lan.Port} can't be opened ({e.SocketErrorCode}). Another game on this computer?"; }
        var s = Session!.Setup;
        var map = SkirmishPage.Layout(s);
        for (int i = 0; i < s.Slots.Length; i++)
        {
            s.Slots[i].Race = Math.Max(0, map.Teams[i].Race);
            if (i > 0) s.Slots[i].State = i < map.TeamCount ? SlotState.Human : SlotState.Closed;
        }
        Session.Changed();
        return null;
    }

    public static void Join(IPEndPoint host) => Enter(LanSession.Join(Main.Data, Screens.Roster, MissionView.Pods, UiOptions.PlayerName, host));

    static void Enter(LanSession s)
    {
        Leave();
        Session = s;
        _version = 0;
        _known = null;
        Screens.State = new CampaignState { Skirmish = s.Setup };
        System.Array.Clear(Said);
        Log.Clear();
        Draft = "";
    }

    /// <summary>The others are told. Also ends the "my team" of a battle, so only when it is off the screen.</summary>
    public static void Leave()
    {
        Session?.Dispose();
        Session = null;
        MissionView.MyTeam = 0;
    }

    /// <summary>The own choices on the setup screen, for everybody.</summary>
    public static void Choose(bool ready)
    {
        var slot = Screens.State.Skirmish!.Slots[MissionView.MyTeam];
        Session!.Choose(slot.Race, slot.Team, ready, [.. Screens.State.Fleet.Where(f => f.Ship >= 0 && f.Captain >= 0)
            .Select(f => new LanShip(f.Ship, f.Name > 0 ? f.Name : Screens.Roster.Ships[f.Ship].Name, f.Captain, [.. f.Devices]))]);
    }

    public override void _Process(double delta)
    {
        if (Session is not { } s) return;
        s.Poll(Now);
        foreach (var (slot, name, text) in s.Chat) Hear(slot, name, text);
        s.Chat.Clear();
        if (!MissionView.Loading.IsCompleted) return;
        if (s.State == LanState.Over) { Ended(s.End); return; }
        if (s.Version != _version) { _version = s.Version; if (s.State == LanState.Lobby) News(s); }
        if (s.State != LanState.Battle) return;
        if (!Screens.InMission)
        {
            Screens.State.Skirmish = s.Started!.Setup;
            Screens.Launch();
            return;
        }
        if (s.WaitingFor == 0) { if (_waiting != null) Screens.Close(_waiting); _waiting = null; }
        else if (!Screens.DialogOpen) Screens.Open(_waiting = new WaitingDialog(s));
    }

    static void Hear(int slot, string name, string text)
    {
        if (slot >= 0) Said[slot] = text;
        string line = slot < 0 ? text : $"{name}: {text}";
        Log.Add(line);
        if (Log.Count > 2) Log.RemoveAt(0);
        MissionView.Current?.Hear(line);
        Screens.Sound(0x5d3);
    }

    /// <summary>The setup has changed, here or at the host: the own fleet has to fit it.</summary>
    static void News(LanSession s)
    {
        var c = Screens.State;
        c.Skirmish = s.Setup;
        MissionView.MyTeam = s.Me;
        for (int i = 0; i < Said.Length; i++) if (s.Players[i] == null) Said[i] = "";
        var now = (Instant: Skirmish.Instant(s.Setup), s.Setup.Credits, s.Setup.Slots[s.Me].Race);
        if (now != _known)
        {
            c.Side = now.Race >= 2 ? 1 : 0;
            c.Credits = Skirmish.Money[now.Credits] - c.Fleet.Sum(f => FleetPage.CostOf(Screens.Roster, f));
            if (now.Instant || _known is not { Instant: false } old || now.Race != old.Race || c.Credits < 0) SkirmishPage.NewFleet(c);
            _known = now;
            Screens.Goto(ScreenId.Skirmish);      // tells the choices; also out of the fleet setup, whose prices are no longer right
        }
        // the instant modes leave nothing to decide, 0x45b180; the host decides with the launch
        if ((now.Instant || s.IsHost) && Screens.Current == ScreenId.Skirmish && c.Credits >= 0 && c.Fleet.Any(f => f.Ship >= 0 && f.Captain >= 0) && !s.Players[s.Me]!.Ready) Choose(true);
    }

    static void Ended(LanEnd why)
    {
        string text = why switch
        {
            LanEnd.NoAnswer => "No game answers at this address.",
            LanEnd.OtherVersion => "The host has another version of this program. Both need the same.",
            LanEnd.OtherData => "The host has other game files. Both need the same ships, missions and scripts.",
            LanEnd.Full => "The game is full.",
            LanEnd.Started => "The game has already begun.",
            LanEnd.Dropped => "You have been dropped from the game.",
            LanEnd.HostLeft => "The host has left the game.",
            LanEnd.Lost => "The connection to the game is lost.",
            LanEnd.Desync => "The game had to end: the battle was no longer the same on all computers.",
            _ => "The connection was closed because of a message that makes no sense.",
        };
        Session = null;
        if (_waiting != null) Screens.Close(_waiting);
        _waiting = null;
        if (Screens.InMission) { Screens.Open(new MessageDialog(text, () => Screens.Goto(ScreenId.Score), false)); return; }
        Leave();
        Screens.Goto(ScreenId.LanGames);
        Screens.Open(new MessageDialog(text));

    }
}
