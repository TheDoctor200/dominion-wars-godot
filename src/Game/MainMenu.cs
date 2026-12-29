using System;
using DW.Formats;
using DW.Game.Ui;
using Godot;

namespace DW.Game;

/// <summary>Start of the game: the menus. Development: --ui=PAGE (Mission: the mission at once with ships of the first shop; a screen or dialog class of DW.Game.Ui; Hud: the command panel with invented ships), --side=0|1, --mission=N, --custom=FILE.lay,
/// --load=NAME (a saved game), --click=x,y;x,y (the original's 800x600 coordinates at any window size, one action every 0.2 s, the mouse stays at the last; more in Screens.TestMouse; "esc" presses Esc, "key:A" another key, "type:TEXT" writes, "wait:N" waits N seconds, "until:found|startable|battle|over|score" for the other PC of a LAN game, "hang:N" stops everything for N seconds, "order:N[,A]" gives an order to the selected ships, such as 9,ID to dock, "shot:NAME" takes a picture, "quit", "away" and "back" are the focus)</summary>
public partial class MainMenu : Node
{
    Hud? _hud;

    public override void _Ready()
    {
        Start();
        if (Main.Arg("click") is { } clicks) Click(clicks);
    }

    async void Click(string clicks)
    {
        foreach (string c in clicks.Split(';'))
        {
            await MissionView.Loading;
            await ToSignal(GetTree().CreateTimer(0.2), SceneTreeTimer.SignalName.Timeout);
            if (c is "away" or "back") { Main.Away(c == "away"); continue; }
            if (c.StartsWith("key:")) { Screens.TestKey(Enum.Parse<Key>(c[4..])); continue; }
            if (c.StartsWith("type:")) { foreach (char x in c[5..]) Screens.TestKey(Key.None, x); continue; }
            if (c.StartsWith("wait:")) { await ToSignal(GetTree().CreateTimer(double.Parse(c[5..], System.Globalization.CultureInfo.InvariantCulture)), SceneTreeTimer.SignalName.Timeout); continue; }
            if (c.StartsWith("shot:"))
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                GetViewport().GetTexture().GetImage().SavePng(Main.Arg("shot")!.Replace(".png", $"-{c[5..]}.png"));
                continue;
            }
            if (c.StartsWith("hang:")) { System.Threading.Thread.Sleep(1000 * int.Parse(c[5..])); continue; }
            if (c.StartsWith("order:")) { var o = System.Array.ConvertAll(c[6..].Split(','), int.Parse); MissionView.Current?.OnOrder(new HudOrder(o[0], o.Length > 1 ? o[1] : 0)); continue; }
            if (c == "quit") { GetTree().Quit(); continue; }
            if (c.StartsWith("until:"))
            {
                while (!(c[6..] switch { "found" => LanGamesPage.Found, "startable" => LanPlay.Session is { CanStart: true }, "battle" => MissionView.Current != null && !Screens.DialogOpen, "over" => MissionView.Current is { Decided: true } && Screens.DialogOpen, _ => Screens.Current == ScreenId.Score }))
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                continue;
            }
            if (c == "esc") { Screens.TestKey(Key.Escape); continue; }
            Screens.TestMouse(c, _hud);
        }
    }

    void Start()
    {
        AddChild(new Screens());
        AddChild(new LanPlay());
        Screens.MissionRequested += StartMission;
        Screens.MissionClosed += CloseMission;
        Screens.PauseChanged += Pause;
        Screens.PlayMovie = PlayMovie;
        TutorialDialog.Chosen += Tutorial;
        Screens.PlaySound = id => Sound.Play(id);
        UiOptions.Changed += Volumes;
        Volumes();
        Screens.State.Side = int.Parse(Main.Arg("side") ?? "0");
        Screens.State.Mission = int.Parse(Main.Arg("mission") ?? "0");
        Screens.State.Custom = Main.Arg("custom");
        string? ui = Main.Arg("ui");
        if (Main.Arg("load") is { } name) { Load(name); return; }
        if (ui == "Hud") { ShowHud(); return; }
        if (ui == "Mission") { TryMission(); return; }
        if (ui == "Results")    // invented result
        {
            FillFleet();
            // hits, kills, repairs, enemies of all four races
            int[] count = [20, 40, 0, 3, 2, 25, 0, 0, 5, 0, 10, 0, 0, 1, 1, 1, 1];
            float[] points = [40, 320, 0, 450, 300, 25, 0, 0, 20, 0, 50, 0, 0, 1, 1, 1, 1];
            Screens.Finish(new([ObjectiveState.Done, ObjectiveState.Failed], [new(true, 200, count, points), new(false, 0, new int[17], new float[17]),
                new(true, 150, [20, .. new int[16]], [40, .. new float[16]]), new(true, 100, count, points)]));
            return;
        }
        if (Enum.TryParse(ui, out ScreenId s)) { Screens.Goto(s); return; }
        if (ui == null && (Main.Arg("shot") == null || Main.Arg("films") != null))      // --films=1: also for pictures
        {
            // publisher and studio films, then the opening
            PlayMovie(0x5c5, () => PlayMovie(0x5c7, () => PlayMovie(0x5c6, () => PlayMovie(0x5c9, () => Screens.Goto(ScreenId.MainMenu)))));
            return;
        }
        Screens.Goto(ScreenId.MainMenu);
        if (ui == null) return;
        var type = Type.GetType("DW.Game.Ui." + ui) ?? throw new ArgumentException("no page " + ui);
        Screens.Open((Page)Activator.CreateInstance(type, type.GetConstructor([]) != null ? [] : type == typeof(MessageDialog) ? ["Text", (Action)(() => { })] : [false])!);
    }

    static async void Load(string name)
    {
        bool ok = Saves.Resume(name);
        await MissionView.Loading;
        GD.Print($"load {name}: {ok}, tick {MissionView.Current?.Battle.World.TickCount}");
    }

    void ShowHud()
    {
        UiArt.Dominion = Screens.State.Side == 1;
        Screens.StartMission(new("", 0, []));
        var model = new DummyHudModel(Screens.State.Side);
        var hud = _hud = Hud.Create(this, model);
        MoveChild(hud.GetParent().GetParent(), 0);
        hud.Ordered += o => { GD.Print("order ", o); model.Apply(o); };
        hud.ShipClicked += (id, _) => { if (hud.Picking != HudPick.None) hud.PickTarget(id); else model.Select(id); };
        hud.MapClicked += (at, id, button) => { GD.Print($"map {at} object {id} {button}"); if (hud.Picking != HudPick.None && id != 0) hud.PickTarget(id); };
        hud.PickChanged += p => GD.Print("pick ", p);
    }

    public override void _ExitTree()
    {
        Screens.MissionRequested -= StartMission;
        Screens.MissionClosed -= CloseMission;
        Screens.PauseChanged -= Pause;
        TutorialDialog.Chosen -= Tutorial;
        UiOptions.Changed -= Volumes;
    }

    static void Volumes()
    {
        Sound.SetVolume(SoundCategory.Music, UiOptions.Music);
        Sound.SetVolume(SoundCategory.Sfx, UiOptions.Effects);
        Sound.SetVolume(SoundCategory.Voice, UiOptions.Voice);
    }

    void StartMission(MissionStart start)
    {
        UiArt.Dominion = Screens.State is { Custom: null, Side: 1 };
        MissionView.Start(this, start);
    }

    static void CloseMission()
    {
        if (MissionView.Current is not { } v) return;
        v.GetParent().RemoveChild(v);        // at once: a restart creates the next one before queued nodes go
        v.QueueFree();
        LanPlay.Leave();
    }

    // the panel and all effects are below the view
    static void Pause(bool on) { if (MissionView.Current is { } v && (!on || v.Net == null)) v.ProcessMode = on ? ProcessModeEnum.Disabled : ProcessModeEnum.Inherit; }

    void Tutorial(int n) => PlayMovie(0x5ce + n, () => Screens.Goto(ScreenId.Map));

    void PlayMovie(int id, Action then)
    {
        Sound.StopAll();
        var player = new MoviePlayer();
        AddChild(player);
        player.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        player.Finished += () => { player.QueueFree(); then(); };
        player.Play(id);
    }

    static void TryMission() { FillFleet(); Screens.Launch(); }

    static void FillFleet()
    {
        var c = Screens.State;
        var offer = Screens.Roster.Available(c.Side, c.Mission);
        for (int i = 0; i < 6 && c.Custom == null; i++)
        {
            var o = offer.Ships[i % offer.Ships.Count];
            (c.Fleet[i].Ship, c.Fleet[i].Name, c.Fleet[i].Captain) = (o.Ship, o.Names[i / offer.Ships.Count % o.Names.Count], offer.Captains[i % offer.Captains.Count]);
        }
    }
}
