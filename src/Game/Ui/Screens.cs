using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>The engine's screen numbers (GotoScreen 0x429980).</summary>
public enum ScreenId
{
    Defeat = 0, Mission = 1, Logo1 = 5, Logo2 = 6, MainMenu = 7, Intro = 9, Map = 10, Fleet = 11, Briefing = 12, Results = 13,
    Score = 14, Credits = 15, Victory = 17, Quit = 18, Skirmish = 27, LanGames = 28,
}

/// <param name="LayoutName">e.g. "F1Mis.lay"; custom missions: file name in rs/Missions</param>
/// <param name="MissionNumber">0-based</param>
/// <param name="Fleet">indices into <see cref="Roster.Ships"/> and <see cref="Roster.Captains"/>; empty for custom missions</param>
public sealed record MissionStart(string LayoutName, int MissionNumber, IReadOnlyList<(int ShipClass, int Captain)> Fleet);

/// <summary>What the mission reports for the results screen.</summary>
/// <param name="Objectives">state per objective of the briefing</param>
/// <param name="Ships">one per fleet slot in use, in order</param>
public sealed record MissionResult(IReadOnlyList<ObjectiveState> Objectives, IReadOnlyList<ShipResult> Ships);
public enum ObjectiveState { Hidden, Open, Done, Failed }
/// <param name="XpCount">events per XP_* kind (DW.Sim.Xp)</param>
/// <param name="XpPoints">experience per kind</param>
public sealed record ShipResult(bool Survived, int Credits, IReadOnlyList<int> XpCount, IReadOnlyList<float> XpPoints);

public sealed class FleetSlot
{
    public int Ship = -1, Name, Captain = -1;
    public List<int> Devices = [];
    public FleetSlot Copy() => new() { Ship = Ship, Name = Name, Captain = Captain, Devices = [.. Devices] };
}

/// <summary>Progress of the current campaign or the chosen custom mission.</summary>
public sealed class CampaignState
{
    public int Side, Mission;
    public int Credits = 14000;    // 0x41ae30
    public FleetSlot[] Fleet = [new(), new(), new(), new(), new(), new()];
    /// <summary>Captains whose rank, experience, skill or commendations have changed; index as in <see cref="Roster.Captains"/>.</summary>
    public Dictionary<int, Roster.Captain> Captains = [];
    public Roster.Captain Captain(int i) => Captains.GetValueOrDefault(i) ?? Screens.Roster.Captains[i];
    /// <summary>Layout file of a custom mission, else null.</summary>
    public string? Custom;
    /// <summary>Set in a skirmish, else null. Side is then the side of the player's race, Credits what is left to spend.</summary>
    public DW.Sim.SkirmishState? Skirmish;
}

/// <summary>Shows the menus and dialogs and moves between them. One instance lives in the scene; use the static members.</summary>
public partial class Screens : Control
{
    static Screens _i = null!;
    static Roster? _roster;
    readonly ColorRect _black = new() { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
    readonly UiCanvas _canvas = new();
    readonly List<Page> _pages = [];     // [0] the screen (missing during a mission), then dialogs

    public static Strings Strings => Main.Data.Strings;
    public static Roster Roster => _roster ??= new Roster(Main.Data);
    public static CampaignState State { get; set; } = new();
    public static ScreenId Current { get; private set; }
    public static bool InMission => Current == ScreenId.Mission;

    /// <summary>Raised when the player launches; the menus are gone and the mission can be built. Call <see cref="Finish"/> or <see cref="Goto"/> at its end.</summary>
    public static event Action<MissionStart>? MissionRequested;
    /// <summary>Raised when a mission has to be torn down (quit, restart, load).</summary>
    public static event Action? MissionClosed;
    /// <summary>Raised when a dialog over the mission opens (true) or the last one closes (false): pause.</summary>
    public static event Action<bool>? PauseChanged;
    /// <summary>Plays a movie of ds9media by its resource number (0x5ca..), then calls back. Without a player movies are skipped.</summary>
    public static Action<int, Action>? PlayMovie;
    /// <summary>Plays an interface sound by the engine's sound id.</summary>
    public static Action<int>? PlaySound;

    /// <summary>Black over everything below the pages, while a mission is loaded.</summary>
    public static bool Covered { set => _i._black.Visible = value; }

    public static void Sound(int id) => PlaySound?.Invoke(id);

    public override void _EnterTree() => _i = this;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        _black.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_black);
        AddChild(_canvas);
        AddChild(new Pointer());
    }

    public static void Goto(ScreenId screen)
    {
        bool left = InMission;
        if (left) MissionClosed?.Invoke();
        if (screen == ScreenId.Quit) { _i.GetTree().Quit(); return; }
        if (screen == ScreenId.Defeat) { Open(new DefeatDialog()); return; }
        if (screen == ScreenId.Victory) { Open(new VictoryDialog()); return; }
        if (screen is ScreenId.Briefing or ScreenId.Fleet or ScreenId.Results or ScreenId.Skirmish) UiArt.Dominion = State.Custom == null && State.Side == 1;
        if (screen == ScreenId.Intro)
        {
            _i.Clear();
            Movie(State.Side == 1 ? 0x5cc : 0x5ca, () => Goto(ScreenId.Briefing));
            return;
        }
        Current = screen;
        _i.Clear();
        _i._black.Visible = true;
        if (left || screen == ScreenId.MainMenu) DW.Game.Sound.Music(0x59f);     // 0x42b4a0, 0x46ab90; the other screens leave the music alone
        _i.Push(screen switch
        {
            ScreenId.Logo1 or ScreenId.Logo2 => new LogoPage(screen),
            ScreenId.MainMenu => new MainMenuPage(),
            ScreenId.Map => new MapPage(),
            ScreenId.Fleet => new FleetPage(),
            ScreenId.Briefing => new BriefingPage(),
            ScreenId.Results => new ResultsPage(LastResult ?? new([], [])),
            ScreenId.Credits => new CreditsPage(),
            ScreenId.Skirmish => new SkirmishPage(),
            ScreenId.LanGames => new LanGamesPage(),
            ScreenId.Score => new ScorePage(),
            _ => throw new ArgumentOutOfRangeException(nameof(screen), screen, null),
        });
    }

    static void Movie(int id, Action then) { if (PlayMovie != null) PlayMovie(id, then); else then(); }

    /// <summary>Starts a new campaign: 0 Federation, 1 Dominion.</summary>
    public static void NewCampaign(int side)
    {
        State = new CampaignState { Side = side };
        Goto(ScreenId.Intro);
    }

    /// <summary>Hides the menus and raises <see cref="MissionRequested"/>.</summary>
    public static void StartMission(MissionStart mission)
    {
        if (InMission) MissionClosed?.Invoke();
        _i.Clear();
        _i._black.Visible = false;
        Current = ScreenId.Mission;
        VictoryDialog.Continued = false;
        if (MissionRequested != null) MissionRequested(mission);
        else GD.Print($"mission requested: {mission.LayoutName} #{mission.MissionNumber}, {mission.Fleet.Count} ships");
    }

    /// <summary>Launches the mission of <see cref="State"/> with its fleet.</summary>
    public static void Launch()
    {
        if (State.Custom != null) StartMission(new(State.Custom, 0, []));
        else StartMission(new(State.Skirmish != null ? "" : Strings.Campaigns[State.Side][State.Mission].Layout, State.Mission,
            [.. State.Fleet.Where(f => f.Ship >= 0 && f.Captain >= 0).Select(f => (f.Ship, f.Captain))]));
    }

    public static Briefing Briefing()
    {
        if (State.Skirmish != null)
        {
            // guess: the goal the script set, not the general one of the only multiplayer briefing
            var b = Formats.Briefing.Parse([]);
            foreach (var o in ScorePage.Of?.Objectives ?? []) if (o.TextId > 0) b.Objectives.Add(new((ObjectiveKind)o.Type, 0, Strings[o.TextId]));
            return b;
        }
        if (State.Custom is not { } file) return Formats.Briefing.Parse(Main.Data.Missions.Read(Strings.Campaigns[State.Side][State.Mission].Briefing << 16));
        string path = Main.Data.PathOf($"rs/briefings/{System.IO.Path.GetFileNameWithoutExtension(file)}.txt");
        return Formats.Briefing.Parse(System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : []);
    }

    /// <summary>The mission is won: shows the results.</summary>
    public static void Finish(MissionResult result) { LastResult = result; Goto(ScreenId.Results); }
    public static MissionResult? LastResult { get; private set; }

    /// <summary>Opens a dialog over the current screen or the mission.</summary>
    public static void Open(Page dialog)
    {
        if (_i._pages.Count == 0) PauseChanged?.Invoke(true);
        _i.Push(dialog);
    }

    public static void Close(Page dialog)
    {
        if (!_i._pages.Remove(dialog)) return;
        dialog.QueueFree();
        if (InMission && _i._pages.Count == 0) PauseChanged?.Invoke(false);
    }

    /// <summary>Development: a key.</summary>
    public static void TestKey(Key key, char text = '\0') => _i.GetViewport().PushInput(new InputEventKey { Keycode = key, Unicode = text, Pressed = true }, true);

    public static bool DialogOpen => _i._pages.Count > (InMission ? 0 : 1);

    void Push(Page p) { _pages.Add(p); _canvas.Show(p); }
    void Clear()
    {
        if (_pages.Exists(p => p is BriefingPage)) DW.Game.Sound.StopVoices();      // not when the page leaves the tree: the next one speaks already
        foreach (var p in _pages) p.QueueFree();
        _pages.Clear();
    }

    /// <summary>Development: a mouse action at the original's 800x600 coordinates, wherever the layout puts them, on the topmost page or, without one, the HUD.
    /// "x,y" clicks, "x,y>x,y" drags, "x,y>x,y>" drags and keeps the button down. Before it: "~" only moves, "+" with Shift, "r" with the right button.</summary>
    public static void TestMouse(string action, Page? hud)
    {
        bool shift = action.StartsWith('+'), right = action.StartsWith('r');
        var places = action.TrimStart('~', '+', 'r').Split('>').Where(p => p != "").Select(p => p.Split(',')).Select(p => Place(new(float.Parse(p[0]), float.Parse(p[1])))).ToArray();
        var (button, mask) = right ? (MouseButton.Right, MouseButtonMask.Right) : (MouseButton.Left, MouseButtonMask.Left);
        Move(places[0], 0);
        if (action.StartsWith('~')) return;
        Press(places[0], true);
        for (int i = 1; i < places.Length; i++) { Move((places[i - 1] + places[i]) / 2, mask); Move(places[i], mask); }
        if (!action.EndsWith('>')) Press(places[^1], false);

        void Move(Vector2 to, MouseButtonMask held) => _i.GetViewport().PushInput(new InputEventMouseMotion { Position = to, GlobalPosition = to, Relative = to - Pointer.At, ButtonMask = held, ShiftPressed = shift }, true);
        void Press(Vector2 at, bool down) => _i.GetViewport().PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = button, ButtonMask = down ? mask : 0, Pressed = down, ShiftPressed = shift }, true);
        Vector2 Place(Vector2 at)
        {
            Page? p = _i._pages.LastOrDefault() ?? hud;
            var window = _i.GetViewportRect().Size;      // a mission without a dialog: the same place of the window
            return p != null ? ((UiCanvas)p.GetViewport().GetParent()).GetGlobalTransform() * (p.Position + p.FromOriginal(at)) : window / 2 + (at - new Vector2(400, 300)) * window.Y / 600;
        }
    }

    // 0x433711: in full screen, whoever switches to another program finds the game saved
    public override void _Notification(int what)
    {
        // a mission not yet loaded would replace the last save by nothing
        if (what == NotificationApplicationFocusOut && MissionView.Loading.IsCompleted && LanPlay.Session == null && Current is ScreenId.Mission or ScreenId.Fleet or ScreenId.Briefing && GetWindow().Mode == Window.ModeEnum.Fullscreen) Saves.AutoSave();
    }

    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } k) return;
        if (_pages.Count > 0) _pages[^1].Key(k);
        else if (InMission && k.Keycode == Key.Escape) Open(new EscapeDialog());
        else return;
        GetViewport().SetInputAsHandled();
    }
}

/// <summary>Drawing area 600 high and as wide as the window's shape allows, at least 800. The picture is composed at the original
/// size first, so neighbouring pictures and glyphs get no seams.</summary>
public partial class UiCanvas : SubViewportContainer
{
    readonly SubViewport _view = new() { Size = new Vector2I(800, 600), TransparentBg = true, Disable3D = true, HandleInputLocally = false };
    /// <summary>Width of the window in the interface's units: 800 at 4:3, 1067 at 16:9, 1400 at 21:9.</summary>
    public static int Wide { get; private set; } = 800;
    /// <summary>Restricts mouse input to a part of the area (the HUD leaves the rest to the mission).</summary>
    public Func<Vector2, bool>? Hit;

    public UiCanvas() => AddChild(_view);

    public void Show(Page p) { _view.AddChild(p); p.Place(); }

    public override void _Ready() { GetViewport().SizeChanged += Fit; Fit(); }
    public override void _ExitTree() => GetViewport().SizeChanged -= Fit;

    void Fit()
    {
        var size = GetViewportRect().Size;
        float s = Mathf.Min(size.X / 800, size.Y / 600);
        Wide = Mathf.Max(800, Mathf.CeilToInt(size.X / s - 0.01f));
        _view.Size = new Vector2I(Wide, 600);
        Size = new Vector2(Wide, 600);
        Scale = new Vector2(s, s);
        foreach (var c in _view.GetChildren()) ((Page)c).Place();
        // the bottom edge stays at the window's: the HUD stands there
        Position = new Vector2((size.X - Wide * s) / 2, Hit == null ? (size.Y - 600 * s) / 2 : size.Y - 600 * s);
    }

    public override bool _HasPoint(Vector2 p) => new Rect2(0, 0, Wide, 600).HasPoint(p) && (Hit == null ? _view.GetChildCount() > 0 : Hit(p));
}
