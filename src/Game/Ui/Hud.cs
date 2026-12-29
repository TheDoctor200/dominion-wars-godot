using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DW.Game.Ui;

/// <summary>The command panel of a mission (set up in 0x479c60, state in 0x47a900). Shows an <see cref="IHudModel"/> and raises
/// orders; it changes nothing itself. Put it on the screen with <see cref="Create"/>, below <see cref="Screens"/> in the tree.</summary>
public sealed partial class Hud : Page
{
    // left and top edges of the parts, 0x401860 and 0x479c60
    const int Tabs = 164, Top = 446, Window = 164, Low = 497, RingTop = 421, MapTop = 430;
    // A wider window than the original's: speed, weapons and ring keep their size at the right edge, the ship window gets two thirds of
    // the added width, the transporter the rest up to 100 (a third of it for the crew or cargo on the left, two thirds for the target's
    // boxes): larger boxes would only be empty.
    int TransExtra => Math.Min(100, Extra / 3);
    int LeftExtra => TransExtra / 3;
    int TargetExtra => TransExtra - LeftExtra;
    int Trans => Window + WindowWidth;
    int Speed => 502 + Extra;
    int Arms => 555 + Extra;
    int Ring => 626 + Extra;
    int TabX(int i) => Tabs + (Ring - Tabs) * i / 6;
    /// <summary>Width of the ship window; it is 103 high.</summary>
    public int WindowWidth => 160 + Extra - TransExtra;
    const int MapX = 82, MapY = 515, MapR = 78;

    readonly IHudModel _model;
    readonly List<Widget> _command = [], _enemy = [], _ship = [], _crew = [], _cargo = [], _fetch = [];
    int _first, _firstCargo, _firstTheirs, _blink;
    bool _enemyRing, _cargoPage;
    float _zoom;
    int _zoomTicks, _lastTick;
    /// <summary>Cuts the nebulae off at the map's edge.</summary>
    readonly Control _map = new() { Position = new Vector2(0, MapTop), Size = new Vector2(165, 170), ClipContents = true, ShowBehindParent = true, MouseFilter = MouseFilterEnum.Ignore };
    Widget _in = null!, _out = null!;
    static UiPic? _frame;
    static bool _frameSide;

    /// <summary>An order for the selected ships.</summary>
    public event Action<HudOrder>? Ordered;
    /// <summary>A tab was clicked: ship id, Shift held. While <see cref="Picking"/> it may be the target.</summary>
    public event Action<int, bool>? ShipClicked;
    /// <summary>A tab was double-clicked: move the camera there (0x419a00).</summary>
    public event Action<int>? ShipDoubleClicked;
    /// <summary>The minimap was clicked: world x/z, id of the object there or 0, button. Left: attack it or fly there (0x45a040); right: move the camera (0x419720).</summary>
    public event Action<Vector2, int, MouseButton>? MapClicked;
    /// <summary>The next click in the world, on a tab or the map has to pick a target; answer with <see cref="PickTarget"/> or <see cref="CancelPick"/>.</summary>
    public event Action<HudPick>? PickChanged;

    public HudPick Picking { get; private set; }

    HudShip? Ship => _model.Active;

    public static Hud Create(Node parent, IHudModel model)
    {
        var hud = new Hud(model);
        var canvas = new UiCanvas { Hit = p => hud.Covers(p - hud.Position) };
        parent.AddChild(canvas);
        canvas.Show(hud);
        return hud;
    }

    public Hud(IHudModel model)
    {
        _model = model;
        _zoom = model.MapRadius;
        AddChild(_map);
        _map.Draw += DrawMap;
    }

    protected override bool Fills => true;

    /// <summary>Builds the widgets again: nearly all of them move with the width.</summary>
    public override void Place()
    {
        base.Place();
        foreach (var w in Widgets) w.Tip = "";      // the mouse may still rest on an old one
        foreach (var list in new[] { Widgets, _command, _enemy, _ship, _crew, _cargo, _fetch }) list.Clear();
        _frames.Clear();
        AddMap();
        AddTabs();
        AddSpeed();
        AddWeapons();
        AddCommandRing();
        AddEnemyRing();
        AddTransport();
        HideParts();      // they may be drawn before the next _Process
    }

    /// <summary>Without a ship its widgets have nothing to draw.</summary>
    void HideParts()
    {
        foreach (var w in _ship) w.Hidden = Ship == null;
        foreach (var w in _command) w.Hidden = Ship == null || _enemyRing;
        foreach (var w in _enemy) w.Hidden = Ship == null || !_enemyRing;
        foreach (var w in _crew) w.Hidden = Ship == null || _cargoPage;
        foreach (var w in _cargo) w.Hidden = Ship == null || !_cargoPage;
    }

    /// <summary>Where the panel begins, in the window: nothing of the mission is seen below.</summary>
    public float ViewBottom => (Canvas * new Vector2(0, Top)).Y;
    Transform2D Canvas => ((UiCanvas)GetViewport().GetParent()).GetGlobalTransform();

    /// <summary>What the panel has at a place of the window: false if the mission is seen there, else the ship of the tab, or the object (0: none) and the world position on the map.</summary>
    public bool Under(Vector2 window, out int id, out Vector2? world)
    {
        var p = Canvas.AffineInverse() * window;
        (id, world) = (0, null);
        if (OnMap(p)) (id, world) = (BlipAt(p), WorldAt(p));
        else if (At(p) is { } tab && IsTab(tab) && TabShip(tab) is { } s) id = s.Id;
        return Covers(p);
    }

    /// <summary>True where the panel is, false where the mission is seen.</summary>
    public bool Covers(Vector2 p) => At(p) != null || p.X >= 0 && p.X < Size.X && (p.Y >= Low || p.Y >= Top && p.X >= Tabs || p.Y >= MapTop && p.X < 165)
        || p.DistanceTo(new Vector2(Ring + 85, RingTop + 84)) < 84;

    /// <summary>The player clicked an object while <see cref="Picking"/>: raises the order (0x45a8a0, 0x499710, 0x47c7c0). The mission checks first whether it is a valid target.</summary>
    public void PickTarget(int id)
    {
        int code = Picking switch { HudPick.Scan => 0x12, HudPick.Transport => 0x14, HudPick.Guard => 7, _ => 0 };
        CancelPick();
        if (code != 0) Order(code, id);
    }

    public void ShowEnemyRing(bool on) => _enemyRing = on;

    public void CancelPick() => Pick(HudPick.None);

    void Pick(HudPick pick)
    {
        if (pick == Picking) return;
        Picking = pick;
        PickChanged?.Invoke(pick);
    }

    void Order(int code, float a = 0, float b = 0, float c = 0, int sound = 0)
    {
        if (sound != 0) Screens.Sound(sound);
        Ordered?.Invoke(new HudOrder(code, a, b, c));
    }

    // ---- state from the model, once per frame

    public override void _Process(double delta)
    {
        base._Process(delta);
        _map.QueueRedraw();
        if (UiArt.Dominion != _frameSide) _frame = null;
        _blink = Ticks / 15 % 2;
        for (; _lastTick < Ticks; _lastTick++) Zoom();
        if (Ship == null) { _enemyRing = false; CancelPick(); }
        HideParts();
        _first = Math.Clamp(_first, 0, Math.Max(0, _model.Fleet.Count - 6));
        _firstCargo = Math.Clamp(_firstCargo, 0, Math.Max(0, (Ship?.Cargo.Count ?? 0) - 2));
        _firstTheirs = Math.Clamp(_firstTheirs, 0, Math.Max(0, (_model.Transport?.Cargo.Count ?? 0) - 3));
        PlaceTarget();
    }

    /// <summary>Zoom while the button is held, faster and faster (0x45a430, once per frame there).</summary>
    void Zoom()
    {
        int dir = _in.Pressed && _in.Hover ? -1 : _out.Pressed && _out.Hover ? 1 : 0;
        _zoomTicks = dir == 0 ? 0 : _zoomTicks + 1;
        _zoom = Math.Clamp(_zoom + dir * _zoomTicks * 300, Math.Min(10000, _model.MapRadius), _model.MapRadius);
    }

    // ---- minimap, 0x4590c0

    void AddMap()
    {
        Add(new Widget { Id = 0x64, X = 0, Y = MapTop, W = 165, H = 170, Draw = _ => { }, Click = () => { } });
        var sweep = Add(new Widget { Id = 0x62, X = 2, Y = MapTop - 15, Pic = 0xb606, Tip = S[0x4d3], Click = () => Order(0x13, sound: 0x5d6) });
        sweep.Draw = w => Sensor(w, 0xb617, 7, 2, HudDamage.Sweep, false, Ship is not { CanSweep: true });
        var scan = Add(new Widget { Id = 0x61, X = 81, Y = MapTop - 15, Pic = 0xb624, Tip = S[0x4d4] });
        scan.Click = () => { Screens.Sound(0x5d5); Pick(Picking == HudPick.Scan ? HudPick.None : HudPick.Scan); };
        scan.Draw = w => Sensor(w, 0xb633, 6, 3, HudDamage.Scan, Picking == HudPick.Scan, Ship == null);
        Add(new Widget { Id = 0x67, X = 5, Y = MapTop + 7, Pic = 0xb648, Tip = S[0x5df], Click = () => Screens.Open(new EscapeDialog()) });
        _in = Add(new Widget { Id = 0x68, X = 121, Y = MapTop + 6, Pic = 0xb651, Tip = S[0x4d6], Click = () => { } });
        _out = Add(new Widget { Id = 0x69, X = 142, Y = MapTop + 6, Pic = 0xb65a, Tip = S[0x4d7], Click = () => { } });
    }

    /// <summary>Button with a light running over it while the mouse is on it (0x45a5d0, 0x45a6e0).</summary>
    void Sensor(Widget w, int light, int frames, int ticks, HudDamage part, bool on, bool disabled)
    {
        (w.Selected, w.Disabled) = (on, disabled);
        Pic(w.Pic + State(w), w.X, w.Y, tint: Damaged(part));
        Pic(light + (w.Hover && !on && !disabled ? Ticks / ticks % frames : 0), w.X, w.Y);
    }

    static int State(Widget w) => w.Disabled ? 0 : w.Selected || w.Pressed && w.Hover ? 2 : w.Hover ? 1 : 0;

    Color? Damaged(HudDamage part) => Ship is { } s && (s.Damaged & part) != 0 ? Rgb(0xff0101) : null;

    /// <summary>The map follows the camera but never shows more of the outside than the widest zoom.</summary>
    Vector2 Center => _model.MapCenter.LimitLength(Math.Max(0, _model.MapRadius - _zoom));

    Vector2 ToMap(Vector2 world)
    {
        var d = (world - Center) * MapR / _zoom;
        return new Vector2(MapX + d.X, MapY - d.Y);
    }

    static float IconSize(HudBlip b, float scale) => b.Icon switch
    {
        HudIcon.Ship => scale * 4096 < 5 ? 2 : Math.Min(32, scale * 4096),    // 0x458920
        HudIcon.Nebula => scale * 128 * b.Size * 0.02f,     // 0x458c10
        HudIcon.Planet => Math.Max(4, scale * 128 * b.Size * 0.025f),   // 0x458e70
        HudIcon.Star => Math.Clamp(scale * 2048, 2, 32),
        HudIcon.Dot => 2,
        _ => 12,
    };

    void DrawMap()
    {
        float scale = MapR / _zoom;
        _map.DrawSetTransform(new Vector2(0, -MapTop));
        _map.DrawRect(new Rect2(0, MapTop, 165, 170), Colors.Black);
        // 0x431300: a cross for every fifth cell of 3000 units, fixed to the corner; red outside the playing field
        for (float y = -0.5f; y * 3000 * scale < 170; y += 5)
            for (float x = -0.5f; x * 3000 * scale < 165; x += 5)
            {
                float px = x * 3000 * scale, py = MapTop + y * 3000 * scale, d = 15000 * scale;
                var cell = Center + new Vector2(px + d / 2 - MapX, MapY - py - d / 2) / scale;
                var c = Rgb(cell.Length() > _model.MapRadius ? 0x440000u : 0x222222u);
                if (px + d / 2 < 164) _map.DrawRect(new Rect2(Mathf.Round(px + d / 2), py, 1, d), c);
                _map.DrawRect(new Rect2(px, Mathf.Round(py + d / 2), Math.Min(d, 165 - px), 1), c);
            }
        foreach (var b in _model.Blips.OrderBy(b => b.Icon != HudIcon.Nebula))
        {
            var at = ToMap(b.Position);
            float size = IconSize(b, scale);
            if (at.DistanceTo(new Vector2(MapX, MapY)) > MapR + size / 2) continue;
            var icon = size < 5 && b.Icon is HudIcon.Ship or HudIcon.Star || size <= 4 && b.Icon == HudIcon.Planet ? HudIcon.Dot : b.Icon;
            Icon(icon, at, size, b.Icon == HudIcon.Ship ? b.Heading : 0, b.Selected ? b.Color.Lightened(0.4f) : b.Color);
        }
        foreach (var b in _model.Blips)
            if (b.Range > 0) Circle(ToMap(b.Position), b.Range * scale, Rgb(b.Selected ? 0x2821b6u : 0x423a50u));
        Icon(HudIcon.Camera, ToMap(_model.Camera), 17.68f, _model.CameraHeading, Rgb(0x3fe2f7));
        _map.DrawTexture(Frame().Texture, new Vector2(0, MapTop));
    }

    void Icon(HudIcon icon, Vector2 at, float size, float angle, Color color)
    {
        _map.DrawSetTransform(at - new Vector2(0, MapTop), angle);
        size *= Mathf.Sqrt2;    // 0x4ad160 gets half the diagonal
        _map.DrawTextureRect(UiArt.Get(0xbf14 + 3 * (int)icon).Texture, new Rect2(-size / 2, -size / 2, size, size), false, color);
        _map.DrawSetTransform(new Vector2(0, -MapTop));
    }

    /// <summary>Only the part inside the round map.</summary>
    void Circle(Vector2 at, float r, Color color)
    {
        var centre = new Vector2(MapX, MapY);
        for (int i = 0; i < 48; i++)
        {
            Vector2 a = at + Vector2.FromAngle(i * Mathf.Tau / 48) * r, b = at + Vector2.FromAngle((i + 1) * Mathf.Tau / 48) * r;
            if (a.DistanceTo(centre) < MapR && b.DistanceTo(centre) < MapR) _map.DrawLine(a, b, color);
        }
    }

    /// <summary>The frame round the map; black is transparent there (colour key 0, 0x458270).</summary>
    static UiPic Frame()
    {
        if (_frame != null) return _frame;
        var p = UiArt.Get(0xbf02);
        var rgba = (byte[])p.Rgba.Clone();
        for (int i = 0; i < rgba.Length; i += 4) if (rgba[i] == 0 && rgba[i + 1] == 0 && rgba[i + 2] == 0) rgba[i + 3] = 0;
        _frameSide = UiArt.Dominion;
        return _frame = new UiPic { Texture = ImageTexture.CreateFromImage(Image.CreateFromData(p.W, p.H, false, Image.Format.Rgba8, rgba)), Rgba = rgba, X = 0, Y = 0, W = p.W, H = p.H };
    }

    bool OnMap(Vector2 p) => At(p) is { Id: 0x64 } && p.DistanceTo(new Vector2(MapX, MapY)) <= MapR;
    Vector2 WorldAt(Vector2 p) => Center + new Vector2(p.X - MapX, MapY - p.Y) * _zoom / MapR;

    int BlipAt(Vector2 p)
    {
        float scale = MapR / _zoom;
        return _model.Blips.Where(b => b.Icon != HudIcon.Nebula && (Picking == HudPick.None || b.Id != Ship?.Id) && (ToMap(b.Position) - p).Abs() is var d && Math.Max(d.X, d.Y) <= Math.Max(4, IconSize(b, scale) / 2))
            .OrderBy(b => ToMap(b.Position).DistanceSquaredTo(p)).FirstOrDefault().Id;
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton { Pressed: true } b)
        {
            if (b.ButtonIndex is MouseButton.Left or MouseButton.Right && OnMap(b.Position)) { MapClicked?.Invoke(WorldAt(b.Position), BlipAt(b.Position), b.ButtonIndex); return; }
            if (b.ButtonIndex == MouseButton.Right) CancelPick();
            if (b is { ButtonIndex: MouseButton.Left, DoubleClick: true } && At(b.Position) is { } tab && IsTab(tab) && TabShip(tab) is { } ship)
            {
                Screens.Sound(0x5d3);
                ShipDoubleClicked?.Invoke(ship.Id);
                return;
            }
        }
        base._GuiInput(e);
    }

    protected override void Wheel(int lines) { if (_cargoPage) _firstCargo += lines; }

    // ---- ship tabs, 0x47b610

    void AddTabs()
    {
        for (int i = 0; i < 6; i++)
        {
            var w = Add(new Widget { Id = 0x59 + i, X = TabX(i), Y = Top, W = TabX(i + 1) - TabX(i), H = 51, Font = 4, Tx = 3, Ty = 2, Align = 0, ColorSet = 2, Draw = DrawTab });
            w.Click = () =>
            {
                if (TabShip(w) is { } s) ShipClicked?.Invoke(s.Id, Input.IsKeyPressed(Godot.Key.Shift));
            };
        }
        Add(new Widget { Id = 0x5f, X = Ring - 2, Y = Top - 13, Pic = 0xb736, Click = () => _first-- });
        Add(new Widget { Id = 0x60, X = Ring + 10, Y = Top - 13, Pic = 0xb739, Click = () => _first++ });
    }

    static bool IsTab(Widget w) => w is { Id: >= 0x59 and <= 0x5e };
    HudShip? TabShip(Widget w) => w.Id - 0x59 + _first is var i && i < _model.Fleet.Count ? _model.Fleet[i] : null;

    void DrawTab(Widget w)
    {
        var s = TabShip(w);
        (w.Disabled, w.Selected, w.Text) = (s == null, s is { Selected: true }, s?.Captain ?? "");
        int more = w.W - 77;
        Wider(0xb708 + State(w), w.X, w.Y, 20, more);
        DrawWidget(w);
        if (s == null) return;
        Schematic(s.Hull, w.X + 0x29 + more, w.Y + 7);
        Pic(0xa17b + s.Portrait, w.X + 3, w.Y + 0x16);
        Shields(s.Hull, w.X + 0x25 + more, w.Y + 4);
        for (int i = 0; i < 6; i++) Pic((SpeedOf(i) == s.OrderedSpeed ? 0xb72a : 0xb724) + i, w.X + 0x17, w.Y + 0x16);   // 0x47b4b0
    }

    /// <summary>The rows from top to bottom: warp ... stop.</summary>
    static HudSpeed SpeedOf(int row) => HudSpeed.Warp - row;

    /// <summary>Outline of the ship coloured by its four sections, 0x47b290: sixteen pictures per ship, four per section; a lost section is missing. Stations have none.</summary>
    void Schematic(HudHull h, int x, int y)
    {
        if (!UiArt.Has((0xab0 + h.Class) * 16)) return;
        ReadOnlySpan<(int, float)> parts = [(0, h.Command), (4, h.Hull), (12, h.Engine2), (8, h.Engine1)];
        foreach (var (first, v) in parts)
            if (v > 0) Pic((0xab0 + h.Class) * 16 + first + (v >= 0.25f ? Math.Clamp((int)((1 - v) * 4), 0, 3) : 3), x, y);
    }

    static readonly uint[] Charge = [0x00ff00, 0x008000, 0xffff05, 0xe6ff05, 0xff0000, 0x800000, 0x400000, 0x200000, 0x202020];     // 0x4e80e4
    static Color ChargeColor(float v) => Rgb(Charge[Math.Clamp((int)((1 - v) * 8), 0, 8)]);

    void Shields(HudHull h, int x, int y)
    {
        for (int i = 0; i < h.Arcs; i++)
        {
            Pic(0xbb50 + i, x, y, tint: ChargeColor(h.Fore));
            Pic(0xbb59 + i, x, y + 0x18, tint: ChargeColor(h.Aft));
        }
    }

    /// <summary>A picture made wider by repeating one column. The columns are chosen so that they cut only straight lines in the pictures of both sides, no matter which state.</summary>
    void Wider(int id, int x, int y, int column, int more, Color? tint = null)
    {
        if (more == 0) { Pic(id, x, y, tint: tint); return; }     // the parts differ by a shade where the filter meets their edges
        var p = UiArt.Get(id);
        (x, y) = (x + p.X, y + p.Y);
        void Part(int from, int to, int at, int width) => DrawTextureRectRegion(p.Texture, new Rect2(x + at, y, width, p.H), new Rect2(from, 0, to - from, p.H), tint);
        Part(0, column, 0, column);
        Part(column, column + 1, column, 1 + more);
        Part(column + 1, p.W, column + 1 + more, p.W - column - 1);
    }

    // ---- everything without a widget of its own

    protected override void Paint()
    {
        if (Ship != null) DrawRect(new Rect2(Trans, Low, Ring - Trans, 103), Colors.Black);
        // the ring's picture leaves a column open on the Dominion's side; the original shows space there, and 4:3 stays as it was
        if (Ship != null && Extra > 0) DrawRect(new Rect2(Ring, Top, Size.X - Ring, 600 - Top), Colors.Black);
        DrawWindow();
        if (Ship is not { } s) return;
        Pic(0xb402, Speed, Low);
        Pic(0xbd01, Arms, Low);
        if (!_enemyRing)    // 0x47c6b0
        {
            Pic(0xbb00, Ring, RingTop);
            if (UiArt.Has(0xa356 + s.Hull.Class)) Pic(0xa356 + s.Hull.Class, Ring + 0x3d, RingTop + 0x31);
        }
        else                // 0x47cfb0
        {
            Pic(0xb882, Ring, RingTop);
            if (_model.Enemy is not { } e) return;
            Shields(e, Ring + 0x43, RingTop + 0x3c);
            Schematic(e, Ring + 0x47, RingTop + 0x40);
        }
    }

    protected override void PaintOver()
    {
        int y = 30;         // 0x494fc0
        foreach (var (text, color) in _model.Messages) y += 6 + 16 * UiFont.Get(6).DrawBox(this, text, (int)Size.X / 4, y, (int)Size.X / 2, 32, color, 16, 1);
    }

    // ---- ship window, 0x47dfe0

    static readonly uint[,] BarColors = { { 0xe8de4d, 0x4ee5e7, 0x77b8e6, 0xa4b0b9, 0xd6cca1, 0x6ea4f0 }, { 0x0196ff, 0xa59ec5, 0xcf85e2, 0xb7aeb9, 0x8edd8a, 0x6ea4f0 } };
    static readonly int[] BarSystem = [2, 1, 3, 0, 0, 4];

    /// <summary>Picture (<see cref="WindowWidth"/> x 103) of the object in the ship window, seen by a camera of its own; the mission renders it. Null: black.</summary>
    public Texture2D? View { get; set; }

    void DrawWindow()
    {
        var area = new Rect2(Window, Low, WindowWidth, 103);
        DrawRect(area, Colors.Black);
        if (View != null) DrawTextureRect(View, area, false);
        Wider(0xb501, Window, Low, 80, WindowWidth - 160);
        int middle = Window + WindowWidth / 2;
        if (_model.Shown is not { } o) return;
        if (o.Bars.Count == 0)
        {
            Text(5, o.Name, middle, Low + 3, 0x7878ff, 1);
            if (!o.Habitable) return;
            Text(4, S[0x4df], middle, Low + 0x12, 0x7878ff, 1);
            Text(4, S[0x4e0], middle, Low + 0x1d, 0x7878ff, 1);
            return;
        }
        Text(5, o.Level > 0 ? $"{o.Name} (Class {o.Level})" : o.Name, Window + 0x18, Low + 3, 0xfafafa);
        for (int i = 0; i < o.Bars.Count; i++)
        {
            bool aimed = _model.Enemy != null && Ship is { Target: > 0 } s && BarSystem[i] == s.Target && _blink == 1;
            uint c = aimed ? 0xff0000 : BarColors[UiArt.Dominion ? 1 : 0, i];
            int y = Low + 0x18 + 12 * i, full = (int)(o.Bars[i].Value * 100), max = (int)(o.Bars[i].Max * 100);
            Text(4, S[0x4d8 + i], Window + 0x2a, y, c, 2);
            DrawRect(new Rect2(Window + 0x2c, y + 3, full, 4), Rgb(c));
            if (max > full) DrawRect(new Rect2(Window + 0x2c + full, y + 3, max - full, 4), Rgb(c) * new Color(0.5f, 0.5f, 0.5f));
        }
    }

    // ---- speed, 0x47d9c0

    void AddSpeed()
    {
        for (int i = 0; i < 6; i++)
        {
            var speed = SpeedOf(i);
            _ship.Add(Add(new Widget
            {
                Id = 0x4c + i, X = Speed + 2, Y = Low + 2 + 17 * i, W = 52, H = 17, Font = 5, Tx = 7, Ty = 2, ColorSet = 1, Text = S[1181 + 2 * i],
                Tip = i == 0 ? "" : S[0x49e + 2 * i], Draw = w => DrawSpeed(w, speed),
                Click = () =>
                {
                    if (speed == HudSpeed.Warp) Order(3);
                    else if (speed == HudSpeed.Full) Order(2);
                    else Order(1, 1.5f * (int)speed);
                    if (speed == HudSpeed.Stop) Order(0xe);
                },
            }));
        }
    }

    void DrawSpeed(Widget w, HudSpeed speed)
    {
        var s = Ship!;
        bool warp = speed == HudSpeed.Warp, stop = speed == HudSpeed.Stop;
        w.Selected = s.OrderedSpeed == speed;
        w.Disabled = speed > s.ClassSpeed;
        bool grey = w.Disabled || speed > s.MaxSpeed;
        int state = w.Selected ? 2 : grey ? 3 : w.Hover ? 1 : 0;
        int pic = (stop ? 0xb414 : warp ? 0xb418 : 0xb410) + state, two = warp ? 2 : 0;
        int light = stop ? 0xb430 + state : s.Speed == speed ? 0xb40c + two : s.OrderedSpeed >= speed ? 0xb40b + two : warp ? 0xb43a : 0xb424;
        var tint = (s.Damaged & (warp ? HudDamage.Warp | HudDamage.Engines : stop ? 0 : HudDamage.Engines)) != 0 ? Rgb(0xff0000) : (Color?)null;
        Pic(pic, w.X, w.Y, tint: tint);
        Pic(light, w.X, w.Y, tint: tint);
        DrawWidget(w);
    }

    // ---- weapons, 0x47bd60 and 0x47c050

    void AddWeapons()
    {
        _ship.Add(Add(new Widget { Id = 0x56, X = Arms, Y = Low + 1, Pic = 0xbd02, Draw = DrawTorpedoes, Click = () => Order(0x1f, Ship!.TorpedoesArmed ? 0 : 1, sound: 0x5d5) }));
        _ship.Add(Add(new Widget { Id = 0x57, X = Arms, Y = Low + 52, Pic = 0xbd05, Draw = DrawPhasers, Click = () => Order(0x20, Ship!.PhasersArmed ? 0 : 1, sound: 0x5d5) }));
    }

    void Weapon(Widget w, bool armed, bool has, HudDamage part, int textY)
    {
        (w.Selected, w.Disabled) = (armed, !has);
        Pic(w.Pic + (w.Hover && has ? 1 : armed ? 2 : 0), w.X, w.Y, tint: Damaged(part));
        Text(4, S[0x4c3], w.X + 0xc, w.Y + textY, 0xa5e3e8);
        Text(4, S[0x2ec], w.X + 6, w.Y + textY + 13, armed ? 0xa5e3e8u : 0x646464);
        Text(4, S[0x2ed], w.X + 0x14, w.Y + textY + 13, armed ? 0x646464u : 0xa5e3e8);
    }

    void DrawTorpedoes(Widget w)
    {
        var s = Ship!;
        w.Tip = S[s.TorpedoesArmed ? 0x4c1 : 0x4c2];
        Weapon(w, s.TorpedoesArmed, s.Torpedoes != null, HudDamage.Torpedoes, 8);
        for (int i = 0; i < 2 && i < s.Torpedoes?.Length; i++)
            DrawRect(new Rect2(w.X + 0x29, w.Y + 0xb + 16 * i, (int)(s.Torpedoes[i] * 21), 5), s.Torpedoes[i] >= 1 ? new Color(0.99f, 0.196f, 0.196f) : new Color(0.86f, 0.157f, 0.157f));
    }

    void DrawPhasers(Widget w)
    {
        var s = Ship!;
        w.Tip = S[s.PhasersArmed ? 0x4bf : 0x4c0];
        Weapon(w, s.PhasersArmed, s.Phasers != null, HudDamage.Phasers, 12);
        int run = Ticks / 13 % Math.Max(1, s.Phasers?.Length ?? 0);     // 0x47d4f0
        for (int i = 0; i < 6 && i < s.Phasers?.Length; i++)
        {
            bool full = s.Phasers[i] >= 1;
            DrawRect(new Rect2(w.X + 0x28, w.Y + 5 + 6 * i, (int)(s.Phasers[i] * 21), 2), full ? new Color(0.173f, 0.369f, 1) : new Color(0.133f, 0.29f, 0.784f));
            bool lit = i == run;
            int mark = s.Stance switch { 1 => lit ? 0xbd0c : full ? 0xbd0d : 0xbd0b, 3 => lit ? 0xbd09 : full ? 0xbd0d : 0xbd08, 2 when lit => 0xbd09, _ => full ? 0xbd0a : 0xbd08 };
            Pic(mark, w.X + 0x3d, w.Y + 5 + 6 * i);
        }
    }

    // ---- command ring, 0x47c850

    Widget Seg(List<Widget> ring, int id, int x, int y, int pic, int tip, Action click, Func<HudShip, bool>? selected = null, Action<Widget>? draw = null)
    {
        var w = Add(new Widget { Id = id, X = Ring + x, Y = RingTop + y, Pic = pic, PixelHit = true, Tip = tip == 0 ? "" : S[tip], Click = click });
        w.Draw = _ => { w.Selected = selected?.Invoke(Ship!) ?? false; if (draw != null) draw(w); else DrawWidget(w); };
        ring.Add(w);
        return w;
    }

    readonly Dictionary<Widget, (int Frame, int Tick)> _frames = [];

    /// <summary>A counter that runs up to <paramref name="last"/> while <paramref name="up"/> and otherwise back to -1 or, at once, to 0.</summary>
    int Step(Widget w, bool up, int last, int ticks, bool back = false)
    {
        var (frame, tick) = _frames.GetValueOrDefault(w, (back && !up ? -1 : 0, Ticks));
        if (!up && !back) frame = 0;
        else if (Ticks >= tick + ticks) (frame, tick) = (Math.Clamp(frame + (up ? 1 : -1), -1, last), Ticks);
        _frames[w] = (frame, tick);
        return frame;
    }

    void AddCommandRing()
    {
        for (int i = 0; i < 3; i++)     // 0x47cd80
        {
            int range = 5000 * (i + 1), first = 0xbb62 + 6 * i;
            Seg(_command, 0x2a + i, 97, 96, first, 0x4bb + i, () => Order(0x1a, Ship!.Range == range ? 0 : range), s => s.Range == range, w =>
            {
                Pic(first + (w.Hover ? 1 : 0), w.X, w.Y);
                if (Step(w, w.Selected, 3, 10, true) is >= 0 and var f) Pic(first + 2 + f, w.X, w.Y);
            });
        }
        int[] stanceX = [2, 25, 3, 61], stanceY = [144, 118, 93, 132], stanceTip = [0x4ab, 0x4ac, 0x4ae, 0x4ad];
        for (int i = 0; i < 4; i++)
        {
            int stance = i;
            Seg(_command, 0x52 + i, stanceX[i], stanceY[i], 0xbb01 + 3 * i, stanceTip[i], () => Order(0x10, stance, sound: 0x5d7), s => s.Stance == stance);
        }
        Seg(_command, 0x49, 113, 62, 0xbb10, 0x4af, () => Order(0x1d, 0.5f, sound: 0x5d5));
        var boost = Seg(_command, 0x4a, 1, 63, 0xbb0d, 0x4b0, () => Order(0x21, Ship!.ShieldsBoosted ? 0 : 1, sound: 0x5d5), s => s.ShieldsBoosted);
        boost.Draw += w => w.Disabled = !Ship!.CanBoostShields;
        Seg(_command, 0x30, 4, 24, 0xbb13, 0, () => { });      // an empty button in the original too
        Seg(_command, 0x31, 29, 3, 0xbb16, 0x4b5, () => { if (Ship!.PoweredDown) Order(0x1c); else { Order(0xe); Order(0x1c, 3); } }, s => s.PoweredDown, w => Animated(w, 5));
        Seg(_command, 0x32, 66, 0, 0xbb1d, 0x4b7, () => Pick(HudPick.Guard), s => s.Guarding || Picking == HudPick.Guard, w => Animated(w, 8));
        Seg(_command, 0x33, 98, 3, 0xbb28, 0x4b8, () => Order(0x22));
        Seg(_command, 0x34, 120, 25, 0xbb2c, 0x4b9, () => { if (Ship!.CanCloak) Order(0x1e, Ship.Cloaked ? 0 : 1, sound: 0x5d5); }, s => s.Cloaked, DrawCloak);
        foreach (var (id, y, pic, tip, split, sound) in new[] { (0x47, 35, 0xbb3b, 0x4b4, 0.75f, 0x604), (0x48, 89, 0xbb36, 0x4b3, 0.25f, 0x603) })
            Seg(_command, id, 37, y, pic, tip, () => Order(0x1d, split, sound: sound), s => s.Hull.Split == split, w =>
                Pic(pic + (w.Selected ? 4 : w.Hover ? 1 + Ticks / 5 % 3 : 0), w.X, w.Y, tint: Damaged(HudDamage.Shields))).PixelHit = false;    // 0x47c490
        _command.Add(Add(new Widget { Id = 0x4b, X = Ring + 53, Y = RingTop + 38, Draw = DrawShields }));
        _command.Add(Add(new Widget { Id = 0x2e, X = Ring + 136, Y = RingTop + 151, Pic = 0xb8c1, Two = true, Tip = S[0x4be], Click = () => _enemyRing = true }));
    }

    void Animated(Widget w, int frames)    // 0x47c5f0
    {
        if (w.Id == 0x31) w.Tip = S[w.Selected ? 0x4b6 : 0x4b5];
        Pic(w.Pic + (w.Selected ? 2 + Step(w, true, frames - 1, 1) : w.Hover ? 1 : 0), w.X, w.Y);
        if (!w.Selected) Step(w, false, 0, 1);
    }

    void DrawCloak(Widget w)    // 0x47c550
    {
        w.Disabled = !Ship!.CanCloak;
        w.Tip = S[w.Selected ? 0x4ba : 0x4b9];
        int f = Ticks / 5;
        Pic(w.Selected ? 0xbb2f + f % 4 : w.Hover && !w.Disabled ? 0xbb2d + f % 2 : 0xbb2c, w.X, w.Y, tint: Damaged(HudDamage.Cloak));
    }

    void DrawShields(Widget w)      // 0x47b930
    {
        var h = Ship!.Hull;
        for (int i = 0; i < h.Arcs; i++)
        {
            Pic(0xbb40 + i, w.X, w.Y, tint: ChargeColor(h.Fore));
            Pic(0xbb48 + i, w.X, w.Y + 0x35, tint: ChargeColor(h.Aft));
        }
        uint c = (Ship.Damaged & HudDamage.Shields) != 0 ? 0xfa0000u : 0xfafafa;
        Text(5, $"{(int)(h.Split * h.Fore * 100):00}", w.X + 0x1c, w.Y - 1, c);
        Text(5, $"{(int)((1 - h.Split) * h.Aft * 100):00}", w.X + 0x1c, w.Y + 0x4f, c);
    }

    // ---- enemy command ring, 0x47d2d0

    void AddEnemyRing()
    {
        (int Id, int X, int Y, int Pic, int Tip, int Value, bool Spins)[] attacks =
        [
            (0x35, 1, 64, 0xb883, 0x4c9, 2, false), (0x36, 4, 24, 0xb88d, 0x4c5, 1, true), (0x37, 29, 3, 0xb887, 0x4c4, 6, true), (0x38, 66, 0, 0xb893, 0x4c7, 8, false),
            (0x39, 98, 3, 0xb897, 0x4c6, 4, true), (0x3b, 133, 62, 0xb8a1, 0x4ca, 3, false), (0x3c, 61, 132, 0xb8a5, 0x4c8, 5, false),
        ];
        foreach (var a in attacks)
            Seg(_enemy, a.Id, a.X, a.Y, a.Pic, a.Tip, () => Order(0x19, a.Value), s => s.Attack == a.Value, a.Spins
                ? w => Pic(w.Pic + (w.Selected ? 4 : w.Hover ? 1 + Ticks / 5 % 3 : 0), w.X, w.Y) : null);      // 0x47d1c0
        foreach (var (id, x, y, pic) in new[] { (0x3a, 120, 25, 0xb89d), (0x3d, 25, 118, 0xb8a9), (0x3e, 4, 94, 0xb8ad) }) Seg(_enemy, id, x, y, pic, 0, () => { });
        foreach (var (id, x, y, pic, tip, value) in new[] { (0x3f, 51, 36, 0xb8b1, 0x4cb, 1), (0x40, 36, 50, 0xb8b9, 0x4cc, 2), (0x41, 101, 50, 0xb8bd, 0x4cd, 3), (0x42, 49, 100, 0xb8b5, 0x4ce, 4) })
            Seg(_enemy, id, x, y, pic, tip, () => Order(0x1b, Ship!.Target == value ? 0 : value), s => s.Target == value);
        _enemy.Add(Add(new Widget { Id = 0x2f, X = Ring + 136, Y = RingTop + 151, Pic = 0xbb34, Two = true, Tip = S[0x4cf], Click = () => _enemyRing = false }));
    }

    // ---- transporter, 0x496a80 and 0x497430

    static readonly uint[] CrewColors = [0xa81616, 0xa2a850, 0x1352d6];

    void AddTransport()
    {
        // the back is first, below its buttons
        _ship.Add(Add(new Widget { Id = 2, X = Trans, Y = Low, Pic = 0xbc01, Draw = w => { Pic(w.Pic, w.X, w.Y); Wider(0xbc3a, w.X + 0x5f + LeftExtra, w.Y + 0x12, 10, TargetExtra,  Damaged(HudDamage.Transporter)); DrawTarget(); } }));
        var beam = Add(new Widget { Id = 5, X = Trans + 5, Y = Low + 3, Pic = 0xbc02, Click = () => Order(0x23) });
        beam.Draw = w => { w.Disabled = _model.Transport is not { Problems.Count: 0 }; Pic(w.Pic + (w.Disabled ? 3 : State(w)), w.X, w.Y); };     // 0x41e330
        _ship.Add(beam);
        foreach (var (id, x, pic, cargo) in new[] { (4, 73, 0xbc09, true), (3, 123, 0xbc06, false) })
        {
            var w = Add(new Widget { Id = id, X = Trans + TransExtra + x, Y = Low + 3, Pic = pic, Click = () => _cargoPage = cargo });
            w.Draw = _ => { w.Selected = _cargoPage == cargo; DrawWidget(w); };
            _ship.Add(w);
        }
        int[] crewPic = [0xbc12, 0xbc0c, 0xbc0f];
        for (int i = 0; i < 3; i++)
        {
            int n = i, y = Low + 28 + 25 * i;
            var home = Add(new Widget { Id = 0x16 + i, X = Trans + 5, Y = y, Pic = crewPic[i], Click = () => Send(1), RightClick = () => Send(-1) });
            var away = Add(new Widget { Id = 0x19 + i, X = Trans + 61, Y = y - 2, W = 35 + LeftExtra, H = 25, Click = () => Order(0x18, 0, 5 + n, 1), RightClick = () => Order(0x18, 0, 5 + n, -1) });
            home.Draw = w => DrawCrew(w, away, n);
            away.Draw = w => DrawAway(w, n);
            _crew.AddRange([home, away]);
            void Send(int sign) { Order(0x15, 0, 5 + n, sign); Pick(HudPick.Transport); }
        }
        for (int i = 0; i < 2; i++)
        {
            int n = i, y = Low + 21 + 39 * i;
            var item = Add(new Widget { Id = 7 + i, X = Trans + 12, Y = y, W = 45 + LeftExtra, H = 25 });
            item.Click = () => { if (Cargo(n) == null) return; Order(0x15, 2, _firstCargo + n); Pick(HudPick.Transport); };
            item.RightClick = () => { if (Cargo(n) != null) Order(0x24, _firstCargo + n); };
            item.Draw = w =>      // 0x497fd0
            {
                Wider(0xbc15 + State(w), w.X, w.Y, 10, LeftExtra);
                w.Tip = Cargo(n) is { } c ? $"{S[0x492]} {c.Name}" : "";
                if (Cargo(n) is not { } cargo) return;
                Text(4, cargo.Name, w.X + 1, w.Y + 0x1b, 0x77a625);
                CargoIcon(cargo, w.X + 2, w.Y + 5, cargo.Away);
            };
            var gone = Add(new Widget { Id = 9 + i, X = Trans + 59 + LeftExtra, Y = y, W = 35, H = 25, Pic = 0xbc33, Two = true, Click = () => { if (Cargo(n) != null) Order(0x18, 2, _firstCargo + n); } });
            gone.Draw = w => { DrawWidget(w); if (Cargo(n) is { Away: true } c) CargoIcon(c, w.X + 6, w.Y + 4, false); };      // 0x4980e0
            // guess: two arrows instead of the engine's slider
            var arrow = Add(new Widget { Id = 0xb + i, X = Trans + 2, Y = Low + 22 + 60 * i, Pic = 0xbc21 + 2 * i, Two = true, Click = () => _firstCargo += 2 * n - 1 });
            _cargo.AddRange([item, gone, arrow]);
        }
        int right = Trans + 101 + LeftExtra;
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            // on the target: people to fetch back, or its cargo
            _fetch.Add(Add(new Widget { Id = 0x20 + i, X = right + new[] { 11, 31, 53 }[i] + TargetExtra / 2, Pic = 0xbc35, Click = () => Order(0x16, 0, 5 + n, 1) }));
        }
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            var item = Add(new Widget { Id = 0x26 + i, X = right + 3 + 23 * i + TargetExtra / 2, Y = Low + 44, Pic = 0xbc38, Two = true, Click = () => Order(0x16, 2, _firstTheirs + n) });
            item.Draw = w => { DrawWidget(w); if (Theirs(n) is { } c) CargoIcon(c, w.X - 3, w.Y + 10, c.Away); };      // 0x499670
            _fetch.Add(item);
        }
        for (int i = 0; i < 2; i++)
        {
            int n = i;       // instead of the engine's slider, like on the left
            _fetch.Add(Add(new Widget { X = right + 5 + (54 + TargetExtra) * i, Y = Low + 37, Pic = 0xbc27 + 2 * i, Two = true, Click = () => _firstTheirs += 2 * n - 1 }));
        }
    }

    HudCargo? Cargo(int slot) => _firstCargo + slot is var i && i < Ship!.Cargo.Count ? Ship.Cargo[i] : null;

    HudCargo? Theirs(int slot) => _model.Transport is { } t && _firstTheirs + slot is var i && i < t.Cargo.Count ? t.Cargo[i] : null;

    void CargoIcon(HudCargo c, int x, int y, bool dark)    // 0x497e10
    {
        bool red = c.Seconds > 0 && Ticks / 30 % 2 == 0;
        Pic(0xa401 + c.Icon, x, y, tint: red ? Rgb(0xff0000) : dark ? Rgb(0x808080) : null);
        if (c.Seconds > 0) Text(4, (c.Seconds % 10).ToString(), x + 9, y + 5, red ? 0xffffffu : 0u);
    }

    void DrawCrew(Widget w, Widget away, int n)     // 0x497910
    {
        DrawWidget(w);
        bool hot = w.Hover || away.Hover;
        Text(6, Ship!.Crew[n].ToString(), w.X + 0x2c, w.Y + 3, CrewColors[n], 2);
        Pic(hot && !w.Hover ? 0xbc67 : 0xbc68, w.X + 0x2d, w.Y + 2, tint: hot ? null : Damaged(HudDamage.Transporter) ?? Color.Color8(0x64, 0x50, 0x40, 0x80));
    }

    void DrawAway(Widget w, int n)      // 0x497ad0
    {
        Wider(0xbc33 + (w.Hover ? 1 : 0), w.X, w.Y, 15, LeftExtra);
        int count = Ship!.CrewAway[n];
        if (count != 0) Pic(0xbc58 + 5 * n, w.X + 9 + LeftExtra / 2, w.Y + 3, tint: w.Hover ? null : Rgb(0xc8c8c8));
        Text(4, count.ToString(), w.X + 0x23 + LeftExtra, w.Y + 7, CrewColors[n], 2);
    }

    enum Info { None, Unknown, Crew, Ready, Fetch, OwnFight, Fight, Cargo }

    /// <summary>What the two boxes on the right show, 0x496f30.</summary>
    (Info, Info) TargetBoxes()
    {
        var t = _model.Transport;
        bool boarded = Ship is { Fight.Theirs: > 0 };
        if (_cargoPage) return t is { Shielded: true } ? (Info.Unknown, Info.Ready) : (Info.Cargo, Info.None);
        if (t == null) return (Info.Unknown, boarded ? Info.OwnFight : Info.Ready);
        if (t.Foe) return boarded ? (t.Shielded ? Info.Ready : t.Fight.Theirs > 0 ? Info.Fight : Info.Crew, Info.OwnFight) : (t.Fight.Theirs > 0 ? Info.Fight : Info.Crew, Info.Ready);
        bool cannot = t.Problems.Any(p => p != 0x49c);       // 0x49c: nobody marked
        return (cannot ? Info.Ready : Info.Fetch, boarded ? Info.OwnFight : t.Fight.Theirs > 0 ? Info.Fight : cannot ? Info.Fetch : Info.Ready);
    }

    const int UpperBox = Low + 29, LowerBox = Low + 64;

    void PlaceTarget()
    {
        var (upper, lower) = TargetBoxes();
        for (int i = 0; i < _fetch.Count; i++)
        {
            var w = _fetch[i];
            w.Hidden = Ship == null || i < 3 ? upper != Info.Fetch && lower != Info.Fetch : upper != Info.Cargo || i > 5 && _model.Transport is not { Cargo.Count: > 3 };
            if (i < 3) w.Y = (upper == Info.Fetch ? UpperBox : LowerBox) + 5;
        }
    }

    void DrawTarget()
    {
        var (upper, lower) = TargetBoxes();
        DrawInfo(upper, UpperBox);
        DrawInfo(lower, LowerBox);
    }

    void DrawInfo(Info box, int y)
    {
        int x = Trans + 101 + LeftExtra, text = x + TargetExtra / 2;
        var t = _model.Transport;
        var color = t?.Color ?? Rgb(0x808080);
        void Emblem(int race) => Pic(0xbc47 + race, x + 0x44 + TargetExtra, y + 0xf);
        void Number(int font, int n, int at, int down, Color c) => UiFont.Get(font).Draw(this, n.ToString(), text + at, y + down, c);
        switch (box)
        {
            case Info.Unknown or Info.Crew when box == Info.Unknown || t!.Crew < 0: Wider(0xbc76, x, y, 30, TargetExtra, color); break;
            case Info.Crew:           // 0x498170
                Wider(0xbc75, x, y, 30, TargetExtra, color);
                Pic(0xbc41, x + 3, y + 7, tint: color);
                Number(6, t!.Crew, 0x27, 0x12, color);
                UiFont.Get(4).Draw(this, S[0x493], text + 0x28, y + 6, color);
                break;
            case Info.Ready:          // 0x498520
                Wider(0xbc74, x, y, 30, TargetExtra, color);
                Pic(0xbc41, x + 3, y + 7, tint: color);
                if (t == null) break;
                if (t.Problems.Count == 0) Text(4, S[0x494], text + 0x32, y + 9, 0x14b43c, 1);
                for (int i = 0; i < 2 && i < t.Problems.Count; i++) Text(4, S[t.Problems[i]], text + 0x32, y + 9 + 12 * i, 0xa01414, 1);
                break;
            case Info.Fetch:          // 0x498b90
                Wider(0xbc75, x, y, 30, TargetExtra, color);
                for (int i = 0; i < 3; i++) Number(4, t!.Own[i], new[] { 0xf, 0x23, 0x38 }[i], 0x18, Rgb(CrewColors[i]));
                break;
            case Info.OwnFight:       // 0x498eb0
                var mine = Ship!.Fight;
                Wider(0xbc72, x, y, 30, TargetExtra, mine.Our);
                Number(7, mine.Ours, 0x18, 0x10, mine.Our);
                Number(5, mine.Theirs, 0x3f, 0x12, mine.Their);
                Emblem(Ship.Race);
                break;
            case Info.Fight:          // 0x499340
                Wider(0xbc73, x, y, 30, TargetExtra, color);
                Number(5, t!.Fight.Ours, 0xf, 0x13, t.Fight.Our);
                Number(7, t.Fight.Theirs, 0x27, 0xf, t.Fight.Their);
                Emblem(t.Race);
                break;
            case Info.Cargo: Wider(0xbc77, x, Low + 36, 30, TargetExtra, color); break;
        }
    }
}
