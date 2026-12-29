using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using DW.Net;
using DW.Sim;
using Godot;

namespace DW.Game.Ui;

/// <summary>One line of text in the original's small window (0x461dc0, 0x462670: name of the player, name of the game, address).</summary>
public sealed partial class EntryDialog : Dialog
{
    readonly int _picture, _max;
    readonly string _head, _text;
    readonly Action<string> _done;
    readonly Widget _ok;
    string _entry;

    /// <param name="picture">the title, or 0 and the text <paramref name="head"/></param>
    public EntryDialog(int picture, string head, string text, string entry, int max, Action<string> done) : base(260, 223, "")
    {
        (_picture, _head, _text, _entry, _max, _done) = (picture, head, text, entry, max, done);
        _ok = Small(36, S[1127], Ok);
        Small(136, S[1162], Close);

        Widget Small(int x, string label, Action click) { var w = Button(0, x, 178, 0x1004, label, click); (w.Two, w.Font, w.Ty) = (true, 5, 6); return w; }
    }

    void Ok() { if (_entry.Trim() == "") return; Close(); _done(_entry.Trim()); }

    public override void Key(InputEventKey e)
    {
        if (e.Keycode is Godot.Key.Enter or Godot.Key.KpEnter) Ok(); else if (!Edit(ref _entry, e, _max)) base.Key(e);
    }

    protected override void Paint()
    {
        Pic(0x1001, X0, Y0);
        if (_picture != 0) Pic(_picture, X0 + (W - UiArt.Get(_picture).W) / 2, Y0 + 20); else Text(8, _head, X0 + W / 2, Y0 + 24, 0x9090bf, 1);
        Box(6, _text, X0 + 20, Y0 + 78, W - 40, 50, 0x9090bf, 15, 1);
        // the field's picture is 128 wide
        const int width = 200;
        int x = X0 + (W - width) / 2, y = Y0 + 134;
        PicPart(0x1002, x, y, new Rect2(0, 0, 100, 24));
        PicPart(0x1002, x + width - 128, y, new Rect2(28, 0, 100, 24));
        Text(6, UiFont.Get(6).Cut(_entry, width - 20, true) + (Ticks / 30 % 2 == 0 ? "_" : ""), x + 7, y + 6, 0xfafafa);
        _ok.Disabled = _entry.Trim() == "";
    }
}

/// <summary>The games on the LAN (0x462bd0): open one, join one, or give an address when the search finds nothing.</summary>
public sealed partial class LanGamesPage : Page
{
    const int Rows = 9, X = 67, Y = 112;
    readonly LanFinder? _finder;
    readonly Widget _join;
    IPEndPoint? _selected;
    int _top;

    public static EntryDialog AskName() => new(0x1103, "", "Please Enter Your Name Below", UiOptions.PlayerName, UiOptions.MaxName, name =>
    {
        UiOptions.PlayerName = name;
        UiOptions.Save();
        Screens.Goto(ScreenId.LanGames);
    });

    public LanGamesPage()
    {
        try { _finder = new LanFinder(Main.Data, MissionView.Pods); } catch (SocketException e) { GD.PushWarning($"no search for LAN games: {e.Message}"); }
        for (int i = 0; i < Rows; i++)
        {
            int n = i;
            Add(new Widget
            {
                X = X, Y = Y + 24 * i, W = 316, H = 24, Click = () => _selected = Row(n)?.Address,
                Draw = w =>
                {
                    var g = Row(n);
                    Pic(0xf07 + (g == null ? 0 : (w.Hover ? 2 : 0) + (g.Address.Equals(_selected) ? 1 : 0)), w.X, w.Y);
                    if (g != null) Text(6, g.Name, w.X + 14, w.Y + 6, g.Problem == LanEnd.None ? 0xfafafau : 0x808094);
                },
            });
        }
        Add(new Widget { X = X + 316, Y = Y - 14, Pic = 0xf0f, Two = true, Click = () => Wheel(-1) });
        Add(new Widget { X = X + 316, Y = Y + 24 * Rows, Pic = 0xf0c, Two = true, Click = () => Wheel(1) });
        Big(100, 420, "CREATE", () => Screens.Open(new EntryDialog(0x1003, "", "PLEASE ENTER GAME NAME BELOW", Lan.Clean(UiOptions.PlayerName + "'s game", Lan.MaxGame), Lan.MaxGame, name =>
        {
            if (LanPlay.Host(name) is { } problem) Screens.Open(new MessageDialog(problem));
        })));
        _join = Big(420, 420, "JOIN", () => LanPlay.Join(_selected!));
        Big(100, 500, "LOCATE SESSION", () => Screens.Open(new EntryDialog(0, "LOCATE SESSION", "Enter the IP address of the session host", "", 21, Locate)));
        Big(420, 500, "EXIT", Leave);

        Widget Big(int x, int y, string text, Action click) { var w = Button(0, x, y, 0xf05, text, click); (w.Two, w.Ty, w.Color) = (true, 11, Rgb(0xafa8cf)); return w; }
    }

    /// <summary>Development.</summary>
    public static bool Found { get; private set; }
    LanGame? Row(int i) => _finder is { } f && _top + i < f.Games.Count ? f.Games[_top + i] : null;
    LanGame? Chosen => _finder?.Games.Find(g => g.Address.Equals(_selected));
    protected override void Wheel(int lines) => _top = Math.Clamp(_top + lines, 0, Math.Max(0, (_finder?.Games.Count ?? 0) - Rows));

    static void Leave() { LanPlay.Leave(); Screens.Goto(ScreenId.MainMenu); }

    static void Locate(string text)
    {
        if (IPEndPoint.TryParse(text, out var at) && Lan.IsLocal(at.Address)) LanPlay.Join(at.Port == 0 ? new(at.Address, Lan.Port) : at);
        else Screens.Open(new MessageDialog("This is not an address of the local network, such as 192.168.0.10."));
    }

    public override void Key(InputEventKey e) { if (e.Keycode == Godot.Key.Escape) Leave(); }

    public override void _Process(double delta)
    {
        base._Process(delta);
        _finder?.Poll(Godot.Time.GetTicksUsec() / 1e6);
        Wheel(0);
        Found = _finder?.Games.Count > 0;
        _join.Disabled = Chosen is not { Problem: LanEnd.None } || LanPlay.Session != null;
    }

    public override void _ExitTree() => _finder?.Dispose();

    protected override void Paint()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Colors.Black);
        Pic(0xf01, 265, 34);
        Pic(0xf03, X + 316, Y - 14);
        const int x = 476;
        const uint color = 0x9090bf;
        Pic(0xf02, x, Y);
        Text(8, "GAME INFORMATION", x + 120, Y + 12, color, 1);
        if (LanPlay.Session != null) Text(7, "Connecting...", 400, 380, color, 1);
        else if (_finder == null || _finder.Games.Count == 0 && Time > 2) Text(7, "Nobody answers yet. If the search is blocked, enter the host's address.", 400, 380, color, 1);
        if (Chosen is not { } g) return;
        int y = Y + 52;
        void Line(string text) { Box(7, text, x + 16, y, 206, 30, color, 14); y += 30; }
        if (g.Problem is LanEnd.OtherVersion or LanEnd.OtherData) { Line(g.Problem == LanEnd.OtherVersion ? "OTHER PROGRAM VERSION" : "OTHER GAME FILES"); if (g.MaxPlayers == 0) return; }
        Line(Skirmish.Modes[g.Mode].Name);
        Line(Skirmish.Modes[g.Mode].Maps[g.Map]);
        Line($"Available Credits: {Skirmish.Money[g.Credits]}");
        Line($"MAX PLAYERS: {g.MaxPlayers}");
        Line($"CURRENT PLAYERS:  {g.Players}");
        Line(g.Problem == LanEnd.Full ? "GAME IS CLOSED" : "GAME IS OPEN");
    }
}

/// <summary>The battle stands still because somebody doesn't answer (0x4679c0).</summary>
public sealed partial class WaitingDialog : Dialog
{
    readonly LanSession _lan;
    readonly Widget? _drop;

    public WaitingDialog(LanSession lan) : base(400, 330, "Waiting for players...")
    {
        _lan = lan;
        if (lan.IsHost) _drop = Button(0, 10, 270, 0x15, "Drop Player", lan.Drop);
        Button(0, lan.IsHost ? 210 : 110, 270, 0x15, S[1145], () => Screens.Goto(ScreenId.MainMenu));
    }

    protected override void Cancel() { }

    protected override void Paint()
    {
        base.Paint();
        for (int i = 0, y = Y0 + 60; i < World.MaxTeams; i++)
            if ((_lan.WaitingFor >> i & 1) != 0) { Text(7, _lan.Players[i]?.Name ?? "", X0 + W / 2, y, SkirmishPage.TeamColors[i], 1); y += 22; }
        if (_drop == null) return;
        int left = _lan.DropIn;
        _drop.Disabled = left > 0 || _lan.WaitingFor == 1;
        if (left > 0) Text(6, $"Drop in {left}", X0 + 100, Y0 + 246, 0xfafafa, 1);
    }
}

/// <summary>A line for everybody during a battle, in the original's chat window. shortcut: no choice of the receivers, add it when somebody wants to talk to allies only.</summary>
public sealed partial class ChatPage : Page
{
    string _text = "";

    public ChatPage() => Screens.Sound(0x5d1);
    public override void Place() => (Position, Size) = (new Vector2(6, 300), new Vector2(238, 113));

    public override void Key(InputEventKey e)
    {
        if (e.Keycode is Godot.Key.Enter or Godot.Key.KpEnter) { MissionView.Current?.Net?.Talk(_text); Leave(); }
        else if (e.Keycode == Godot.Key.Escape) Leave();
        else Edit(ref _text, e, Lan.MaxChat);
    }

    void Leave() { Screens.Sound(0x5d2); Screens.Close(this); }

    protected override void Paint()
    {
        uint color = UiArt.Dominion ? 0x2af5a7u : 0x81e1fcu;
        Pic(UiArt.Dominion ? 0xcf0d : 0xbe0d, 0, 0);
        Text(4, "All players", 6, 14, color);
        var f = UiFont.Get(4);
        for (int i = 0; i < LanPlay.Log.Count; i++) Text(4, f.Cut(LanPlay.Log[i], 212), 6, 56 + 12 * i, 0x9090bf);
        Text(4, f.Cut(_text, 204, true) + (Ticks / 30 % 2 == 0 ? "_" : ""), 6, 86, 0xfafafa);
    }
}
