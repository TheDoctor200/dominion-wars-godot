using System;
using System.Linq;
using System.Text;
using DW.Formats;
using DW.Net;
using DW.Sim;
using Godot;

namespace DW.Game.Ui;

/// <summary>Skirmish setup (screen 0x1b, 0x487d40 / 0x488560 / 0x488af0) of <see cref="CampaignState.Skirmish"/>, and of a LAN game (0x16): the host decides, everybody chooses for himself.</summary>
public sealed partial class SkirmishPage : Page
{
    /// <summary>0x4dff44, also the ships on the map and the points in a battle.</summary>
    public static readonly uint[] TeamColors = [0x576dff, 0x49bf72, 0xcf3637, 0x8e449a, 0xc4b956, 0xa8643a, 0xb4b6b5, 0x64b5b7];

    static readonly string[] states = ["Computer", "Closed"], lanStates = [.. states, "Available"], money = ["25,000", "75,000", "100,000", "175,000", "250,000"],
        teams = ["INDEP", .. Enumerable.Range(1, 8).Select(i => $"Team {i}")];

    readonly CampaignState _c = Screens.State;
    readonly LanSession? _lan = LanPlay.Session;
    SkirmishState _s => _c.Skirmish!;    // in a LAN game replaced with every message from the host
    readonly Random _random = Main.Arg("seed") is { } seed ? new Random(int.Parse(seed)) : Random.Shared;
    readonly Widget _fleet, _launch;
    readonly int _fixed;                 // widgets that are always there; the items of an open list follow them
    int _open;                           // id of the open list
    MissionLayout _map = null!;
    int _version;

    static int Me => MissionView.MyTeam;
    bool Host => _lan is null or { IsHost: true };
    /// <summary>A person other than the player of a single game; null also for a free place.</summary>
    LanPlayer? Player(int i) => _lan?.Players[i];
    bool Empty(int i) => _s.Slots[i].State == SlotState.Closed || _lan != null && _s.Slots[i].State == SlotState.Human && Player(i) == null;

    bool Instant => Skirmish.Instant(_s);
    Skirmish.Mode Mode => Skirmish.Modes[_s.Mode];

    public static CampaignState New()
    {
        var c = new CampaignState { Skirmish = new SkirmishState(), Credits = Skirmish.Money[2] };
        var map = Layout(c.Skirmish);
        for (int i = 0; i < c.Skirmish.Slots.Length; i++) c.Skirmish.Slots[i].Race = Math.Max(0, map.Teams[i].Race);
        c.Side = c.Skirmish.Slots[0].Race >= 2 ? 1 : 0;
        for (int i = 1; i < c.Skirmish.Slots.Length; i++) Roll(c, i, Random.Shared);
        return c;
    }

    public static MissionLayout Layout(SkirmishState s) => MissionLayout.Parse(Encoding.Latin1.GetString(Main.Data.Missions.Read(2, Skirmish.LayoutEntry(s))));

    public SkirmishPage()
    {
        _fleet = Label(4, 20, 13, 0x124d, () => { if (_lan != null) LanPlay.Choose(false); Screens.Goto(ScreenId.Fleet); });
        Label(1, 19, 556, 0x124a, Exit);
        Label(2, 663, 13, 0x123c, () => Screens.Open(new OptionsDialog()));
        _launch = Label(3, 247, 556, 0x123f, () => { if (_lan != null) _lan.Start(_random.Next(1, int.MaxValue)); else Screens.Launch(); });
        _fleet.Two = _launch.Two = true;
        // shortcut: "Allow Starship Creator Ships" (268,489) is left out, it needs ships exported by another program

        List(5, 252, 338, 0x1224, () => _s.Mode, () => [.. Skirmish.Modes.Select(m => m.Name)], SetMode);
        List(6, 252, 403, 0x1228, () => _s.Map, () => Mode.Maps, i => { _s.Map = i; MapChanged(); });
        List(7, 254, 460, 0x1246, () => _s.Credits, () => money, SetMoney);
        List(8, 396, 460, 0x1246, () => _s.Victory, () => [.. Mode.Options.Select(o => o.Name)], i => _s.Victory = i);
        for (int i = 0; i < 8; i++)
        {
            int n = i, y = 0x51 + 25 * i;
            List(0xf + i, 273, y, 0x121c, () => Player(n) != null ? 0 : _s.Slots[n].State switch { SlotState.Closed => 1, SlotState.Human when _lan != null => 2, _ => 0 },
                () => Player(n) is { } p ? n == Me ? [p.Name] : [p.Name, "Drop"] : _lan != null ? lanStates : n == 0 ? ["Player"] : states, v =>
            {
                if (Player(n) != null) { _lan!.Kick(n); return; }
                _s.Slots[n].State = v switch { 0 => SlotState.Computer, 1 => SlotState.Closed, _ => SlotState.Human };
                Roll(_c, n, _random);
            });
            List(0x17 + i, 483, y, 0x1242, () => _s.Slots[n].Race, () => Skirmish.Races[..(_s.Slots[n].State == SlotState.Human ? Skirmish.PlayerRaces : Skirmish.Races.Length)], v => SetRace(n, v));
            List(0x1f + i, 598, y, 0x1220, () => _s.Slots[n].Team, () => teams, v => _s.Slots[n].Team = v);
            if (_lan == null) continue;
            // what everybody says; the own line is where the keys go
            Add(new Widget { X = 42, Y = y, W = 229, H = 23, Draw = w =>
            {
                if (Player(n) == null) return;
                Pic(n == Me ? 0x1256 : 0x1255, w.X, w.Y);
                bool writing = n == Me && LanPlay.Draft != "";
                Text(5, writing ? UiFont.Get(5).Cut(LanPlay.Draft, 205, true) + (Ticks / 30 % 2 == 0 ? "_" : "") : UiFont.Get(5).Cut(LanPlay.Said[n] ?? "", 213), w.X + 8, w.Y + 5, writing ? 0xfafafau : 0xafa8cf);
            } });
            // guess: the green light is ready, the cross not
            Add(new Widget { Id = 0x100 + i, X = 770, Y = y, W = 23, H = 23, Click = () => LanPlay.Choose(!Player(n)!.Ready), Draw = w =>
            {
                if (Player(n) is { } p) Pic(p.Ready ? 0x1252 : n != Me ? 0x1251 : w.Hover && !w.Disabled ? 0x1250 : 0x124f, w.X, w.Y);
            } });
        }
        _fixed = Widgets.Count;
        MapChanged(false);
        if (_lan != null) LanPlay.Choose(Host || Instant);

        Widget Label(int id, int x, int y, int pic, Action click) => Add(new Widget
        {
            Id = id, X = x, Y = y, Pic = pic, Text = S.WidgetText(id, x, y), Font = 5, Ty = 10, Color = Rgb(0xafa8cf), Click = click,
        });
    }

    // longer lists; the lower panel takes the whole gain between the two pictures
    static readonly Band[] bands =
    [
        new(45, new(200), new(600)), new(306, new(420, 7), new(560, 5), new(640, 4), new(700, 4)), new(600, new(340), new(490)),
    ];
    protected override Band[] Bands => bands;

    // ---- choices ----

    /// <summary>LAN: after an own choice.</summary>
    void Tell(int id)
    {
        if (id == 0x17 + Me || id == 0x1f + Me) LanPlay.Choose(Host || Instant); else _lan!.Changed();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_lan == null || _lan.Version == _version) return;
        _version = _lan.Version;
        _map = Layout(_s);
        Update();
    }

    void Exit()
    {
        if (_lan == null) { Screens.Goto(ScreenId.MainMenu); return; }
        LanPlay.Leave();
        Screens.Goto(ScreenId.LanGames);
    }

    static int Budget(CampaignState c) => Skirmish.Instant(c.Skirmish!) ? Skirmish.Money[c.Skirmish!.Credits] : c.Credits;

    /// <summary>Literal (0x4cc0c0): the computer has as much money as the player has left at that moment.</summary>
    static void Roll(CampaignState c, int i, Random random)
    {
        var slot = c.Skirmish!.Slots[i];
        slot.Ships = slot.State == SlotState.Computer ? Skirmish.BuyShips(Screens.Roster, slot.Race, Budget(c), random) : [];
    }
    void RollAll() { for (int i = 1; i < 8; i++) Roll(_c, i, _random); }

    /// <summary>Empties the player's fleet; the instant modes fill it again (0x45b180).</summary>
    void NewFleet() => NewFleet(_c, _random);

    public static void NewFleet(CampaignState c, Random? random = null)
    {
        var s = c.Skirmish!;
        c.Credits = Skirmish.Money[s.Credits];
        c.Fleet = [.. Enumerable.Range(0, 6).Select(_ => new FleetSlot())];
        if (!Skirmish.Instant(s)) return;
        int n = 0;
        foreach (var f in Skirmish.BuyFleet(Screens.Roster, s.Slots[Me].Race, c.Credits, random ?? Random.Shared))
            c.Fleet[n++] = new() { Ship = f.Ship, Name = f.Name, Captain = f.Captain, Devices = f.Devices };
    }

    void SetMode(int mode)
    {
        bool was = Instant;
        (_s.Mode, _s.Map) = (mode, 0);
        _s.Victory = Math.Min(_s.Victory, Mode.Options.Length - 1);
        if (was || Instant) NewFleet();      // guess: a bought fleet is not kept when the way of buying changes
        MapChanged();
    }

    void MapChanged(bool roll = true)
    {
        _map = Layout(_s);
        for (int i = _map.TeamCount; i < 8; i++) _s.Slots[i].State = SlotState.Closed;      // 0x489560
        if (roll) RollAll();
        Update();
    }

    void SetMoney(int i)
    {
        int spent = Skirmish.Money[_s.Credits] - _c.Credits;
        bool less = i < _s.Credits;
        _s.Credits = i;
        _c.Credits = Skirmish.Money[i] - spent;
        if (less || Instant) NewFleet();
        RollAll();
        foreach (var slot in _s.Slots) if (slot.State == SlotState.Computer && slot.Ships.Count == 0) slot.State = SlotState.Closed;
    }

    void SetRace(int i, int race)
    {
        _s.Slots[i].Race = race;
        if (i != Me) { Roll(_c, i, _random); return; }
        _c.Side = race >= 2 ? 1 : 0;
        UiArt.Dominion = _c.Side == 1;
        NewFleet();
    }

    int Spent(int i) => i != Me && Player(i) is { } p ? p.Points : i != Me ? Skirmish.CostOf(Screens.Roster, _s.Slots[i]) : _c.Fleet.Sum(f => FleetPage.CostOf(Screens.Roster, f));

    void Update()
    {
        _fleet.Disabled = Instant;
        _launch.Disabled = _lan != null ? !_lan.CanStart : Spent(0) == 0 || _s.Slots.All(s => s.State != SlotState.Computer);
        _launch.Hidden = !Host;
        foreach (var w in Widgets) if (w.Id is >= 5 and <= 8) w.Disabled = !Host;
        for (int i = 0; i < 8; i++)
        {
            Widgets.Find(w => w.Id == 0xf + i)!.Disabled = i == Me || i >= _map.TeamCount || !Host;
            bool empty = Empty(i);
            Widgets.Find(w => w.Id == 0x17 + i)!.Disabled = empty || i != Me && (!Host || Player(i) != null);
            Widgets.Find(w => w.Id == 0x1f + i)!.Disabled = empty || i != Me && !Host;
            if (_lan != null) Widgets.Find(w => w.Id == 0x100 + i)!.Disabled = i != Me || Host || Instant || Spent(Me) == 0;
        }
    }

    // ---- lists (0x41f140) ----

    /// <param name="pic">of the head, closed and open; the items' normal and hover pictures follow it</param>
    void List(int id, int x, int y, int pic, Func<int> get, Func<string[]> items, Action<int> set)
    {
        bool slot = id >= 0xf, race = id is >= 0x17 and < 0x1f;
        Widget head = null!;
        head = Add(new Widget
        {
            Id = id, X = x, Y = y, Pic = pic, Spread = true, Click = () => { int was = _open; Close(); if (was != id) Open(); },
            Draw = w =>
            {
                Spread(pic + (_open == id ? 1 : 0), x, y);
                bool closed = id >= 0x17 && Empty((id + 1) & 7);
                if (race) Pic(0x122c + (closed ? Skirmish.RandomRace : get()), x, y + 1);
                if (!closed) Text(5, items()[Math.Min(get(), items().Length - 1)], x + (race ? 30 : 8), y + 5, 0xafa8cf);
            },
        });

        void Open()
        {
            _open = id;
            // a click anywhere else closes the list
            Add(new Widget { W = 800, H = 600, Spread = true, Draw = _ => { }, Click = Close });
            string[] names = items();
            for (int i = 0; i < names.Length; i++)
            {
                int n = i;
                var item = Add(new Widget { X = x, Y = y + head.H + i * UiArt.Get(pic + 2).H, Pic = pic + 2, Spread = true, Row = y, Click = () => { Close(); if (n != get()) { set(n); if (_lan != null) Tell(id); } Update(); } });
                item.Draw = w =>
                {
                    // their shine is brightest in the middle, so they open there and not at the cuts
                    var (p, area) = (UiArt.Get(pic + (w.Hover ? 3 : 2)), Area(w));
                    int half = race ? 70 : p.W / 2;
                    float gain = area.Size.X - p.W;
                    DrawTextureRectRegion(p.Texture, new Rect2(area.Position, half, p.H), new Rect2(0, 0, half, p.H));
                    DrawTextureRectRegion(p.Texture, new Rect2(area.Position.X + half, w.Y, gain, p.H), new Rect2(half, 0, 1, p.H));
                    DrawTextureRectRegion(p.Texture, new Rect2(area.Position.X + half + gain, w.Y, p.W - half, p.H), new Rect2(half, 0, p.W - half, p.H));
                    if (race) Pic(0x122c + n, w.X, w.Y + 1);
                    Text(5, names[n], w.X + (race ? 30 : 16), w.Y + (race ? 3 : 5), 0xfafafa);
                };
            }
        }
        void Close() { _open = 0; Widgets.RemoveRange(_fixed, Widgets.Count - _fixed); }
    }

    public override void Key(InputEventKey e)
    {
        if (e.Keycode == Godot.Key.Escape) Exit();
        else if (_lan == null) return;
        else if (e.Keycode is Godot.Key.Enter or Godot.Key.KpEnter) { _lan.Talk(LanPlay.Draft); LanPlay.Draft = ""; }
        else Edit(ref LanPlay.Draft, e, Lan.MaxChat);
    }

    protected override void Paint()
    {
        Back(_lan != null ? 0x1216 : 0x1218); Pic(_lan != null ? 0x1217 : 0x1219, 205, 13);
        Pic(0x1235, 19, 314);
        Pic(Mode.Pictures[_s.Map], 547, 314);
        const uint label = 0x9090bf;
        Text(6, "GAME TYPE", 258, 323, label);
        Text(6, S[0x276], 266, 361, label);
        Text(6, "MAP", 258, 388, label);
        Text(6, "Starting Resources", 260, 444, label);
        Text(6, Mode.Victory, 405, 444, label);
        if (_lan != null) Text(5, "Chat", 56, 60, 0);
        Text(5, _lan != null ? "Players" : "Player", 287, 60, 0); Text(5, "Race", 497, 60, 0); Text(5, "Team", 611, 60, 0); Text(5, "Resource Points", 682, 60, 0);
        for (int i = 0; i < 8; i++)
        {
            int y = 0x52 + 25 * i;
            for (int j = 0; j < 22; j++) DrawRect(new Rect2(4 + j, y + j, 32, 1), Rgb(TeamColors[i]));      // 0x469520
            if (!Empty(i)) Text(6, $"{Spent(i)}", 767, y, label, 2);
        }
    }
}

/// <summary>What the teams did (screen 0xe, 0x45bf80 / 0x45c0d0), after a skirmish.</summary>
public sealed partial class ScorePage : Page
{
    /// <summary>The last skirmish; the mission sets it when it starts.</summary>
    public static Battle? Of { get; set; }
    /// <summary>Of the people by team, null for computers.</summary>
    public static string?[] Names { get; set; } = [];
    public static string NameOf(int team) => team < Names.Length && Names[team] is { } name ? name : "Computer";
    readonly SkirmishState _s = Screens.State.Skirmish ?? new();

    public ScorePage() => Button(0x4c0, 600, 550, 0x12, S[0x464], () => Screens.Goto(ScreenId.MainMenu));    // guess: the label is not in the static table

    // the values stand in the middle of their cells, so these open at both sides; the first has the names at its left
    static readonly Band[] bands =
    [
        new(85, new(100), new(700)),
        new(520, new(140, 3), new(170), new(240), new(252), new(322), new(336), new(442), new(455), new(526), new(540), new(626), new(642), new(712)),
        new(600, new Cut(200)),
    ];
    protected override Band[] Bands => bands;

    public override void Key(InputEventKey e) { if (e.Keycode is Godot.Key.Escape or Godot.Key.Enter) Screens.Goto(ScreenId.MainMenu); }

    protected override void Paint()
    {
        if (Extra == 0) Back(0x1301);
        else      // the stars stay as they are, only title, table and clock move
        {
            Sky(0x1301, new Rect2(150, 520, 640, 80));
            Spread(0x1301, 0, 0, part: new Rect2I(190, 25, 390, 50));
            Spread(0x1301, 0, 0, part: new Rect2I(29, 91, 711, 423));
            Spread(0x1301, 0, 0, part: new Rect2I(24, 538, 120, 54));
        }
        (string, int)[] heads = [("Destroyed", 205), ("Lost", 285), ("Commandeered", 385), ("Hits/Fired", 490), ("Killed/Lost", 585), ("Score", 685)];
        foreach (var (text, x) in heads) Text(7, text, x, 98, 0, 1);
        if (Of is not { } b) return;
        int y = 0;
        for (int i = 0; i < 8; i++)
        {
            if (!Skirmish.Open(_s, b.Layout, i)) continue;
            var t = b.World.Teams[i].Stats;
            Text(7, NameOf(i), 36, y = 126 + 45 * i, SkirmishPage.TeamColors[i]);
            // the original takes S[0x2c4 + race], whose names from the fifth on are in another order than its races
            Text(5, Skirmish.Races[_s.Slots[i].Race], 36, y + 19, SkirmishPage.TeamColors[i]);
            Value(205, t.Destroyed == 0 ? "0" : FormattableString.Invariant($"{t.Destroyed} ({t.DestroyedSize / t.Destroyed:0.0})"));
            Value(285, $"{t.Lost}"); Value(385, $"{t.Captured}"); Value(490, $"{t.Hits}/{t.Shots}"); Value(585, $"{t.PeopleKilled}/{t.PeopleLost}"); Value(685, $"{t.Score}");
        }
        Text(7, TimeSpan.FromSeconds(b.World.TickCount / World.TicksPerSecond).ToString(@"hh\:mm\:ss"), 40, 562, 0xb4b4c8);

        void Value(int x, string text) => Text(6, text, x, y + 8, 0xc8c8c8, 1);
    }
}
