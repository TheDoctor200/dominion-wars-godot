using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DW.Formats;
using DW.Game.Space;
using DW.Game.Ui;
using DW.Net;
using DW.Sim;
using Godot;
using Num = System.Numerics;
using Ship = DW.Sim.Ship;

namespace DW.Game;

/// <summary>A running mission on the screen: scene, camera, effects, sounds and the player's orders. The rules are all in <see cref="Battle"/>.</summary>
public partial class MissionView : Node3D
{
    public static MissionView? Current { get; private set; }
    /// <summary>The team this PC plays: 0, in a LAN game <see cref="LanSession.Me"/>. For everything on the screen; the simulation is the same on all PCs and knows nothing of it.</summary>
    public static int MyTeam { get; internal set; }
    /// <summary>The LAN game this battle belongs to.</summary>
    public LanSession? Net { get; private init; }
    int Status => Battle.StatusOf(MyTeam);
    public bool Decided => Status != 0;
    static Dictionary<string, Pod>? _pods;
    static ShipData? _data;
    public static IReadOnlyDictionary<string, Pod> Pods => _pods ??= Pod.LoadAll(Main.Data.Missions);

    /// <summary>Everything that follows one ship.</summary>
    sealed class ShipNode
    {
        public required ModelNode Node;
        public Num.Vector3 Pos, Turn, OldPos, OldTurn;
        public readonly int[] State = [0, 0, 0, 0];
        public bool Cloaked;
    }

    public Battle Battle { get; private set; } = null!;
    public ShipData Data => _data!;
    readonly Dictionary<Ship, ShipNode> _ships = [];
    Damage _damage = null!;
    readonly List<(MapObject Body, Node3D Node)> _bodies = [];
    readonly SubViewport _window = new() { RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
    readonly Camera3D _cam = new() { Fov = 31.9f, Near = 20, Far = 1.6e6f, Current = true }, _windowCam = new() { Fov = 31.9f, Near = 20, Far = 1.6e6f, Current = true };
    SpaceEnvironment _space = null!;
    readonly TextureRect[] _haze = [NewHaze(), NewHaze()];
    static TextureRect NewHaze() => new() { MouseFilter = Control.MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add } };
    readonly MissionOverlay _overlay;
    Hud _hud = null!;
    double _time;                            // ticks not yet simulated
    double _alpha;                           // position of this picture between the last two ticks
    int _ended;                              // ticks since the result
    bool _ready, _told;                      // LAN: the others know the battle is loaded; the player knows the result
    bool _music = true, _auto = Main.Arg("auto") != null;

    // selection
    public readonly List<Ship> Selected = [];
    public Ship? Active => Selected.Find(s => s.Alive);
    public IEnumerable<Ship> Commanded => Battle.World.Ships.Where(s => s.IsPlayer && s.Alive && s.TeamId == MyTeam);
    int _scanned;
    /// <summary>What the ship window shows.</summary>
    public Ship? Shown => Battle.World.ShipById(_scanned) is { Alive: true, IsGround: false } s && Seen(s) ? s : Active?.Target ?? Active;
    public (Num.Vector3 Pos, int Until) MoveMark;

    // camera, in the original's units and degrees; 0x419a00: three radii behind the ship, 16 above; strategic 10000 away, 20 above
    Ship? _follow;
    Num.Vector3 _look = new(World.Center);
    float _turn, _pitch = 16, _dist = 2000, _heading;
    bool _strategic;
    public Num.Vector3 Center => _look;
    public float Heading => _heading;

    /// <summary>Messages at the top of the screen, newest first (0x494ee0, 0x494fc0): typed a letter at a time, one message after the other, and faded out in two seconds.</summary>
    public sealed class Line { public string Text = ""; public int Until, Typed, NextLetter; }
    public readonly List<Line> Lines = [];

    public MissionView() => _overlay = new MissionOverlay(this);

    public static bool Seen(Ship s) => !s.Hidden && !s.Dead && (s.TeamId == MyTeam || s.Dying || s.Wreck || (s.Sight[MyTeam] & (Sight.Visible | Sight.SensorContact)) != 0);

    /// <summary>The mission being loaded; completed when none is.</summary>
    public static Task Loading { get; private set; } = Task.CompletedTask;

    public static void Start(Node parent, MissionStart start) => Loading = LoadAndStart(parent, start);

    /// <summary>Behind the loading window of 0x42b040. The simulation stands still until the window closes, because an open dialog pauses the mission.</summary>
    static async Task LoadAndStart(Node parent, MissionStart start)
    {
        var tree = parent.GetTree();
        var window = new LoadingDialog();
        Screens.Covered = true;
        Screens.Open(window);
        try
        {
            var view = Resumed();
            if (view == null)
            {
                var net = LanPlay.Session;
                var building = Task.Run(() => NewBattle(start, net));
                while (!building.IsCompleted) await Preload.Frame(tree);
                view = new MissionView { Battle = await building, Net = net };
            }
            window.Progress = 0.2f;
            await Preload.Run(tree, view.Battle, p => window.Progress = 0.2f + 0.7f * p);
            view.ProcessMode = ProcessModeEnum.Disabled;
            Enter(parent, view);
            view.Place();
            view.MoveCamera(0);
            view._space.Surroundings();
            var samples = Preload.Samples(view.Battle);
            samples.Position = new Vector3(0, 0, -500);
            view._cam.AddChild(samples);
            for (int i = 0; i < 3; i++) { window.Progress = 1; await Preload.Frame(tree); }
            samples.QueueFree();
        }
        catch (Exception e)          // a broken custom mission, for example
        {
            GD.PushError($"mission: {e}");
            Screens.Covered = false;
            Screens.Goto(ScreenId.MainMenu);
            return;
        }
        Screens.Covered = false;
        Screens.Close(window);
    }

    static Battle NewBattle(MissionStart start, LanSession? net)
    {
        _data ??= new ShipData(Main.Data);
        if (net != null) return net.Started!.Begin(Main.Data, _data, Pods, i => Screens.Strings[i]);
        var state = Screens.State;
        byte[] file = state.Custom is { } custom ? System.IO.File.ReadAllBytes(Main.Data.PathOf("rs/missions/" + custom))
            : Main.Data.Missions.Read(2, state.Skirmish is { } s ? Skirmish.LayoutEntry(s) : Screens.Strings.Campaigns[state.Side][start.MissionNumber].LayoutEntry);
        var layout = MissionLayout.Parse(Encoding.Latin1.GetString(file));
        var fleet = state.Custom != null ? null : state.Fleet.Where(f => f.Ship >= 0 && f.Captain >= 0)
            .Select(f => new FleetShip(f.Ship, Screens.Strings[f.Name > 0 ? f.Name : Screens.Roster.Ships[f.Ship].Name], f.Captain, f.Devices, state.Captain(f.Captain))).ToArray();
        return new Battle(_data, Pods, layout, fleet, i => Screens.Strings[i], int.Parse(Main.Arg("seed") ?? "0") is > 0 and var seed ? seed : Random.Shared.Next(1, int.MaxValue),
            state.Skirmish != null ? 0.5f : UiOptions.Difficulty, state.Skirmish);      // the difficulty is only for the campaign
    }

    static void Enter(Node parent, MissionView view)
    {
        if (Screens.State.Skirmish != null) (ScorePage.Of, ScorePage.Names) = (view.Battle, view.Net == null ? ["Player"] : [.. view.Net.Players.Select(p => p?.Name)]);
        Current = view;
        parent.AddChild(view);
        parent.MoveChild(view, 0);           // the menus lie over it
    }

    public override void _Ready()
    {
        _damage = new Damage();
        var map = Battle.Layout;
        var space = _space = new SpaceEnvironment(map.UniBall, map.UniParallax, map.AmbientArgb);
        AddChild(space);
        foreach (var l in map.Objects.OfType<MissionLayout.Light>())
            space.AddLight(l.D3DType, new Color(l.Red, l.Green, l.Blue), l.Range, new(l.X, l.Y, l.Z), new(l.DirectionX, l.DirectionY, l.DirectionZ));
        foreach (var o in Battle.World.Objects)
            if (o.Kind is not (MapObjectKind.AsteroidField or MapObjectKind.Nebula))
            {
                var node = space.AddPlanet(o.MeshId, o.Pos, o.Rotation, o.Scale, o.Flags, o.Spin);
                if ((o.Flags & 1) != 0) node.RotateObjectLocal(Vector3.Up, Mathf.DegToRad(-o.Yaw));   // a loaded mission: turned so far
                _bodies.Add((o, node));
            }
        foreach (var s in Battle.World.Ships)
        {
            var node = new ShipNode { Node = ModelFactory.Create(ModelCatalog.MeshOfShipType(s.ObjectType)) };
            (node.Pos, node.Turn) = (node.OldPos, node.OldTurn) = Pose(s);
            _ships[s] = node;
            AddChild(node.Node);
            _damage.Add(s, node.Node);
        }
        AddChild(_damage);
        if (Main.Arg("trace") != null) RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        AddChild(_cam);
        AddChild(_window);
        _window.AddChild(_windowCam);
        Graphics.Adopt(_window);

        var layer = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(layer);
        foreach (var h in _haze)
        {
            h.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            layer.AddChild(h);
        }
        layer.AddChild(_overlay);
        _hud = Hud.Create(layer, new MissionHud(this));
        _hud.View = _window.GetTexture();
        FitWindow();
        _hud.Resized += FitWindow;
        _hud.Ordered += OnOrder;
        _hud.ShipClicked += (id, shift) => { if (Battle.World.ShipById(id) is { } s) if (_hud.Picking != HudPick.None) Click(s, null, shift); else Select(s, shift); };
        _hud.ShipDoubleClicked += id => { if (Battle.World.ShipById(id) is { } s) Follow(s); };
        _hud.MapClicked += OnMap;
        Sound.Side = UiArt.Dominion ? 1 : 0;
        Sound.MissionMusic();
        if (Commanded.FirstOrDefault() is { } first) { Select(first, false, false); Follow(first); }
        Report();
        int skip = int.Parse(Main.Arg("skip") ?? "0") * 60;      // development: --skip=SECONDS played at once, --until=fire then on to the first shot near the ship, --auto=1 plays by itself, --auto=skip only until then
        for (int i = 0; i < skip && Battle.Status == 0; i++) Step(i == skip - 1);
        if (Main.Arg("near")?.Split(',') is { } near && Active is { } me)       // development, after --skip: --near=DISTANCE[,ID] puts the first enemy (or that ship) ahead of the active ship, or that beside a planet; without --auto the enemy is disabled and has no shields
        {
            var other = near.Length > 1 ? Battle.World.ShipById(int.Parse(near[1]))! : Battle.World.Ships.First(o => o.Alive && !o.Hidden && Battle.World.IsEnemy(MyTeam, o.TeamId) && o.Mobile);
            if (other.IsGround) me.Pos = other.Pos - me.Forward * (other.Class.Radius + float.Parse(near[0])); else other.Pos = me.ToWorld(new(0, 0, float.Parse(near[0])));
            if (!_auto) { other.ShieldFore = other.ShieldAft = 0; other.Disable(3600, null); }
        }
        if (Main.Arg("until") != null)
            for (int i = 0; i < 36000 && Battle.Status == 0 && !Battle.World.Shots.Any(x => Active is { } a && Num.Vector3.Distance(x.Pos, a.Pos) < 2500); i++) Step(false);
        if (Main.Arg("auto") == "skip")
        {
            _auto = false;
            Issue(new(OrderCode.Clear, Commanded, MyTeam));
        }
        if (_follow != null) _heading = _follow.Yaw;
        if (_saved != null) RestoreView(_saved);
        if (Main.Arg("cam")?.Split(',') is { Length: 3 } c) (_turn, _pitch, _dist) = (float.Parse(c[0]), float.Parse(c[1]), float.Parse(c[2]));   // development: --cam=TURN,PITCH,DISTANCE
        if (skip > 0) foreach (var n in _ships.Values) n.OldPos = n.Pos;
        if (Main.Arg("save") is { } name) GD.Print($"save {name}: {Saves.Save(name)}, tick {Battle.World.TickCount}");     // development: --save=NAME after --skip
    }

    void FitWindow() => _window.Size = new Vector2I(2 * _hud.WindowWidth, 206);

    public override void _ExitTree()
    {
        EndDrag();
        Current = null;
        Sound.StopAll();
    }

    // ---------------------------------------------------------------- time

    static (Num.Vector3, Num.Vector3) Pose(Ship s) => (s.Pos, new(s.Pitch, s.Yaw, s.Roll));

    public override void _Process(double delta)
    {
        // 0x436723: the slider goes from half to one and a half times the speed
        // in a LAN game the host sets the pace; who is behind (a slow moment, a late packet) runs a little faster until about 0.15 s are left as a reserve
        double speed = Net == null ? UiOptions.GameSpeed + 0.5 : Net.IsHost || Net.Backlog < 10 ? 1 : Net.Backlog < 40 ? 1.1 : 4;
        if (Net != null && !_ready) { _ready = true; Net.Ticked(0, Battle); }
        _time = Math.Min(_time + delta * World.TicksPerSecond * speed, 8);
        for (; _time >= 1; _time--) if (!Step(true)) { _time = 1; break; }
        _alpha = _time;
        Place();
        MoveCamera((float)delta);
        _overlay.QueueRedraw();
        if (Main.Arg("trace") != null && Engine.GetFramesDrawn() % 30 == 0) GD.Print($"{Engine.GetFramesPerSecond()} fps cpu {Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0} gpu {RenderingServer.ViewportGetMeasuredRenderTimeGpu(GetViewport().GetViewportRid()):0.0} ms enemies {string.Join(' ', _ships.Where(p => p.Key.Alive && Seen(p.Key) && p.Key.TeamId != MyTeam).Select(p => (p.Key.Name, OnScreen(At(p.Value)))))} tick {Battle.World.TickCount} status {Battle.Status} {Active?.State} {Active?.Pos} target {Active?.Target?.Name} yaw {_follow?.Yaw:0} heading {_heading:0} shots {_shots.Count} nodes {Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)}");
    }

    /// <summary>The player's orders, the only thing on the screen that changes the battle. In a LAN game they come back in <see cref="Step"/> together with those of the others.</summary>
    void Issue(Command c) { if (Net != null) Net.Send(c); else Battle.Execute(c); }

    /// <summary>False: a LAN game that has to wait for the others.</summary>
    bool Step(bool show)
    {
        if (Net != null)
        {
            if (!Net.Next(out var commands)) return false;
            foreach (var c in commands) Battle.Execute(c);
        }
        foreach (var n in _ships.Values) (n.OldPos, n.OldTurn) = (n.Pos, n.Turn);
        if (_auto && Battle.World.TickCount % 60 == 30) PlayByItself();
        if (show) Hurt();
        Battle.Tick();
        Net?.Ticked(Battle.World.TickCount, Battle);
        foreach (var (s, n) in _ships) (n.Pos, n.Turn) = Pose(s);
        foreach (var e in Battle.World.Events) if (show) Show(e); else if (e.Type == SimEventType.ShipRespawned) Restore(e.Ship!);
        if (show) _damage.Tick(Battle.World.TickCount, _cam.Position, Shown);
        Report();
        Selected.RemoveAll(s => !s.Alive || s.TeamId != MyTeam);
        if (Selected.Count == 0 && Commanded.FirstOrDefault() is { } next) Select(next, false, false);
        if (Status == 0 || _ended++ != 180 || !show) return true;
        // three seconds to read the last message
        if (Status == 3) { VictoryDialog.Next = () => Screens.Finish(Result()); Screens.Open(new VictoryDialog()); }
        else Screens.Open(new DefeatDialog());
        return true;
    }

    /// <summary>Development: --damage=A,B,C,D leaves that share of command, hull, left and right engine of the followed ship, less than 0 destroys them.</summary>
    void Hurt()
    {
        if (_hurt is not { Length: 4 } left || _follow is not { } s || Battle.World.TickCount < 20) return;     // Damage has to have seen the ships
        _hurt = null;
        for (int i = 0; i < 4; i++)
        {
            float hits = s.Sections[i].Hits - left[i] * s.Sections[i].MaxHits;
            s.SectionHit = i;
            s.ShieldFore = s.ShieldAft = 0;
            if (hits > 0) s.Damage(null, hits, null);
        }
    }
    float[]? _hurt = Main.Arg("damage")?.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    const int Won = 633, Lost = 635;         // text and voice of the primary objective

    void Tell(int id)
    {
        if (Screens.Strings[id] is { Length: > 0 } text) Tell(new Line { Text = text });
    }

    void Tell(Line line)
    {
        if (Lines.Count == 10) Lines.RemoveAt(9);
        line.Until = Battle.World.TickCount + 900 + 7 * line.Text.Length;
        Lines.Insert(0, line);
    }

    /// <summary>From another player.</summary>
    public void Hear(string text) => Tell(new Line { Text = text, Typed = text.Length });

    /// <summary>What the scripts want to be shown and heard.</summary>
    void Report()
    {
        int now = Battle.World.TickCount;
        foreach (var (id, _, _) in Battle.Messages)
        {
            if (Net == null || id is not (Won or Lost)) Tell(id);
        }
        Battle.Messages.Clear();
        // the scripts tell the result of team 0
        if (Net != null) Battle.Audio.RemoveAll(ids => ids[0] is Won or Lost or >= 0x627 and <= 0x62d);
        if (Net != null && !_told && Status != 0) { _told = true; Tell(Status == 3 ? Won : Lost); Battle.Audio.Add([Status == 3 ? Won : Lost]); }
        Lines.RemoveAll(l => l.Until + 120 < now);
        if (Lines.Find(l => l.Typed < l.Text.Length) is { } typing && typing.NextLetter < now)
        {
            typing.NextLetter = now + 4;
            if (typing.Typed++ == 0) Sound.Play(0x1516);
        }
        foreach (var ids in Battle.Audio) Sound.PlayVoice(ids);
        Battle.Audio.Clear();
        ObjectivesDialog.States = States();
    }

    ObjectiveState[] States() => [.. Battle.Objectives.Select(o => (Net == null || o.Status == 0 ? o.Status : Status switch { 0 => 1, 3 => 2, _ => 3 }) switch { 1 => ObjectiveState.Open, 2 => ObjectiveState.Done, 3 => ObjectiveState.Failed, _ => ObjectiveState.Hidden })];

    // 0x42acb0: a ship is lost when destroyed or no longer under its captain; the others bring a tenth of their price, less the damage
    MissionResult Result() => new(States(), [.. Screens.State.Fleet.Where(f => f.Ship >= 0 && f.Captain >= 0).Zip(Battle.Fleet, (f, s) =>
    {
        var c = s.TeamId == MyTeam && s.Captain?.Def.Index == f.Captain ? s.Captain : null;
        return c == null || s.Dying || s.Dead || s.Wreck ? new ShipResult(false, 0, c?.XpCount ?? new int[17], c?.XpPoints ?? new float[17])
            : new ShipResult(true, (int)(s.Class.Cost * 0.1 * s.Sections.Sum(x => x.Hits) / s.Sections.Sum(x => x.MaxHits)), c.XpCount, c.XpPoints);
    })]);

    // ---------------------------------------------------------------- picture

    static Num.Vector3 Mix(Num.Vector3 a, Num.Vector3 b, double t) => Num.Vector3.Lerp(a, b, (float)t);
    static float Angle(float a, float b, double t) => a + Mathf.Wrap(b - a, -180, 180) * (float)t;

    Num.Vector3 At(ShipNode n) => Mix(n.OldPos, n.Pos, _alpha);

    // command, hull, left engine, right engine (0x4759c0)
    internal static readonly ShipPart[] PartOfSection = [ShipPart.Hull1, ShipPart.Hull2, ShipPart.Engine2, ShipPart.Engine1];

    void Place()
    {
        foreach (var (s, n) in _ships)
        {
            n.Node.Visible = Seen(s);
            if (!n.Node.Visible) continue;
            n.Node.Position = Coords.Position(At(n));
            n.Node.Basis = Coords.Rotation(Angle(n.OldTurn.X, n.Turn.X, _alpha), Angle(n.OldTurn.Y, n.Turn.Y, _alpha), Angle(n.OldTurn.Z, n.Turn.Z, _alpha));
            n.Node.Stretch = s.WarpStretch;
            bool cloaked = s.AmCloaked || s.CloakTimer > 0;
            if (cloaked != n.Cloaked) Effects.Cloak(n.Node, n.Cloaked = cloaked);
            for (int i = 0; i < 4; i++)
            {
                float left = s.Sections[i].Destroyed ? -1 : s.Sections[i].Hits / s.Sections[i].MaxHits;
                int damage = left < 0 ? 3 : left > 0.66f ? 0 : left > 0.33f ? 1 : 2, lights = left > 0.55f && !s.SystemsOff ? 0 : 4, state = damage | lights | (damage == 2 || i > 1 && EngineDown(s, i) ? 8 : 0);
                if (n.State[i] == state) continue;
                n.State[i] = state;
                n.Node.SetPart(PartOfSection[i], damage, damage < 3 && !s.SystemsOff, lights == 0, damage < 3 && !s.SystemsOff && state >= 8);
            }
        }
        foreach (var (body, node) in _bodies) node.Position = Coords.Position(body.Pos);

        PlaceShots();
        _damage.Draw((float)_alpha);
    }

    static bool EngineDown(Ship s, int section)
    {
        foreach (var c in s.Components) if (c.Section == section && !c.Works && c.Def.Type is CompType.ImpulseDrive or CompType.WarpCore or CompType.WarpNacelle) return true;
        return false;
    }

    void MoveCamera(float delta)
    {
        if (_follow is { } f && _ships.TryGetValue(f, out var n))
        {
            if (f.Dead || f.Hidden || !Seen(f)) _follow = null;
            else
            {
                _look = At(n);
                // the view swings round behind a turning ship instead of being nailed to it
                if (!_strategic) _heading += Mathf.Wrap(f.Yaw + _turn - _heading, -180, 180) * Math.Min(1, delta * 2.5f);
            }
        }
        float step = _dist * delta;
        bool shift = Input.IsKeyPressed(Key.Shift);
        if (!Screens.DialogOpen)
        {
            Num.Vector3 ahead = new(MathF.Sin(Mathf.DegToRad(_heading)), 0, MathF.Cos(Mathf.DegToRad(_heading))), right = new(ahead.Z, 0, -ahead.X), move = default;
            if (Input.IsKeyPressed(Key.Up)) move += ahead;
            if (Input.IsKeyPressed(Key.Down)) move -= ahead;
            if (Input.IsKeyPressed(Key.Right)) move += right;
            if (Input.IsKeyPressed(Key.Left)) move -= right;
            if (move != default) { _follow = null; _look += move * step * (shift ? 3 : 1); }
            if (Input.IsKeyPressed(Key.J)) Zoom(MathF.Exp(-delta * 1.5f));
            if (Input.IsKeyPressed(Key.M)) Zoom(MathF.Exp(delta * 1.5f));
        }
        var off = new Num.Vector2(_look.X - World.Center, _look.Z - World.Center);
        if (off.Length() > Battle.World.Radius) { off *= Battle.World.Radius / off.Length(); (_look.X, _look.Z) = (World.Center + off.X, World.Center + off.Y); }
        Aim(_cam, _look, _heading, _pitch, _dist);
        _cam.RotateObjectLocal(Vector3.Right, Mathf.DegToRad(4.5f));      // measured in a picture of the original: the ship is below the middle, the horizon in view
        Sound.Listener = new Vector3(_look.X, _look.Y, _look.Z) with { Y = Coords.ToOriginal(_cam.Position).Y };

        if (Shown is { } shown && _ships.TryGetValue(shown, out var sn)) Aim(_windowCam, At(sn), shown.Yaw + 145, 18, shown.Class.Radius * 4.2f);

        // 0x45cdf0: inside the nebula of the followed ship 21 pictures of mist play over the view, 21 of streaks as well while the ship moves; the height of the camera does not count
        var eye = Coords.ToOriginal(_cam.Position);
        var tint = (_follow != null ? _follow.Nebula : Battle.World.NebulaAt(eye, 10000)) is { } neb
            ? SpaceEnvironment.NebulaTint(neb.NebulaType, new Num.Vector2(eye.X - neb.Pos.X, eye.Z - neb.Pos.Z).Length(), neb.Radius) : Colors.Transparent;
        _space.Haze = tint;
        int frame = (int)(Battle.World.TickCount / 2 % 21);
        for (int i = 0; i < 2; i++)
            if (_haze[i].Visible = tint.A > 0 && (i == 0 || _follow is { CurrentSpeed: not 0 }))
                (_haze[i].Texture, _haze[i].Modulate) = (ModelFactory.Texture((i == 0 ? 0x8b69 : 0x8b2a) + frame), tint);
    }

    static void Aim(Camera3D cam, Num.Vector3 at, float heading, float pitch, float dist)
    {
        var b = new Basis(Vector3.Up, -Mathf.DegToRad(heading)) * new Basis(Vector3.Right, -Mathf.DegToRad(pitch));
        cam.Transform = new Transform3D(b, Coords.Position(at) + b.Z * dist);
    }

    void Zoom(float by) => _dist = Math.Clamp(_dist * by, 200, 150000);

    void Follow(Ship s)
    {
        if (_follow != s) _heading = s.Yaw;
        _follow = s;
        _turn = 0;
        if (!_strategic) (_dist, _pitch) = (s.Class.Radius * 3.6f, 16);     // measured like the 4.5 degrees above; the exe has 3 radii of another kind
    }

    // ---------------------------------------------------------------- events

    static readonly Dictionary<int, int> WeaponSound = new()             // docs/MEDIA.md
    {
        [0x11] = 0x1502, [0x22] = 0x1502, [0x12] = 0x1503, [0x23] = 0x1503, [0x10] = 0x1506, [0x1c] = 0x1506, [0x14] = 0x1507, [0x2c] = 0x1507, [0x16] = 0x150c, [0x1d] = 0x150c,
        [0x13] = 0x1512, [0x18] = 0x1512, [0x19] = 0x1512, [0x1a] = 0x1512, [0x1b] = 0x1513, [0x1e] = 0x1513, [0x1f] = 0x1513, [0x20] = 0x1513,
        [0x0f] = 0x1514, [0x15] = 0x1514, [0x21] = 0x1514, [0x17] = 0x1515,
    };

    /// <summary>The transporter at one of its two ends: on top of a hull, or where a planet faces the ship.</summary>
    void Shimmer(Ship at, Ship other, DW.Sim.Component who)
    {
        if (at.IsGround)
        {
            Put(new TransportEffect(who.Def.Race, 350), at.Pos + Num.Vector3.Normalize(other.Pos - at.Pos) * (at.Class.Radius + 100));
            return;
        }
        if (!Seen(at)) return;
        float r = at.Class.Radius, size = Mathf.Clamp(r * 0.28f, 90, 220);
        Num.Vector3 over = new((float)GD.RandRange(-0.25, 0.25) * r, r, (float)GD.RandRange(-0.45, 0.45) * r), centre = new(0, r, 0), down = new(0, 2 * r, 0);
        var hull = at.Class.Shape?.Surface(over, over - down, i => !at.Sections[i].Destroyed) ?? at.Class.Shape?.Surface(centre, centre - down, i => !at.Sections[i].Destroyed) ?? default;
        _ships[at].Node.AddChild(new TransportEffect(who.Def.Race, size) { Position = Coords.Direction(hull + new Num.Vector3(0, size * 0.7f, 0)) });
    }

    void Put(Node3D? effect, Num.Vector3 at)
    {
        if (effect == null) return;
        effect.Position = Coords.Position(at);
        AddChild(effect);
    }

    /// <summary>Way of a shot so far, at least long enough to have begun outside the ship it struck.</summary>
    static Num.Vector3 Path(Shot s) => s.IsBeam ? s.Pos - s.Origin : s.Velocity * 100;

    /// <summary>Where a shot meets the hull; the simulation lets it end somewhere inside the box of a section.</summary>
    internal static Num.Vector3 Entry(Ship s, Shot shot) =>
        s.Class.Shape?.Surface(s.ToLocal(shot.Pos - Path(shot)), s.ToLocal(shot.Pos), i => !s.Sections[i].Destroyed) is { } p ? s.ToWorld(p) : shot.Pos;

    // like the original no noise asks whether the player can see its source
    static void Noise(int id, Num.Vector3 at) => Sound.PlayAt(id, new Vector3(at.X, at.Y, at.Z));

    /// <summary>The name of the class and then the word (0x455b50, 0x455ba0); silent for classes without a recorded name.</summary>
    static int[] Named(Ship s, int id) => [Screens.Roster.Ships[s.Class.Index].Name, id];

    void Restore(Ship s) { var n = _ships[s]; (n.Pos, n.Turn) = (n.OldPos, n.OldTurn) = Pose(s); }

    void Show(SimEvent e)
    {
        var s = e.Ship!;
        if (e.Type == SimEventType.ProjectileEnded) { ShowEnd(e.Shot!, e.Other); return; }
        if (e is { Type: SimEventType.HullHit, Shot: not null }) _breached = e.Shot;
        if (s.IsGround) return;     // nothing to see of what happens on a planet
        var n = _ships[s];
        bool own = s.TeamId == MyTeam, seen = Seen(s);
        float r = s.Class.Radius;
        _damage.Show(e);
        switch (e.Type)
        {
            case SimEventType.WeaponFired or SimEventType.TorpedoLaunched:
                int weapon = (int)e.Shot!.Def.Type;
                if (WeaponSound.TryGetValue(weapon, out int noise)) Noise(noise, s.Pos);     // 0x49aea0: at the ship, not the muzzle
                if (!seen) break;
                if (Effects.Muzzle(weapon) is { } flash)
                {
                    flash.Position = Coords.Direction(e.Shot.Weapon.Point);
                    n.Node.AddChild(flash);      // rides along (0x48e220)
                }
                if (Coords.Position(e.Shot.Origin).DistanceTo(_cam.Position) < 5000) Put(Effects.MuzzleLight(weapon), e.Shot.Origin);
                break;
            case SimEventType.ShieldHit:
                if (seen)
                {
                    // without a shot (collision, blast) it comes from the other ship or from ahead
                    var to = e.Shot is { } bolt ? bolt.Pos : s.Pos;
                    var from = e.Shot != null ? to - Path(e.Shot) : e.Other?.Pos ?? s.Pos + s.Forward;
                    // guess: a hit of a tenth of the full shield shows fully, a nearly empty shield half as bright
                    float strength = Math.Clamp(0.4f + e.Value / s.ShieldMax * 6, 0, 1) * (0.5f + 0.5f * Math.Clamp(s.ShieldsLevel / 100, 0, 1));
                    Effects.ShieldHit(n.Node, s.Class, s.Class.Race is Race.Cardassian or Race.JemHadar or Race.Breen, Coords.Direction(s.ToLocal(from)), Coords.Direction(s.ToLocal(to)), strength);
                }
                break;
            case SimEventType.SectionDestroyed:
                Noise(0x1509, s.Pos);
                if (seen) Put(Effects.SectionLost(r), s.Class.Shape is { } shape ? s.ToWorld(shape.Center((int)e.Value)) : s.Pos);
                break;
            case SimEventType.Collision when e.Value > 1: Noise(0x1509, s.Pos); break;
            case SimEventType.ShipDestroyed:
                if (seen || own)
                {
                    n.Node.AddChild(Effects.Explode(Explosion.HullBreaks, r));
                    n.Node.AddChild(Effects.Explode(Explosion.Burst, r * 2));
                }
                Noise(0x1509, s.Pos);
                if (own) Sound.PlayVoice(Named(s, 0x5c2));
                else Sound.PlayVoice(Battle.World.IsEnemy(MyTeam, s.TeamId) ? 0x5de : 0x5f1);
                break;
            case SimEventType.ShipExploded:
                Put(Effects.Explode(Explosion.ShipLost, r * 4), s.Pos);
                Put(Effects.Shockwave(-1, r), s.Pos);
                Noise(0x1508, s.Pos);
                break;
            case SimEventType.ShipRespawned: Restore(s); break;
            case SimEventType.ShipCaptured: if (own) Sound.PlayVoice(Named(s, 0x5e7)); break;
            case SimEventType.SelfDestruct: Noise(0x1509, s.Pos); break;
            case SimEventType.CloakStarted when s == Active: Sound.Play(0x1504); break;
            case SimEventType.CloakChanged when e.Value == 0: if (s == Active) Sound.Play(0x1505); else if (Battle.World.IsEnemy(MyTeam, s.TeamId)) Sound.PlayEvery(-1, 5, 0x5ed); break;
            case SimEventType.WarpEntering or SimEventType.WarpEntered or SimEventType.WarpLeaving when s.Hidden: break;
            case SimEventType.WarpEntering: Noise(0x1510, s.Pos); break;
            case SimEventType.WarpEntered or SimEventType.WarpLeaving:
                Noise(0x1511, s.Pos);
                if (seen)
                {
                    float side = e.Type == SimEventType.WarpEntered ? 5 : -5;
                    Put(new SpriteEffect(40, r * 8), s.Pos + s.Forward * r * side);
                }
                break;
            case SimEventType.NebulaEntered when s == Active: Sound.PlayEvery(-1, 5, 0x5e5); break;
            case SimEventType.TransportStarted when s == Active: Sound.Play(0x1501); break;
            case SimEventType.DevicePlanted when own && s != e.Other && e.Component?.Def.Type == CompType.Antimatter: Sound.PlayEvery(-1, 2, 0x62e); break;
            case SimEventType.Transported:
                Shimmer(s, e.Other!, e.Component!);
                Shimmer(e.Other!, s, e.Component!);
                if (e.Other!.TeamId == MyTeam && e.Value == 0 && Battle.World.IsEnemy(MyTeam, s.TeamId)) Sound.PlayEvery(-1, 8, 0x1500);
                break;
            case SimEventType.ShipDisabled: Sound.PlayVoice(Named(s, 0x5ec)); break;
        }
    }

    // ---------------------------------------------------------------- the player

    void Select(Ship s, bool add, bool speak = true)
    {
        if (!s.IsPlayer || !s.Alive) return;
        _scanned = 0;
        if (add && Selected.Remove(s)) { if (Selected.Count == 0) Selected.Add(s); return; }
        if (!add) Selected.Clear();
        Selected.Insert(0, s);
        if (speak && !add) Sound.PlayEvery(2, 0.75, Named(s, 0x605));
    }

    internal void OnOrder(HudOrder o)
    {
        if (o.Code == (int)OrderCode.SensorScan) { _scanned = (int)o.A; return; }
        Issue(new((OrderCode)o.Code, Selected, MyTeam, o.A, o.B, o.C));
        switch ((OrderCode)o.Code)
        {
            // 0x4813b0 answers to nothing else
            case OrderCode.FullImpulse: Sound.PlayEvery(-1, 1, 0x5f2); break;
            case OrderCode.SetSpeed when o.A == 0: Sound.PlayEvery(-1, 1, 0x5f3); break;
        }
    }

    void Attack(Ship t, bool tab)
    {
        Issue(new(OrderCode.Attack, Selected, MyTeam, t.Id, -1));
        if (tab) Sound.PlayRandom(0, 3, 0x5e2, 0x5e3); else Sound.PlayEvery(-1, 3, 0x5e2);       // 0x438c30; 0x43a250, 0x45a105
    }

    void Move(Num.Vector3 to)
    {
        if (Selected.Count == 0) return;
        if (!Battle.World.CanFlyTo(to)) { Sound.PlayRandom(3, 3, 0x614, 0x5e4); return; }       // 0x43a250
        Issue(Selected.Count == 1 ? new(OrderCode.MoveTo, Selected, MyTeam, to.X, to.Y, to.Z) : new(CommandKind.Formation, MyTeam, OrderCode.None, to.X, to.Y, to.Z, 0, [.. Selected.Take(Command.MaxShips).Select(s => s.Id)]));
        MoveMark = (to, Battle.World.TickCount + 90);
        Sound.PlayRandom(4, 3, 0x5e1, 0x5e0, 0x5ea, 0x601);
    }

    void OnMap(Vector2 at, int id, MouseButton button)
    {
        var p = OnField(at);
        if (button == MouseButton.Right) { _follow = null; _look = p; return; }
        var s = Battle.World.ShipById(id);
        if (_hud.Picking == HudPick.None || s != null) Click(s, p, false);
    }

    /// <summary>What a click on a ship or a place would do now, told as the cursor for it (0x43a810 and 0x4389b0, while a target is picked 0x43ac80). <see cref="Click"/> does it.</summary>
    CursorKind Deed(Ship? s, Num.Vector3? at)
    {
        if (_hud.Picking != HudPick.None)
        {
            bool can = s != null && Active is { } a && _hud.Picking switch
            {
                HudPick.Scan => (s.Sight[MyTeam] & Sight.CanScan) != 0,                              // 0x45a840
                HudPick.Guard => s != a && (s.Sight[MyTeam] & Sight.CanGuard) != 0,                  // 0x43a220
                _ => s != a && (s.Sight[MyTeam] & Sight.CanTransport) != 0 && World.Distance(a, s) <= Math.Max(a.CurrentVisualRange, a.CurrentSensorRange),     // 0x495950
            };
            return _hud.Picking switch
            {
                HudPick.Scan => can ? CursorKind.Scan : CursorKind.PickScan,
                HudPick.Guard => can ? CursorKind.Guard : CursorKind.PickGuard,
                _ => can ? CursorKind.Beam : CursorKind.PickBeam,
            };
        }
        if (s is { IsPlayer: true } && s.TeamId == MyTeam) return CursorKind.Own;
        if (Selected.Count == 0) return CursorKind.Arrow;
        if (s != null && (s.Sight[MyTeam] & Sight.CanAttack) != 0) return CursorKind.Attack;
        if (s is { Class.IsDock: true } && s.TeamId == MyTeam) return CursorKind.Dock;
        return at != null ? CursorKind.Move : CursorKind.Arrow;         // the original shows the move cursor over the sky too
    }

    /// <summary>The cursor for a place of the window.</summary>
    public CursorKind CursorAt(Vector2 mouse)
    {
        if (_boxing) return CursorKind.Arrow;        // 0x43aaf6
        if (!_hud.Under(mouse, out int id, out var world)) return Deed(ShipAt(mouse), Ground(mouse));
        if (id != 0 || world != null) return Deed(Battle.World.ShipById(id), world is { } w ? OnField(w) : null);
        return _hud.Picking switch { HudPick.Scan => CursorKind.NoScan, HudPick.Transport => CursorKind.NoBeam, HudPick.Guard => CursorKind.NoGuard, _ => CursorKind.Arrow };    // 0x47dd5f
    }

    /// <summary>0x438c30: own ships are selected, enemies attacked, empty space flown to.</summary>
    void Click(Ship? s, Num.Vector3? at, bool shift)
    {
        switch (Deed(s, at))
        {
            case CursorKind.Scan or CursorKind.Beam or CursorKind.Guard: if (_hud.Picking == HudPick.Scan) Sound.Play(0x5d6); _hud.PickTarget(s!.Id); break;
            case CursorKind.PickScan: Sound.PlayEvery(3, 3, 0x5e4); _hud.CancelPick(); break;      // 0x45a8a0
            case CursorKind.PickBeam or CursorKind.PickGuard: _hud.CancelPick(); break;
            case CursorKind.Own: Select(s!, shift); if (Selected.Count == 1) Follow(s!); break;
            case CursorKind.Attack: Attack(s!, at == null); break;
            case CursorKind.Dock: if (Active is { DockState: not DockState.None }) Sound.PlayEvery(-1, 3, 0x5e4); Issue(new(OrderCode.Dock, Selected, MyTeam, s!.Id)); break;
            case CursorKind.Move: Move(at!.Value); break;
        }
    }

    static Num.Vector3 OnField(Vector2 map) => new(map.X + World.Center, World.Center, map.Y + World.Center);

    /// <summary>Where a window position is in the plane y = 0 the ships fly in.</summary>
    Num.Vector3? Ground(Vector2 mouse)
    {
        Vector3 from = _cam.ProjectRayOrigin(mouse), dir = _cam.ProjectRayNormal(mouse);
        return dir.Y < -0.01f && from.Y > 0 ? Coords.ToOriginal(from - dir * (from.Y / dir.Y)) : null;
    }

    // ---- dragging: a box with the left button, the camera with the others

    Vector2? _press;                         // where the left button went down in the view
    bool _boxing;                            // and the mouse has moved on since
    MouseButton _turning;

    /// <summary>The selection box in the window, inside the view.</summary>
    public Rect2? Box
    {
        get
        {
            if (!_boxing || _press is not { } from) return null;
            Vector2 end = new(GetViewport().GetVisibleRect().Size.X, _hud.ViewBottom);
            from = from.Clamp(Vector2.Zero, end);
            return new Rect2(from, Pointer.At.Clamp(Vector2.Zero, end) - from).Abs();
        }
    }

    /// <summary>The player's ships whose outline touches the box.</summary>
    public List<Ship> Boxed() => Box is not { } box ? [] : [.. Commanded.Where(s => Seen(s) && OnScreen(Drawn(s)) is { } p && p.DistanceTo(p.Clamp(box.Position, box.End)) <= PixelsOf(s.Class.Radius * 0.7f, Drawn(s)))];

    /// <summary>The selection a box makes: an empty one changes nothing, the active ship stays the first if it is still in it, the others follow in the order of the fleet.</summary>
    public List<Ship> SelectionWith(List<Ship> boxed, bool add) =>
        boxed.Count == 0 ? Selected : [.. (add ? Selected : Selected.Take(1).Intersect(boxed)).Union(boxed)];

    void EndDrag()
    {
        (_press, _boxing, _turning) = (null, false, MouseButton.None);
        if (Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            if (GetWindow().HasFocus()) GetViewport().WarpMouse(Pointer.At);
        }
        _overlay.QueueRedraw();
    }

    // a dialog switches the mission off
    public override void _Notification(int what)
    {
        if ((what == NotificationDisabled || what == NotificationApplicationFocusOut) && (_press != null || _turning != MouseButton.None)) EndDrag();
    }

    /// <summary>A drag goes on over the panel, so it gets its events before the panel does.</summary>
    public override void _Input(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseMotion m when _press is { } from:
                // 0x43a308: four pixels of the original
                if (_hud.Picking == HudPick.None && from.DistanceTo(m.Position) > 4 * GetViewport().GetVisibleRect().Size.Y / 600) _boxing = true;
                break;
            case InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } b when _press != null:
                if (_boxing)
                {
                    if (Boxed() is { Count: > 0 } boxed)
                    {
                        var now = SelectionWith(boxed, b.ShiftPressed);
                        Selected.Clear();
                        Selected.AddRange(now);
                        _scanned = 0;
                        Sound.PlayEvery(2, 0.75, boxed.Count == 1 ? Named(boxed[0], 0x605) : [0x605]);
                    }
                }
                else if (!_hud.Under(b.Position, out _, out _)) Click(ShipAt(b.Position), Ground(b.Position), b.ShiftPressed);
                EndDrag();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } when _press != null: EndDrag(); break;
            case InputEventKey { Pressed: true, Keycode: Key.Escape } when _boxing: EndDrag(); break;
            case InputEventMouseMotion m when _turning != MouseButton.None:
                // the pointer would stop at the edge of the screen
                if (!Main.Test) Input.MouseMode = Input.MouseModeEnum.Captured;
                _turn += m.Relative.X * 0.25f;
                _heading += m.Relative.X * 0.25f;
                _pitch = Mathf.Clamp(_pitch + m.Relative.Y * 0.25f, -60, 89);
                break;
            case InputEventMouseButton { Pressed: false } b when _turning != MouseButton.None && b.ButtonIndex == _turning: EndDrag(); break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    /// <summary>The ship under a window position: the nearest whose outline, at least 14 pixels, contains it.</summary>
    public Ship? ShipAt(Vector2 mouse)
    {
        Ship? found = null;
        float best = float.MaxValue;
        foreach (var (s, n) in _ships)
        {
            if (!s.Alive || !Seen(s) || _hud.Picking != HudPick.None && s == Active || _cam.IsPositionBehind(n.Node.Position)) continue;
            float d = _cam.UnprojectPosition(n.Node.Position).DistanceTo(mouse), depth = n.Node.Position.DistanceTo(_cam.Position);
            float size = MathF.Max(14, s.Class.Radius * 0.7f / depth * GetViewport().GetVisibleRect().Size.Y / 0.572f);
            if (d < size && d / size * depth < best) (best, found) = (d / size * depth, s);
        }
        // a planet where people can land counts only while a target is picked and no ship is under the mouse
        if (found == null && _hud.Picking != HudPick.None)
            found = Battle.World.Grounds.Find(g => (g.Sight[MyTeam] & Sight.CanTransport) != 0 && OnScreen(g.Pos) is { } p && p.DistanceTo(mouse) < PixelsOf(g.Class.Radius, g.Pos));
        return found;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Screens.DialogOpen) return;
        switch (e)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right or MouseButton.Middle } b when _press == null && _turning == MouseButton.None: _turning = b.ButtonIndex; break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }: Zoom(0.88f); break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }: Zoom(1 / 0.88f); break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } b when _turning == MouseButton.None: _press = b.Position; break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } k || Screens.DialogOpen) return;
        switch (k.Keycode)               // defaults of 0x439660, see KeysDialog
        {
            case Key.Space:
                _strategic = !_strategic;
                if (_strategic) (_dist, _pitch) = (10000, 20); else if (Active is { } a) Follow(a);   // 0x4390e0, 0x419a00
                break;
            case Key.Enter or Key.KpEnter when Net != null: Screens.Open(new ChatPage()); break;        // guess: the original's key is not in its list
            case Key.F: if (Active is { } s) Follow(s); break;
            case Key.H: if (Commanded.FirstOrDefault() is { } home) { _strategic = false; Follow(home); } break;
            case Key.L: _music = !_music; if (_music) Sound.ResumeMusic(); else Sound.StopMusic(); break;
            case Key.P: _hud.View = _hud.View == null ? _window.GetTexture() : null; break;
            case Key.Backspace: OnOrder(new HudOrder((int)OrderCode.Clear)); Sound.Play(0x5e1); break;      // 0x4391e0
            case Key.A: Selected.Clear(); Selected.AddRange(Commanded); Sound.PlayEvery(2, 0.75, 0x605); break;       // 0x4825a0
            case Key.Z: _hud.ShowEnemyRing(false); break;
            case Key.X: _hud.ShowEnemyRing(true); break;
            case Key.F1: _strategic = false; if (_follow is { } near) Follow(near); break;
            case >= Key.F2 and <= Key.F8:       // 0x439220: battle view, from behind the followed ship
                (_strategic, _turn) = (false, 0);
                (_dist, _pitch) = (k.Keycode - Key.F2) switch { 0 => (1500, 20), 1 => (4000, 27), 2 => (10000, 35), 3 => (15000, 50), 4 => (25000, 60), 5 => (40000, 75), _ => (60000, 90) };
                break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Development: idle ships attack the nearest enemy or visit the objective markers.</summary>
    void PlayByItself()
    {
        foreach (var s in Commanded.ToArray())
        {
            if (s.Target != null || s.State == ShipState.Moving) continue;
            var t = Battle.World.Ships.Where(o => o.Alive && Battle.World.IsEnemy(MyTeam, o.TeamId)).MinBy(o => Num.Vector3.Distance(o.Pos, s.Pos));
            if (t != null) { if ((t.Sight[MyTeam] & Sight.CanAttack) != 0) Issue(new(OrderCode.Attack, [s], MyTeam, t.Id, -1)); else Issue(new(OrderCode.MoveTo, [s], MyTeam, t.Pos.X, t.Pos.Y, t.Pos.Z)); }
            else if (Battle.Markers.Find(m => !m.Hidden) is { } m) Issue(new(OrderCode.MoveTo, [s], MyTeam, m.Pos.X, m.Pos.Y, m.Pos.Z, 3000));
        }
    }

    // ---------------------------------------------------------------- for the overlay

    public Vector2? OnScreen(Num.Vector3 p)
    {
        var at = Coords.Position(p);
        return _cam.IsPositionBehind(at) ? null : _cam.UnprojectPosition(at);
    }
    public Num.Vector3 Drawn(Ship s) => At(_ships[s]);
    public float PixelsOf(float size, Num.Vector3 at) => size / Coords.Position(at).DistanceTo(_cam.Position) * GetViewport().GetVisibleRect().Size.Y / 0.572f;
}

/// <summary>Marks over the picture: selected ships, targets, objectives. Drawn at 1/600 of the window's height per unit like the panel.</summary>
public partial class MissionOverlay(MissionView view) : Control
{
    public MissionOverlay() : this(null!) { }
    static readonly Color Goal = Page.Rgb(0xffff40);

    public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

    public override void _Draw()
    {
        float k = GetViewportRect().Size.Y / 600;
        DrawSetTransform(Vector2.Zero, 0, Vector2.One * k);
        var hud = new MissionHud(view);
        var boxed = view.Boxed();
        var selection = view.SelectionWith(boxed, Input.IsKeyPressed(Key.Shift));
        var mouse = view.Box == null ? view.ShipAt(Pointer.At) : null;
        if (view.Box is { } area) DrawBox(new Rect2(area.Position / k, area.Size / k), boxed.Count == 0 ? 0 : selection.Count);
        foreach (var m in view.Battle.Markers)
            if (!m.Hidden && view.OnScreen(m.Pos) is { } p)
            {
                // the original's upright yellow frame
                float h = Math.Clamp(view.PixelsOf(1200, m.Pos) / k, 8, 60), w = h * 0.2f;
                DrawRect(new Rect2(p / k - new Vector2(w, h) / 2, w, h), Goal, false, 1);
                if (m.Name.Length > 0) UiFont.Get(4).Draw(this, m.Name, (int)(p.X / k + w), (int)(p.Y / k - 4), Goal);
            }
        if (view.MoveMark.Until > view.Battle.World.TickCount && view.OnScreen(view.MoveMark.Pos) is { } go) DrawArc(go / k, 6, 0, Mathf.Tau, 24, Page.Rgb(0x40ff60), 1);
        foreach (var s in view.Battle.World.Ships)
        {
            if (!s.Alive || !MissionView.Seen(s)) continue;
            bool selected = selection.Contains(s), target = view.Active?.Target == s;
            var pos = view.Drawn(s);
            if (view.OnScreen(pos) is not { } at) continue;
            at /= k;
            var c = hud.ColorOf(s);
            float size = view.PixelsOf(s.Class.Radius, pos) / k;
            if (size < 4) DrawRect(new Rect2(at - Vector2.One * 1.5f, 3, 3), c);
            if (!selected && !target && s != mouse) continue;
            float half = Math.Clamp(size * 0.7f, 8, 200);
            Vector2 corner = at + new Vector2(-half, -half * 0.6f - 12);
            float hull = s.HullIntegrity / 100, shield = Math.Clamp(s.ShieldsLevel / 100, 0, 1);
            // name on a line, a post with hull (green to red) at its left, shields along the line
            DrawRect(new Rect2(corner, 1.5f, 14), c.Darkened(0.5f));
            DrawRect(new Rect2(corner + new Vector2(0, 14 * (1 - hull)), 1.5f, 14 * hull), new Color(1 - hull, hull, 0.1f));
            DrawRect(new Rect2(corner + new Vector2(2, 11), 70, 1), c.Darkened(0.5f));
            DrawRect(new Rect2(corner + new Vector2(2, 11), 70 * shield, 1), c.Lightened(0.3f));
            UiFont.Get(5).Draw(this, $"{s.Name} (Class {s.Class.Size})", (int)corner.X + 4, (int)corner.Y - 3, c.Lightened(0.3f));
            if (boxed.Contains(s)) Corners(new Rect2(at - Vector2.One * half, Vector2.One * half * 2), 1.5f);
            if (target) DrawArc(at, half, 0, Mathf.Tau, 32, hud.ColorOf(s), 1);
        }
        if (view.Battle.Scores is { } points && Screens.State.Skirmish is { } skirmish) Points(points, skirmish);
    }

    static Color Side => Page.Rgb(UiArt.Dominion ? 0x2af5a7u : 0x81e1fcu);

    /// <summary>The selection box; the dark edge is for bright nebulae. The original has four plain lines (0x4381f0).</summary>
    void DrawBox(Rect2 r, int count)
    {
        DrawRect(r, Side with { A = 0.1f });
        DrawRect(r.Grow(1), new Color(0, 0, 0, 0.5f), false, 1);
        DrawRect(r, Side with { A = 0.7f }, false, 1);
        Corners(r, 3);
        if (count > 0) UiFont.Get(6).Draw(this, $"{count}", (int)r.End.X - 6, (int)r.Position.Y + 5, Side, 2);
    }

    /// <summary>Marks in the corners: angles for the Federation, blades for the Dominion.</summary>
    void Corners(Rect2 r, float thick)
    {
        float length = Math.Min(4 * thick, Math.Min(r.Size.X, r.Size.Y) / 2);
        if (length < 1) return;
        foreach (var (p, x, y) in new[] { (r.Position, 1, 1), (new Vector2(r.End.X, r.Position.Y), -1, 1), (r.End, -1, -1), (new Vector2(r.Position.X, r.End.Y), 1, -1) })
        {
            Vector2 At(float a, float b) => p + new Vector2(a * x, b * y);
            float t = Math.Min(thick, length);
            DrawColoredPolygon(UiArt.Dominion ? [p, At(length, 0), At(t / 2, t / 2), At(0, length)] : [p, At(length, 0), At(length, t / 2), At(t / 2, t / 2), At(t / 2, length), At(0, length)], Side);
        }
    }

    /// <summary>The bar of the original's ACTIVATE_SCORE, 0x437d30.</summary>
    void Points(int[] points, SkirmishState skirmish)
    {
        for (int i = 0, x = 241 + (UiCanvas.Wide - 800) / 2; i < points.Length; i++)
        {
            if (!Skirmish.Open(skirmish, view.Battle.Layout, i)) continue;
            var pic = UiArt.Get(0xa2a3);
            DrawTexture(pic.Texture, new Vector2(x + pic.X, 2 + pic.Y));
            var color = Page.Rgb(SkirmishPage.TeamColors[i]);
            UiFont.Get(4).Draw(this, UiFont.Get(4).Cut(ScorePage.NameOf(i), 40), x + 33, 3, color);
            UiFont.Get(6).Draw(this, $"{points[i]}", x + 33, 14, color);
            x += 72;
        }
    }
}
