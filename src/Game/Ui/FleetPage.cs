using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>Fleet setup (screen 11, 0x46c560 / 0x46f030): six pairs of ship and captain bought with the campaign's credits.</summary>
public sealed partial class FleetPage : Page
{
    enum Tab { Captain = 1, Crew, Device, Ship, Ability }

    readonly Roster _r = Screens.Roster;
    readonly CampaignState _c = Screens.State;
    readonly List<Roster.Offer> _ships;
    readonly List<int> _captains, _devices;
    readonly Widget[] _tabs = new Widget[4], _slots = new Widget[6], _crewButtons = new Widget[6];
    readonly Widget[] _equipment = new Widget[10], _abilities = new Widget[11];
    readonly List<Widget> _list = [];    // as many as the width has room for, at least the original's six
    readonly Widget _left, _right, _launch;
    readonly FleetSlot[] _reset;
    readonly int _pool;                  // credits before anything was bought
    readonly int[] _scroll = new int[5];
    FleetSlot _undo = new();
    Tab _tab = Tab.Ship, _info = Tab.Ship;
    int _shown = -1;                     // what the info box at the top left describes
    int _slot;
    double _shipFlash = -9, _captainFlash = -9;

    FleetSlot Slot => _c.Fleet[_slot];
    Roster.Ship? Ship => Slot.Ship < 0 ? null : _r.Ships[Slot.Ship];

    public FleetPage()
    {
        (_ships, _captains, _devices) = _c.Skirmish is { } skirmish ? DW.Sim.Skirmish.Offers(_r, skirmish.Slots[MissionView.MyTeam].Race) : _r.Available(_c.Side, _c.Mission);
        _captains = [.. _captains.OrderBy(CaptainCost)];     // promotions change the price
        // in a skirmish everything leads back to its setup (0x46c560, mode 4)
        Action leave = () => Screens.Goto(_c.Skirmish != null ? ScreenId.Skirmish : ScreenId.Briefing), done = _c.Skirmish != null ? leave : Screens.Launch;
        // ships and captains no longer on offer are sold (0x46c3c0)
        foreach (var f in _c.Fleet)
            if (f.Ship >= 0 && !_ships.Any(o => o.Ship == f.Ship) || f.Captain >= 0 && !_captains.Contains(f.Captain))
            {
                _c.Credits += Cost(f);
                (f.Ship, f.Captain, f.Devices) = (-1, -1, []);
            }
        _pool = _c.Credits + _c.Fleet.Sum(Cost);
        _reset = [.. _c.Fleet.Select(f => f.Copy())];

        const int dark = 0x2e2d27;
        Tag(0x407, 40, 550, 6, S[855], 0, 10, 1, dark, () => Screens.Open(new EscapeDialog())).Disabled = _c.Skirmish != null;
        Tag(0x427, 127, 550, 97, S[1123], 0, 10, 1, dark, leave);
        var briefing = Tag(0x409, 5, 7, 2, S[1461], 10, 10, 0, 0x3b1f04, leave);
        (briefing.Font, briefing.Disabled) = (5, _c.Skirmish != null);
        Tag(0x428, 3, 73, 101, "", 0, 0, 0, 0, null).Disabled = true;
        Tag(0x408, 6, 194, 17, S[745], 0, 19, 1, 0, () => { _c.Fleet[_slot] = _undo.Copy(); Changed(); });
        Tag(0x43e, 6, 249, 20, S[1154], 0, 15, 1, 0, () => { for (int i = 0; i < 6; i++) _c.Fleet[i] = _reset[i].Copy(); Changed(); });
        (int x, int text, Tab tab)[] tabs = [(337, 860, Tab.Ship), (445, 857, Tab.Captain), (553, 859, Tab.Device), (661, 858, Tab.Crew)];
        for (int i = 0; i < 4; i++)
        {
            var t = tabs[i];
            _tabs[i] = Tag(0x40c + (int)t.tab - 1, t.x, 46, 37, S[t.text], 20, 3, 0, 0x1d1123, () => { _tab = _info = t.tab; _shown = -1; Changed(); });
            _tabs[i].Spread = true;
        }
        for (int i = 0; i < 6; i++) Offer();
        for (int i = 0; i < 6; i++)
        {
            int n = i;
            _slots[i] = Add(new Widget { Id = 0x41f + i, X = 21 + 126 * i, Y = 408, W = 124, H = 132, Click = () => Select(n), Draw = w => DrawSlot(w, n) });
            // + and - for blue, yellow and red crew (devices 7, 6, 5)
            _crewButtons[i] = Tag(0x418 + i, new[] { 343, 381, 419, 456, 494, 531 }[i], 135, i % 2 == 0 ? 44 : 47, "", 0, 0, 0, 0,
                () => { if (n % 2 == 0) AddDevice(CrewDevice(7 - n / 2)); else Slot.Devices.Remove(CrewDevice(7 - n / 2)); Changed(); });
            _crewButtons[i].Two = true;
        }
        _left = Tag(0x40a, 768, 46, 40, "", 0, 0, 0, 0, () => { _scroll[(int)_tab]--; Changed(); });
        _right = Tag(0x40b, 782, 46, 42, "", 0, 0, 0, 0, () => { _scroll[(int)_tab]++; Changed(); });
        _left.Two = _right.Two = true;
        _launch = Tag(0x417, 650, 542, 10, "", 0, 0, 0, 0, done);
        _launch.Draw = w =>
        {
            Pic(0xb20a + (w.Hover ? 1 : 0), w.X, w.Y);
            Pic(0xb20c + (w.Disabled ? 0 : Ticks / 5 % 5), w.X, w.Y);
        };
        Tag(0x41e, 111, 366, 72, S[1116], 17, 6, 0, 0x271111, () => { _c.Fleet[_slot] = new FleetSlot(); Changed(); });
        Add(new Widget { Id = 0x425, X = 70, Y = 193, W = 176, H = 124, Draw = _ => { }, Click = () => { (Slot.Ship, Slot.Devices) = (-1, []); Changed(); } });
        Add(new Widget { Id = 0x426, X = 627, Y = 191, W = 100, H = 115, Draw = _ => { }, Click = () => { Slot.Captain = -1; Changed(); } });
        for (int i = 0; i < _equipment.Length; i++)
        {
            int n = i;
            _equipment[i] = Add(new Widget { Id = 0x429 + i, X = 255 + i % 5 * 22, Y = 272 + i / 5 * 24, W = 22, H = 22, Hidden = true, Draw = _ => { },
                Click = () => { var e = Equipment(); if (n < e.Count) Slot.Devices.Remove(e[n]); Changed(); } });
        }
        for (int i = 0; i < _abilities.Length; i++) _abilities[i] = Add(new Widget { Id = 0x433 + i, X = i < 6 ? 444 + i * 29 : 459 + (i - 6) * 29, Y = i < 6 ? 270 : 293, W = 24, H = 24, Hidden = true, Draw = _ => { }, Tip = " " });
        Select(0);
        _shown = Slot.Ship;

        Widget Tag(int id, int x, int y, int entry, string text, int tx, int ty, int align, int color, Action? click) => Add(new Widget
        {
            Id = id, X = x, Y = y, Pic = 0xb200 + entry, Text = text, Font = 6, Tx = tx, Ty = ty, Align = align, Color = Rgb((uint)color), Click = click ?? (() => { }),
        });
    }

    // tabs get longer; what is on offer stays together at the left; ship, ratings and captain move apart; the slots spread
    static readonly Cut[] slots = [new(146), new(272), new(398), new(524), new(650)];
    static readonly Band[] federation =
    [
        new(42, new Cut(400)), new(68, new(407), new(515), new(623), new(731)), new(156, new Cut(790)), new(250, new(250), new(612)), new(312, new(225), new(612)),
        new(355, new(323), new(520)), new(402, new(300), new(600)), new(540, slots), new(600, new(320), new(540)),
    ], dominion =
    [
        new(42, new Cut(400)), new(68, new(407), new(515), new(623), new(731)), new(156, new Cut(790)), new(250, new(250), new(612)), new(300, new(250), new(620)),
        new(358, new(331), new(500)), new(402, new(260), new(650)), new(540, slots), new(600, new(320), new(540)),
    ];
    protected override Band[] Bands => UiArt.Dominion ? dominion : federation;

    public override void Place()
    {
        base.Place();
        int room = 6 + Extra / 76;
        while (_list.Count < room) Offer();
        while (_list.Count > room) { Widgets.Remove(_list[^1]); _list.RemoveAt(_list.Count - 1); }
        for (int i = 1; i < 5; i++) _scroll[i] = Math.Clamp(_scroll[i], 0, Math.Max(0, Count((Tab)i) - room));
        Changed();
    }

    void Offer()
    {
        int n = _list.Count;
        _list.Add(Add(new Widget { Id = 0x410 + n, X = 338 + 76 * n, Y = 69, W = 76, H = 79, Column = 338, Click = () => Pick(n), Draw = w => DrawOffer(w, n) }));
    }

    int Count(Tab t) => t switch { Tab.Ship => _ships.Count, Tab.Captain => _captains.Count, Tab.Device => _devices.Count, _ => 0 };

    static int ShipCost(Roster r, FleetSlot f) => f.Ship < 0 ? 0 : r.Ships[f.Ship].Cost + f.Devices.Sum(d => r.Devices[d].Cost);
    int ShipCost(FleetSlot f) => ShipCost(_r, f);
    int CaptainCost(int c) => c < 0 ? 0 : _r.CostOf(_c.Captain(c));
    int Cost(FleetSlot f) => ShipCost(f) + CaptainCost(f.Captain);
    public static int CostOf(Roster r, FleetSlot f) => ShipCost(r, f) + (f.Captain < 0 ? 0 : r.CostOf(r.Captains[f.Captain]));

    // 0x425ab0: the crew of the ship's people, else of the general kind (10)
    int CrewDevice(Roster.Ship? s, int kind)
    {
        int d = s == null ? -1 : _r.Devices.FindIndex(d => d.Crew == kind && d.Race == s.Race);
        return s == null || d >= 0 ? d : _r.Devices.FindIndex(d => d.Crew == kind && d.Race == 10);
    }
    int CrewDevice(int kind) => CrewDevice(Ship, kind);
    List<int> Equipment() => [.. Slot.Devices.Where(d => _r.Devices[d].Crew is < 5 or > 7)];
    int CrewUnits(int kind) => Ship is { } s ? s.Devices.Concat(Slot.Devices).Count(d => _r.Devices[d].Crew == kind) : 0;
    int CrewCount(int kind) => Ship is { } s ? s.Devices.Concat(Slot.Devices).Where(d => _r.Devices[d].Crew == kind).Sum(d => _r.Devices[d].Count) : 0;
    int Left(Roster.Offer o) => o.Names.Count - _c.Fleet.Count(f => f.Ship == o.Ship);

    void Select(int slot) { _slot = slot; _undo = Slot.Copy(); Changed(); }

    void AddDevice(int d)
    {
        if (d >= 0 && Slot.Devices.Count < 128 && _r.Devices[d].Cost <= _c.Credits) Slot.Devices.Add(d);
        else Screens.Sound(0x5e4);
    }

    void Pick(int n)
    {
        n += _scroll[(int)_tab];
        if (State(n) is var state && state != 0) { Screens.Sound(state == 1 ? 0x5b4 : 0x5e4); return; }
        switch (_tab)
        {
            case Tab.Ship when n < _ships.Count && Slot.Ship != _ships[n].Ship:
                (Slot.Ship, Slot.Devices) = (-1, []);
                Slot.Name = _ships[n].Names.Except(_c.Fleet.Where(f => f.Ship == _ships[n].Ship).Select(f => f.Name)).Last();
                Slot.Ship = _ships[n].Ship;
                _shipFlash = Time;
                break;
            case Tab.Captain when n < _captains.Count: Slot.Captain = _captains[n]; _captainFlash = Time; break;
            case Tab.Device when n < _devices.Count && Ship != null && Equipment().Count < 10: AddDevice(_devices[n]); break;
            default: Screens.Sound(0x5e4); break;
        }
        Changed();
    }

    /// <summary>0 can be bought, 1 too expensive, 2 rank and ship class don't fit, 4 captain in use, 8 ship sold out (0x46de50)</summary>
    int State(int n)
    {
        if (_tab == Tab.Ship && n < _ships.Count)
        {
            var s = _r.Ships[_ships[n].Ship];
            return Left(_ships[n]) < 1 ? 8 : Slot.Captain >= 0 && !_r.CanCommand(_c.Captain(Slot.Captain), s) ? 2 : s.Cost > _c.Credits + ShipCost(Slot) ? 1 : 0;
        }
        if (_tab == Tab.Captain && n < _captains.Count)
            return _c.Fleet.Any(f => f.Captain == _captains[n]) ? 4 : Ship is { } s && !_r.CanCommand(_c.Captain(_captains[n]), s) ? 2
                : CaptainCost(_captains[n]) > _c.Credits + CaptainCost(Slot.Captain) ? 1 : 0;
        if (_tab == Tab.Device && n < _devices.Count) return _r.Devices[_devices[n]].Cost >= _c.Credits ? 1 : 0;
        return 0;
    }

    void Changed()
    {
        _c.Credits = Math.Max(0, _pool - _c.Fleet.Sum(Cost));
        for (int i = 0; i < 4; i++) _tabs[i].Selected = _tabs[i].Id == 0x40c + (int)_tab - 1;
        for (int i = 0; i < 6; i++)
        {
            _slots[i].Selected = i == _slot;
            int kind = 7 - i / 2;
            var b = _crewButtons[i];
            b.Hidden = _tab != Tab.Crew;
            b.Disabled = Ship is not { } s || (i % 2 == 0 ? CrewUnits(kind) >= Max(s, kind) : CrewUnits(kind) <= Min(s, kind) || !Slot.Devices.Contains(CrewDevice(kind)));
        }
        for (int i = 3; i < _list.Count; i++) _list[i].Hidden = _tab == Tab.Crew;
        _left.Hidden = _scroll[(int)_tab] <= 0;
        _right.Hidden = _scroll[(int)_tab] >= Count(_tab) - _list.Count;
        // 0x46bc30: no half pairs, at least one whole one
        _launch.Disabled = _c.Fleet.Any(f => f.Ship < 0 != f.Captain < 0) || _c.Fleet.All(f => f.Ship < 0);
    }

    static int Min(Roster.Ship s, int kind) => kind == 5 ? s.MinRed : kind == 6 ? s.MinYellow : s.MinBlue;
    static int Max(Roster.Ship s, int kind) => kind == 5 ? s.MaxRed : kind == 6 ? s.MaxYellow : s.MaxBlue;

    protected override void Wheel(int lines)
    {
        if (lines < 0 && !_left.Hidden) _left.Click!(); else if (lines > 0 && !_right.Hidden) _right.Click!();
    }

    public override void Key(InputEventKey e)
    {
        switch (e.Keycode)
        {
            case Godot.Key.Escape: if (_c.Skirmish != null) Screens.Goto(ScreenId.Skirmish); else Screens.Open(new EscapeDialog()); break;
            case Godot.Key.S: _tabs[0].Click!(); break;
            case Godot.Key.C: _tabs[1].Click!(); break;
            case Godot.Key.D: _tabs[2].Click!(); break;
            case Godot.Key.R: _tabs[3].Click!(); break;
            case Godot.Key.Space:      // next incomplete pair
                for (int i = 0; i < 6; i++) { int n = (_slot + i) % 6; if (_c.Fleet[n].Ship < 0 || _c.Fleet[n].Captain < 0) { Select(n); break; } }
                break;
        }
    }

    // ---- drawing ----

    void DrawOffer(Widget w, int i)
    {
        int n = i + _scroll[(int)_tab], state = State(n);
        if (w.Hover && _tab != Tab.Crew) Describe(_tab, _tab == Tab.Ship && n < _ships.Count ? _ships[n].Ship : _tab == Tab.Captain && n < _captains.Count ? _captains[n]
            : _tab == Tab.Device && n < _devices.Count ? _devices[n] : -1);
        else if (w.Hover) Describe(Tab.Crew, i);
        switch (_tab)
        {
            case Tab.Ship when n < _ships.Count:
                Pic(0xb300 + _ships[n].Ship * 3 + (state is 1 or 2 ? 1 : state == 8 ? 2 : 0), w.X, w.Y, 0xb200);
                Box(5, S[_r.Ships[_ships[n].Ship].Name], w.X, w.Y + w.H - 20, w.W, 20, 0x5e6ad1, 20, 1);
                break;
            case Tab.Captain when n < _captains.Count:
                var c = _c.Captain(_captains[n]);
                Box(5, S[c.ShortName], w.X, w.Y + w.H - 20, w.W, 20, 0xc27dcf, 12, 1);
                Pic(0xb01 + c.Portrait, w.X + 20, w.Y + 10, 0xb00);
                Pic(0xb200 + (state is 1 or 2 ? 29 : state == 0 ? 28 : 30), w.X, w.Y);
                if (Slot.Captain == _captains[n]) Pic(0xb21b, w.X, w.Y);
                break;
            case Tab.Device when n < _devices.Count:
                var d = _r.Devices[_devices[n]];
                Box(5, S[d.Name], w.X, w.Y + w.H - 15, w.W, 15, 0x1b99a8, 12, 1);
                Pic(0xc21 + d.Icon, w.X, w.Y, 0xc00);
                Pic(0xb200 + (state == 0 ? 31 : 32), w.X, w.Y);
                break;
            case Tab.Crew when i < 3: Pic(0xb273 + i, w.X, w.Y, 0xb272); break;
        }
    }

    void DrawSlot(Widget w, int n)
    {
        var f = _c.Fleet[n];
        if (w.Hover)
        {
            bool upper = GetLocalMousePosition().Y - w.Y < 61;
            if ((upper ? f.Ship : f.Captain) >= 0) Describe(upper ? Tab.Ship : Tab.Captain, upper ? f.Ship : f.Captain);
        }
        Pic(w.Hover ? 0xb218 : 0xb217, w.X + 13, w.Y + 12);
        if (f.Ship >= 0) Pic(0x901 + f.Ship, w.X + 22, w.Y + 12, 0x900);
        if (f.Captain >= 0) Pic(0xb01 + _c.Captain(f.Captain).Portrait, w.X + 44, w.Y + 81, 0xb00);
        if (w.Selected) Pic(0xb21a, w.X, w.Y);
    }

    void Describe(Tab what, int which) => (_info, _shown) = (what, which);

    protected override void Paint()
    {
        Back(0xb201);
        Text(8, S[1121], 680, 12, 0x5f5172);
        foreach (var w in Widgets)
            if (w.Hover && w.Id == 0x425 && Slot.Ship >= 0) Describe(Tab.Ship, Slot.Ship);
            else if (w.Hover && w.Id == 0x426 && Slot.Captain >= 0) Describe(Tab.Captain, Slot.Captain);
        PaintInfo();
        PaintShip();
        PaintCaptain();
        PaintTotals();
    }

    void PaintInfo()
    {
        switch (_info)
        {
            case Tab.Ship:
                Pic(0xb222, 66, 47);
                int cls = -1;
                if (_shown >= 0)
                {
                    var s = _r.Ships[_shown];
                    cls = s.Class - 1;
                    Text(6, S[s.Name], 66, 49, 0x5e6ad1);
                    Text(5, S[s.Type], 66, 69, 0x9175a2);
                    for (int i = 0; i < 3; i++)
                    {
                        Pic(0xb276 + i, 260 + 23 * i, 108, 0xb272);
                        uint col = i == 0 ? 0xff0000u : i == 1 ? 0xfafa3cu : 0x0000ff;
                        int unit = CrewDevice(s, 5 + i) is >= 0 and var u ? _r.Devices[u].Count : 0;
                        Text(4, (Max(s, 5 + i) * unit).ToString(), 261 + 23 * i, 80, col);
                        Text(4, (Min(s, 5 + i) * unit).ToString(), 261 + 23 * i, 135, col);
                    }
                    Text(6, s.Cost + "C", 259, 51, 0xe356ff);
                }
                // silhouettes of the five classes, the shown one lit
                for (int i = 0, x = 64; i < 5; i++)
                {
                    int pic = (_c.Side == 1 ? 0xb3b8 : 0xb39a) + 2 * i + (i == cls ? 1 : 0);
                    if (_shown == 22 && i == 0) pic = 0xb399;      // the Sabre has its own
                    x += Pic(pic, x, 82, 0xb200).W;
                }
                break;
            case Tab.Captain:
                Pic(0xb223, 66, 47);
                if (_shown < 0) break;
                var c = _c.Captain(_shown);
                Pic(0xb26c + c.Rank, 190, 50, 0xb200);
                Text(6, S[0x47b + c.Rank], 66, 49, 0x85308f);
                Text(6, S[c.FullName], 66, 69, 0xc27dcf);
                Text(6, CaptainCost(_shown) + "C", 259, 51, 0x85308f);
                Pic(0xb01 + c.Portrait, 273, 82, 0xb00);
                Text(5, $"Max Class {_r.MaxClassOf(c)}", 66, 90, 0x9175a2);
                Text(5, $"Experience Rating {c.Experience}", 66, 107, 0x2d75a2);
                break;
            case Tab.Crew:
                Pic(0xb224, 66, 47);
                if (_shown < 0) break;
                (int name, int text, uint tint) = _shown == 0 ? (0x3ba, 0x3bb, 0x231b94u) : _shown == 1 ? (0x3bc, 0x3bd, 0xcea03bu) : (0x369, 0x3bf, 0xbc2a29u);
                Text(6, S[name], 66, 49, tint);
                Box(5, S[text], 66, 69, 191, 76, 0x9175a2, 16);
                int dev = CrewDevice(7 - _shown);
                if (dev >= 0) Text(6, _r.Devices[dev].Cost + "C", 259, 51, 0x9175a2);
                Pic(0xb273 + _shown, 250, 80, 0xb272);
                break;
            case Tab.Device:
                Pic(0xb224, 66, 47);
                if (_shown < 0) break;
                var d = _r.Devices[_shown];
                Text(6, S[d.Name], 66, 49, 0x1b99a8);
                Pic(0xc21 + d.Icon, 252, 90, 0xc00);
                Box(5, S[d.Description], 66, 69, 191, 76, 0x9175a2, 15);
                Text(6, d.Cost + "C", 259, 51, 0x9175a2);
                break;
            case Tab.Ability:
                Pic(0xb224, 66, 47);
                var a = _r.Abilities.Find(a => a.Id == _shown);
                if (a == null) break;
                Pic(0xb29d + a.Picture, 253, 70, 0xb272);
                Text(6, S[a.Name], 66, 49, 0xffffff);
                break;
        }
    }

    void PaintShip()
    {
        Text(4, S[0x5b6], 259, 172, 0x95d8f3);
        Text(7, S[0x364], 254, 193, 0x3983a0); Text(7, S[0x363], 254, 213, 0x3983a0); Text(7, S[0x5b7], 254, 235, 0x3983a0);
        for (int i = 0; i < 3; i++) Pic(0xb246, 332, 191 + 22 * i);
        for (int i = 0; i < _equipment.Length; i++) _equipment[i].Hidden = i >= Equipment().Count;
        if (Ship is not { } s) return;
        for (int i = 0; i < 3; i++)
        {
            Pic(0xb276 + i, 378 + 16 * i, 275, 0xb272);
            Text(5, CrewCount(5 + i).ToString(), i == 0 ? 380 : i == 1 ? 394 : 410, 300, i == 0 ? 0xff0000u : i == 1 ? 0xfafa3cu : 0x0000ff);
        }
        Text(8, S[Slot.Name], 87, 160, 0x99c5ff);
        Pic(0xa00 + Slot.Ship, 70, 193, 0x900);
        Text(4, S[1465 + s.Class], 75, 310, 0x797979);
        float Sum(int kind) => s.Devices.Where(d => _r.Devices[d].Kind == kind).Sum(d => _r.Devices[d].Value);
        // 0x46edc0: relative to the best values (0x4e4c44, 0x4eb8b8, 0x4e4c48)
        Rating(332, 396, 0xb232, 0, 189, Sum(2) / 96);
        Rating(332, 396, 0xb232, 1, 212, Sum(0) / 80);
        Rating(332, 396, 0xb232, 2, 234, s.Speed / 14);
        var e = Equipment();
        for (int i = 0; i < Math.Min(e.Count, _equipment.Length); i++) Pic(0xc01 + _r.Devices[e[i]].Icon, _equipment[i].X, _equipment[i].Y, 0xc00);
    }

    /// <summary>Bar and number picture for a value of 0..1.</summary>
    void Rating(int x, int numberX, int numbers, int row, int numberY, float value)
    {
        int v = Math.Clamp((int)(value * 10), 1, 10);
        Pic(numbers + v - 1, numberX, numberY);
        // the filled bar is a picture moved behind a window of 60x17
        int shift = v * 6 - 60;
        PicPart(0xb247, x + shift, 191 + 22 * row, new Rect2(-shift, 0, 60, 17));
    }

    void PaintCaptain()
    {
        Text(4, S[0x5b8], 530, 172, 0x95d8f3);
        Text(7, S[0x369], 446, 193, 0x3983a0); Text(7, S[0x367], 446, 213, 0x3983a0); Text(7, S[0x5b9], 446, 235, 0x3983a0);
        for (int i = 0; i < 3; i++) Pic(0xb246, 524, 191 + 22 * i);
        var c = Slot.Captain < 0 ? null : _c.Captain(Slot.Captain);
        for (int i = 0; i < _abilities.Length; i++)
        {
            var w = _abilities[i];
            w.Hidden = c == null || i >= c.Abilities.Length;
            if (w.Hidden) continue;
            if (_r.Abilities.Find(a => a.Id == c!.Abilities[i]) is { } a) Pic(0xb279 + a.Picture, w.X, w.Y, 0xb272);
            if (w.Hover) Describe(Tab.Ability, c!.Abilities[i]);
        }
        if (c == null) return;
        Pic(0xb3e + c.Portrait, 627, 191, 0xb00);
        Text(8, c.Name, 615, 160, 0x99c5ff);
        Pic(0xb26c + c.Rank, 679, 309, 0xb200);
        Text(4, S[0x47b + c.Rank], 615, 310, 0x797979);
        Rating(524, 588, 0xb23c, 0, 188, c.Command / 75);
        Rating(524, 588, 0xb23c, 1, 211, c.Tactical / 55);
        Rating(524, 588, 0xb23c, 2, 233, c.Experience / 5000f);
    }

    void PaintTotals()
    {
        // a new ship or captain blinks for 75 ticks, then the lights run to the middle and along the credits (0x471ac2)
        bool Blink(double since) => Time - since < 1.25 && (int)((Time - since) * 4) % 2 == 0;
        static int Run(double t, int perSecond, int frames) => t > 0 && t * perSecond < frames ? (int)(t * perSecond) : 0;
        Pic(0xb24b + Run(Time - _shipFlash - 1.25, 30, 9), 171, 326);
        Text(8, (Ship?.Cost ?? 0) + "C", 116, 324, Blink(_shipFlash) ? 0xffffffu : 0x7972e4);
        Pic(0xb254 + Run(Time - _captainFlash - 1.25, 30, 7), 559, 327);
        Text(8, CaptainCost(Slot.Captain) + "C", 657, 324, Blink(_captainFlash) ? 0xffffffu : 0xa798d3);
        Text(8, Cost(Slot) + "C", 430, 325, 0xbdb9f6, 1);
        Text(7, S[873], 358, 327, 0xbcafff, 1);
        Text(7, S[1120], 490, 327, 0xbcafff, 1);
        Text(8, _c.Credits + "C", 430, 550, 0xeb1026, 1);
        uint col = UiArt.Dominion ? 0xeb1026u : 0x2e020a;
        Text(6, S[0x45d], 338, 555, col, 1);
        Text(6, S[0x2d9], 522, 555, col, 1);
        double sold = Time - Math.Max(_shipFlash, _captainFlash) - 2.1;     // the total counts for 35 frames before
        int k = Run(sold, 6, 6);
        Pic(0xb25b + k, 215, 553);
        Pic(0xb25b + (sold is > 0 and < 1 ? 5 - k : 0), 564, 553);
    }
}
