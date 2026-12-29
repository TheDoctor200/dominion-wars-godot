using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>Framed window in the middle of the screen (0x423a80, 0x4342d0). Widget positions are relative to it.</summary>
public abstract partial class Dialog : Page
{
    protected readonly int X0, Y0, W, H;
    readonly string _title;

    protected Dialog(int w, int h, string title)
    {
        (W, H, _title) = (w, h, title);
        (X0, Y0) = ((800 - w) / 2, (600 - h) / 2);
    }

    /// <param name="pic">0x12 140 wide, 0x15 180, 0x18 371</param>
    protected new Widget Button(int id, int x, int y, int pic, string text, Action click) => base.Button(id, X0 + x, Y0 + y, pic, text, click);
    /// <summary>Button whose label comes from the engine's static widget table.</summary>
    protected Widget Static(int id, int x, int y, int pic, Action click) => Button(id, x, y, pic, S.WidgetText(id, x, y), click);

    protected void Close() => Screens.Close(this);
    /// <summary>Closes this dialog and opens another.</summary>
    protected void Switch(Page to) { Screens.Open(to); Close(); }
    protected virtual void Cancel() => Close();
    public override void Key(InputEventKey e) { if (e.Keycode == Godot.Key.Escape) Cancel(); }

    protected override void Paint()
    {
        Frame();
        if (_title != "") Text(8, _title, X0 + W / 2, Y0 + 16, 0xfafafa, 1);
    }

    void Frame()
    {
        Row(9, Y0, 32);
        for (int y = 32; y < H - 32; y += 32) Row(15, Y0 + y, Math.Min(32, H - 32 - y));
        Row(12, Y0 + H - 32, 32);

        void Row(int entry, int y, int h)     // left 100, middle repeated, right 100
        {
            PicPart(entry, X0, y, new Rect2(0, 0, 100, h));
            for (int x = 100; x < W - 100; x += 32) PicPart(entry + 1, X0 + x, y, new Rect2(0, 0, Math.Min(32, W - 100 - x), h));
            PicPart(entry + 2, X0 + W - 100, y, new Rect2(0, 0, 100, h));
        }
    }

    /// <summary>Horizontal slider with arrows (0x4217c0), value 0..1.</summary>
    protected void Slider(int id, int x, int y, string label, Func<float> get, Action<float> set)
    {
        const int arrow = 23, knob = 15, length = 299;
        x += X0 + arrow; y += Y0;
        Arrow(id + 1, x - arrow, 0x24, -0.1f);
        Add(new Widget
        {
            Id = id, X = x, Y = y, W = length, H = 15,
            Drag = (mx, _) => set(Math.Clamp((mx - knob / 2f) / (length - knob), 0, 1)),
            Draw = w =>
            {
                Pic(0x22, x, y);
                Pic(0x23, x + (int)(get() * (length - knob)), y - 2);
                Text(5, label, x - 12, y - 16, 0xfafafa);
                Text(4, "Min", x, y + 19, 0xfafafa);
                Text(4, "Max", x + length, y + 19, 0xfafafa, 2);
            },
        });
        Arrow(id + 2, x + length, 0x27, 0.1f);

        void Arrow(int n, int ax, int pic, float step) =>
            Add(new Widget { Id = n, X = ax, Y = y, Pic = pic, Two = true, Click = () => set(Math.Clamp(get() + step, 0, 1)) });
    }

    /// <summary>One of several values between the slider's arrows; the right one is in line with those of the sliders.</summary>
    protected void Choice(int y, string label, Func<string> text, Action<int> step)
    {
        const int width = 170, right = 354;
        int x = X0 + right - width;
        y += Y0;
        Add(new Widget
        {
            X = x, Y = y, W = width, H = 15,
            Draw = _ =>
            {
                Text(5, label, X0 + 43, y, 0xfafafa);
                PicPart(0x22, x, y, new Rect2(0, 0, width, 15));
                Text(5, text(), x + width / 2, y, 0xfafafa, 1);
            },
        });
        Add(new Widget { X = x - 23, Y = y, Pic = 0x24, Two = true, Click = () => step(-1) });
        Add(new Widget { X = x + width, Y = y, Pic = 0x27, Two = true, Click = () => step(1) });
    }
}

/// <summary>Scrolling list with a bar (0x4206c0) for dialogs: eleven rows.</summary>
public abstract partial class ListDialog(int w, int h, string title) : Dialog(w, h, title)
{
    protected const int Rows = 11;
    protected int Selected = -1, Top;
    protected abstract int Count { get; }
    protected virtual void Choose(int row) => Selected = row;
    protected virtual void DrawRow(int row, int x, int y, int width) { }

    /// <param name="group">4 or 5: art of the list</param>
    /// <param name="scrollAt">x of the scroll bar inside the dialog</param>
    protected void List(int x, int y, int group, int row, int down, int bar, int scrollAt)
    {
        x += X0; y += Y0; scrollAt += X0;
        int g = group << 8;
        var cell = UiArt.Get(g + row);
        int rh = UiArt.Get(g + bar).H / Rows;
        for (int i = 0; i < Rows; i++)
        {
            int n = i;
            Add(new Widget
            {
                X = x, Y = y + i * rh, W = cell.W, H = rh, Click = () => { if (Top + n < Count) Choose(Top + n); },
                Draw = me =>
                {
                    int r = Top + n;
                    Pic(g + row + (r >= Count ? 0 : (me.Hover ? 2 : 0) + (r == Selected ? 1 : 0)), me.X, me.Y);
                    if (r < Count) DrawRow(r, me.X, me.Y, cell.W);
                },
            });
        }
        int len = UiArt.Get(g + bar).H, knob = UiArt.Get(g + 2).H;
        Add(new Widget { X = scrollAt, Y = y - UiArt.Get(g + 3).H, Pic = g + 3, Two = true, Click = () => Wheel(-1) });
        Add(new Widget
        {
            X = scrollAt, Y = y, W = 16, H = len,
            Drag = (_, my) => Top = Math.Clamp((int)Math.Round((my - knob / 2f) / (len - knob) * (Count - Rows)), 0, Math.Max(0, Count - Rows)),
            Draw = _ =>
            {
                Pic(g + bar, scrollAt, y);
                if (Count > Rows) Pic(g + 2, scrollAt, y + Top * (len - knob) / (Count - Rows));
            },
        });
        Add(new Widget { X = scrollAt, Y = y + len, Pic = g + down, Two = true, Click = () => Wheel(1) });
    }

    protected override void Wheel(int lines) => Top = Math.Clamp(Top + lines, 0, Math.Max(0, Count - Rows));
}

/// <summary>Question or message (0x423760), picture 0/1 sets its size.</summary>
public sealed partial class MessageDialog : Dialog
{
    readonly string _text;
    readonly Action? _ok;
    readonly bool _ask;

    /// <param name="ask">false: there is no way but ok</param>
    public MessageDialog(string text, Action? ok = null, bool ask = true) : base(300, 200, "")
    {
        (_text, _ok, _ask) = (text, ok, ask);
        Button(0x4a8, 75, 110, 0x12, S[1127], Ok);
        if (ok != null && ask) Button(0x4a9, 75, 150, 0x12, S[1162], Close);
    }

    void Ok() { Close(); _ok?.Invoke(); }
    protected override void Cancel() { if (_ask) Close(); else Ok(); }
    public override void Key(InputEventKey e) { if (e.Keycode is Godot.Key.Enter or Godot.Key.KpEnter) Ok(); else base.Key(e); }
    protected override void Paint() { base.Paint(); Box(7, _text, X0 + 9, Y0 + 35, W - 17, H - 20, 0xfafafa, 20, 1); }
}

/// <summary>Esc in the menus and in a mission (0x4352e0).</summary>
public sealed partial class EscapeDialog : Dialog
{
    static bool Lan => MissionView.Current is { Net: not null };

    public EscapeDialog() : base(400, Lan ? 318 : 462, S.WidgetText(0x49d, 0, 0))
    {
        bool mission = Screens.InMission;
        Item(0x49e, 1130, Close);
        Item(0x4a5, 1147, () => Switch(new ObjectivesDialog(true)));
        Item(0x4a4, 1136, () => Switch(new OptionsDialog(true)));
        if (Lan)       // no saving, no way back: the others play on
        {
            Item(0x4a0, 1145, () => Ask(1145, () => Screens.Goto(MissionView.Current!.Decided ? ScreenId.Score : ScreenId.MainMenu)));
            Item(0x49f, 1131, () => Ask(1131, () => Screens.Goto(ScreenId.Quit)));
            return;
        }
        Item(0x4a1, 1133, () => Switch(new LoadDialog(true)));
        Item(0x4a2, 1134, () => Switch(new SaveDialog()));
        Item(0x4a3, 1135, () => Ask(1135, Screens.Launch)).Disabled = !mission;
        if (mission && VictoryDialog.Continued) Item(0x4a0, 0x475, () => Switch(new VictoryDialog()));
        else Item(0x4a0, 1145, () => Ask(1145, () => Screens.Goto(ScreenId.MainMenu)));
        Item(0x49f, 1131, () => Ask(1131, () => Screens.Goto(ScreenId.Quit)));

        Widget Item(int id, int text, Action click) => Button(id, 14, 62 + 48 * Widgets.Count, 0x18, S[text], click);
        void Ask(int text, Action yes) => Screens.Open(new MessageDialog(S[text] + "?", yes));
    }
}

/// <summary>Mission objectives (0x4752d0 / 0x475360). During a mission it shows their state from <see cref="States"/>.</summary>
public sealed partial class ObjectivesDialog : Dialog
{
    /// <summary>State per objective of the briefing; set by the mission.</summary>
    public static IReadOnlyList<ObjectiveState> States { get; set; } = [];
    readonly bool _back;
    readonly Briefing _b = Screens.Briefing();

    /// <param name="back">return to the Esc menu</param>
    public ObjectivesDialog(bool back = false) : base(300, 326, S[1147])
    {
        _back = back;
        Static(0x404, 60, 278, 0x15, Cancel);
    }

    protected override void Cancel() { if (_back) Switch(new EscapeDialog()); else Close(); }

    protected override void Paint()
    {
        base.Paint();
        int line = 0, n = 0;
        for (int i = 0; i < _b.Objectives.Count; i++)
        {
            var state = i < States.Count ? States[i] : ObjectiveState.Open;
            if (state == ObjectiveState.Hidden) continue;
            // 0x475360 takes entries 1, 0x0e and 0x6a of whatever palette is active; behind the HUD that is white, light green and a dark
            // green for failed objectives, which nobody can read: red on purpose
            uint c = state == ObjectiveState.Done ? 0x20c020u : state == ObjectiveState.Failed ? 0xd02020u : 0xfafafa;
            int y = Y0 + 62 + line * 8;
            Text(0, $"{++n}.", X0 + 20, y, c, 2);
            string word = S[state == ObjectiveState.Done ? 1262 : state == ObjectiveState.Failed ? 1263 : 1264];
            Text(0, word[..Math.Min(3, word.Length)], X0 + W - 12, y, c, 2);
            line += 1 + Box(0, _b.Objectives[i].Text, X0 + 28, y, W - 43, H, c, 8);
        }
    }
}

/// <summary>Values of the options dialog, kept in <see cref="Main.ConfigPath"/>; those of the graphics dialog are in <see cref="Graphics"/>.</summary>
public static class UiOptions
{
    const string Section = "options";
    /// <summary>All 0..1 as the sliders show them; the engine's defaults.</summary>
    public static float Difficulty = 0.5f, GameSpeed = 0.5f, Music = 0.5f, Effects = 0.7f, Voice = 0.7f;
    public const int MaxName = Net.Lan.MaxName;
    /// <summary>In LAN games. Never taken from the system: everybody on the network can read it.</summary>
    public static string PlayerName = "Player";
    public static event Action? Changed;

    public static void Load()
    {
        var c = new ConfigFile();
        if (c.Load(Main.ConfigPath) != Error.Ok) return;
        Difficulty = Get("difficulty", Difficulty); GameSpeed = Get("speed", GameSpeed);
        Music = Get("music", Music); Effects = Get("effects", Effects); Voice = Get("voice", Voice);
        PlayerName = Net.Lan.Clean((string)c.GetValue("lan", "name", PlayerName), MaxName);
        float Get(string key, float d) => (float)c.GetValue(Section, key, d);
    }

    public static void Save()
    {
        var c = new ConfigFile();
        c.Load(Main.ConfigPath);      // the installation path is in there too
        c.SetValue("lan", "name", PlayerName);
        c.SetValue(Section, "difficulty", Difficulty); c.SetValue(Section, "speed", GameSpeed);
        c.SetValue(Section, "music", Music); c.SetValue(Section, "effects", Effects); c.SetValue(Section, "voice", Voice);
        c.Save(Main.ConfigPath);
    }

    public static void Raise() => Changed?.Invoke();
}

/// <summary>Options (0x436150). The original's sixth slider, gamma, is the brightness of the graphics dialog.</summary>
public sealed partial class OptionsDialog : Dialog
{
    readonly bool _back;
    readonly (float, float, float, float, float) _old = (UiOptions.Difficulty, UiOptions.GameSpeed, UiOptions.Music, UiOptions.Effects, UiOptions.Voice);

    public OptionsDialog(bool back = false) : base(400, back ? 450 : 496, S[1136])
    {
        _back = back;
        Slider(0x459, 32, 50, "Difficulty", () => UiOptions.Difficulty, v => { UiOptions.Difficulty = v; UiOptions.Raise(); });
        Slider(0x45d, 32, 100, "Game speed", () => UiOptions.GameSpeed, v => { UiOptions.GameSpeed = v; UiOptions.Raise(); });
        Slider(0x465, 32, 150, "Music volume", () => UiOptions.Music, v => { UiOptions.Music = v; UiOptions.Raise(); });
        Slider(0x461, 32, 200, "Effects volume", () => UiOptions.Effects, v => { UiOptions.Effects = v; UiOptions.Raise(); });
        Slider(0x469, 32, 250, "Voice volume", () => UiOptions.Voice, v => { UiOptions.Voice = v; UiOptions.Raise(); });
        Button(0, 110, 312, 0x15, "Graphics", () => Screens.Open(new GraphicsDialog()));
        Button(0x477, 110, 358, 0x15, "Keyboard", () => Screens.Open(new KeysDialog()));
        if (!back) Button(0, 110, 404, 0x15, "Game folder", () => ((Main)GetTree().CurrentScene).AskForInstall(Main.Data.Root));
        Button(0x46d, 40, H - 46, 0x12, S[1162], Cancel);
        Button(0x472, 220, H - 46, 0x12, S[1127], () => { UiOptions.Save(); Leave(); });
    }

    protected override void Cancel()
    {
        (UiOptions.Difficulty, UiOptions.GameSpeed, UiOptions.Music, UiOptions.Effects, UiOptions.Voice) = _old;
        UiOptions.Raise();
        Leave();
    }
    void Leave() { if (_back) Switch(new EscapeDialog()); else Close(); }
}

/// <summary>Not in the original. Everything shows at once; OK saves it, whatever becomes of the options dialog below.</summary>
public sealed partial class GraphicsDialog : Dialog
{
    readonly Graphics.Options _old = Graphics.Now;

    public GraphicsDialog() : base(400, 450, "Graphics")
    {
        int y = 66;
        OnOff("Display", () => Graphics.Now.Window, v => Graphics.Now.Window = v, "Full screen", "Window");
        Row("Resolution", () => Graphics.SizeText, step =>
            (Graphics.Now.Width, Graphics.Now.Height) = Next(Graphics.Sizes(), (Graphics.Now.Width, Graphics.Now.Height), step));
        Level("Anti-aliasing", Graphics.MsaaLevels, () => Graphics.Now.Msaa, v => Graphics.Now.Msaa = v, "x MSAA");
        Level("Texture filter", Graphics.FilterLevels, () => Graphics.Now.Filter, v => Graphics.Now.Filter = v, "x anisotropic");
        OnOff("VSync", () => Graphics.Now.VSync, v => Graphics.Now.VSync = v, "Off", "On");
        Level("Frame limit", Graphics.Limits, () => Graphics.Now.Limit, v => Graphics.Now.Limit = v, " fps");
        OnOff("Glow", () => Graphics.Now.Glow, v => Graphics.Now.Glow = v, "Off", "On");
        // the middle, today's picture, has to be easy to find again
        Slider(0, 32, y + 14, "Brightness", () => Graphics.Now.Brightness, v => { Graphics.Now.Brightness = Math.Abs(v - 0.5f) < 0.02f ? 0.5f : v; Graphics.Apply(); });
        Button(0, 40, 404, 0x12, S[1162], Cancel);
        Button(0, 220, 404, 0x12, S[1127], () => { Graphics.Save(); Close(); });

        void Row(string label, Func<string> text, Action<int> step) { Choice(y, label, text, n => { step(n); Graphics.Apply(); }); y += 30; }
        void OnOff(string label, Func<bool> get, Action<bool> set, string off, string on) => Row(label, () => get() ? on : off, _ => set(!get()));
        void Level(string label, int[] all, Func<int> get, Action<int> set, string unit) => Row(label, () => get() == 0 ? "Off" : get() + unit, step => set(Next(all, get(), step)));
        static T Next<T>(T[] all, T now, int step) => all[(Math.Max(0, Array.IndexOf(all, now)) + step + all.Length) % all.Length];
    }

    protected override void Cancel() { Graphics.Now = _old; Graphics.Apply(); Close(); }

    protected override void Paint()
    {
        base.Paint();
        Text(4, "Full screen: resolution of the 3D picture, the interface stays sharp.", X0 + W / 2, Y0 + 360, 0xfafafa, 1);
    }
}

/// <summary>The keys of the mission view with the engine's defaults (0x439660). The dialog shows them; it didn't change them in the original either.</summary>
public sealed partial class KeysDialog : ListDialog
{
    /// <summary>Text id of the action and its key, in the original's order. Text ids name the action: 0x510 PIP window, 0x50d fog grid, ...</summary>
    public static readonly IReadOnlyList<(int Action, Key Key, string Modifier)> Keys =
    [
        (0x510, Godot.Key.P, ""), (0x50d, Godot.Key.G, ""), (0x50e, Godot.Key.L, ""), (0x50f, Godot.Key.Space, ""), (0x54b, Godot.Key.F, ""),
        (0x53f, Godot.Key.J, ""), (0x540, Godot.Key.M, ""), (0x541, Godot.Key.H, ""),
        (0x543, Godot.Key.Right, ""), (0x544, Godot.Key.Left, ""), (0x545, Godot.Key.Up, ""), (0x546, Godot.Key.Down, ""),
        (0x547, Godot.Key.Right, "Shift+"), (0x548, Godot.Key.Left, "Shift+"), (0x549, Godot.Key.Up, "Shift+"), (0x54a, Godot.Key.Down, "Shift+"),
        (0x511, Godot.Key.R, ""), (0x512, Godot.Key.Slash, ""), (0x513, Godot.Key.Backspace, ""),
        (0x514, Godot.Key.F1, ""), (0x515, Godot.Key.F2, ""), (0x516, Godot.Key.F3, ""), (0x517, Godot.Key.F4, ""),
        (0x518, Godot.Key.F5, ""), (0x519, Godot.Key.F6, ""), (0x51a, Godot.Key.F7, ""), (0x51b, Godot.Key.F8, ""),
        (0x51c, Godot.Key.A, ""), (0x53c, Godot.Key.Z, ""), (0x53d, Godot.Key.X, ""),
    ];

    protected override int Count => Keys.Count;

    public KeysDialog() : base(500, 450, S.WidgetText(0x4d3, 0, 0))
    {
        List(40, 62, 5, 9, 6, 14, 434);
        Static(0x4d6, 180, 402, 0x12, Close);
    }

    protected override void DrawRow(int row, int x, int y, int width)
    {
        var k = Keys[row];
        Text(6, S[k.Action], x + 20, y + 3, 0xfafafa);
        Text(6, k.Modifier + OS.GetKeycodeString(k.Key), x + width - 20, y + 3, 0xfafafa, 2);
    }
}

/// <summary>Victory (0x435990) and defeat (0x435b20).</summary>
public sealed partial class VictoryDialog : Dialog
{
    /// <summary>What the first button does; the mission sets it to report its result.</summary>
    public static Action Next { get; set; } = () => Screens.Finish(new([], []));

    /// <summary>The player went on after the victory; the Esc menu leads back here.</summary>
    public static bool Continued { get; set; }

    public VictoryDialog() : base(300, 174, S[1141])
    {
        bool skirmish = Screens.State.Skirmish != null;
        Button(0x3fe, 60, 62, 0x15, S[skirmish ? 0x464 : Screens.State.Custom == null ? 0x476 : 0x477], () => { Close(); if (skirmish) Screens.Goto(ScreenId.Score); else if (Screens.State.Custom == null) { Saves.AutoSave(); Next(); } else Screens.Goto(ScreenId.MainMenu); });
        Button(0x3ff, 60, 110, 0x15, S[1144], () => { Continued = true; Close(); });
    }
}

public sealed partial class DefeatDialog : Dialog
{
    public DefeatDialog() : base(300, MissionView.Current is { Net: not null } ? 174 : Screens.State.Skirmish != null ? 126 : 222, S.WidgetText(0x400, 0, 0))
    {
        if (Screens.State.Skirmish != null)      // only the way out
        {
            Button(0x403, 60, 62, 0x15, S.WidgetText(0x403, 60, 158), () => Screens.Goto(ScreenId.Score));
            // the battle of the others goes on, and all of it if this is the host
            if (MissionView.Current is { Net: not null }) Button(0x3ff, 60, 110, 0x15, S[1144], Close);
            return;
        }
        Static(0x401, 60, 62, 0x15, Screens.Launch);
        Static(0x402, 60, 110, 0x15, () => Screens.Open(new LoadDialog()));
        Static(0x403, 60, 158, 0x15, () => Screens.Goto(ScreenId.MainMenu));
    }
    protected override void Cancel() { }
}

/// <summary>Loading (0x4344b0): set <see cref="Progress"/> 0..1, close with <see cref="Screens.Close"/>. Used by <see cref="MissionView.Start"/>.</summary>
public sealed partial class LoadingDialog : Dialog
{
    public float Progress;
    public LoadingDialog() : base(400, 110, S.WidgetText(0x493, 0, 0)) { }
    protected override void Paint()
    {
        if (Time < 0.2) return;      // most missions are ready by then, the window would only flash
        base.Paint();
        Pic(0x2e, X0 + 50, Y0 + 50);
        PicPart(0x2f, X0 + 50, Y0 + 50, new Rect2(0, 0, 299 * Progress, 15));
    }
    protected override void Cancel() { }
}

public sealed partial class TutorialDialog : Dialog
{
    /// <summary>Raised with 0 fleet setup, 1 camera and movement, 2 tactical interface.</summary>
    public static event Action<int>? Chosen;

    public TutorialDialog() : base(300, 270, S.WidgetText(0x447, 0, 0))
    {
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            Static(0x448 + i, 60, 62 + 48 * i, 0x15, () => { Close(); Chosen?.Invoke(n); }).Disabled = Chosen == null;
        }
        Static(0x44b, 60, 206, 0x15, Close);
    }
}

public sealed partial class CustomMissionDialog : ListDialog
{
    readonly string[] _files;
    readonly Widget _ok;
    protected override int Count => _files.Length;

    public CustomMissionDialog() : base(600, 450, S[1129] + " " + S[731])
    {
        _files = [.. System.IO.Directory.GetFiles(Main.Data.PathOf("rs/Missions"), "*.lay").Select(f => System.IO.Path.GetFileName(f)).Order(StringComparer.OrdinalIgnoreCase)];
        List(142, 62, 4, 9, 6, 13, 458);
        Button(0x485, 80, 388, 0x15, S[1123], Close);
        _ok = Button(0x483, 340, 388, 0x15, S[1129], Start);
        _ok.Disabled = true;
    }

    protected override void Choose(int row)
    {
        if (row == Selected) { Start(); return; }
        Selected = row;
        _ok.Disabled = false;
    }

    void Start() { Screens.State = new CampaignState { Custom = _files[Selected] }; Screens.Goto(ScreenId.Briefing); }
    protected override void DrawRow(int row, int x, int y, int width) => Text(6, System.IO.Path.GetFileNameWithoutExtension(_files[row]), x + 36, y + 3, 0xfafafa);
}

/// <summary>Saved games: user://saves/NAME.cfg. The campaign, and during a mission also the battle (<see cref="MissionView.Store"/>).
/// Development: --saves=DIR uses another folder.</summary>
public static class Saves
{
    static readonly string Dir = Main.Arg("saves") ?? "user://saves";
    public const string Auto = "AutoSave";     // 0x4da518

    public static string[] List() => DirAccess.DirExistsAbsolute(Dir)
        ? [.. DirAccess.GetFilesAt(Dir).Where(f => f.EndsWith(".cfg")).Select(f => f[..^4]).Order(StringComparer.OrdinalIgnoreCase)] : [];

    public static Error Save(string name)
    {
        var (s, c) = (Screens.State, new ConfigFile());
        c.SetValue("campaign", "side", s.Side); c.SetValue("campaign", "mission", s.Mission); c.SetValue("campaign", "credits", s.Credits);
        c.SetValue("campaign", "custom", s.Custom ?? "");
        for (int i = 0; i < 6; i++)
        {
            var f = s.Fleet[i];
            c.SetValue("fleet", $"{i}", (int[])[f.Ship, f.Name, f.Captain, .. f.Devices]);
        }
        foreach (var (i, captain) in s.Captains) c.SetValue("captains", $"{i}", Roster.Pack(captain));
        try
        {
            if (Screens.InMission) MissionView.Current?.Store(c);
            DirAccess.MakeDirRecursiveAbsolute(Dir);
            // the old file goes only when the new one is complete on the disk
            string file = ProjectSettings.GlobalizePath($"{Dir}/{name}.cfg");
            using (var f = System.IO.File.Create(file + ".tmp"))
            {
                f.Write(System.Text.Encoding.UTF8.GetBytes(c.EncodeToText()));
                f.Flush(true);
            }
            System.IO.File.Move(file + ".tmp", file, true);
            return Error.Ok;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            GD.PushError(e.ToString());
            return Error.FileCantWrite;
        }
    }

    /// <summary>The original's automatic save. Its two callers: the button of the victory window (0x435ad2) and losing the focus in full screen (0x433744).</summary>
    public static void AutoSave()
    {
        // pictures for the development must not replace the player's
        // a skirmish is only saved as a battle, its setup isn't
        if (Screens.State.Skirmish != null && !Screens.InMission) return;
        if (Main.Arg("shot") == null || Main.Arg("saves") != null) Save(Auto);
    }

    /// <summary>Loads a game and goes on with it: in the battle if it has one, else at the briefing. False: it can't be read.</summary>
    public static bool Resume(string name)
    {
        if (!Load(name)) return false;
        if (MissionView.HasLoaded) Screens.Launch(); else { Screens.Goto(ScreenId.Briefing); Sound.StopMusic(); }     // loading ends the music, nothing starts it again
        return true;
    }

    public static bool Load(string name)
    {
        var c = new ConfigFile();
        string text;
        try { text = System.IO.File.ReadAllText(ProjectSettings.GlobalizePath($"{Dir}/{name}.cfg")); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return false; }
        // Godot would create whatever object, with whatever script, a file names
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"\b(Object|\w*Resource)\s*\(") || c.Parse(text) != Error.Ok) return false;
        var s = new CampaignState { Side = (int)c.GetValue("campaign", "side", 0), Mission = (int)c.GetValue("campaign", "mission", 0), Credits = (int)c.GetValue("campaign", "credits", 0) };
        if ((string)c.GetValue("campaign", "custom", "") is { Length: > 0 } custom) s.Custom = custom;
        var r = Screens.Roster;
        if (s.Side is not (0 or 1) || s.Mission < 0 || s.Mission >= Screens.Strings.Campaigns[s.Side].Length || s.Credits < 0) return false;
        for (int i = 0; i < 6; i++)
        {
            var v = (int[])c.GetValue("fleet", $"{i}", System.Array.Empty<int>());
            if (v.Length < 3) continue;
            if (v[0] < -1 || v[0] >= r.Ships.Count || v[2] < -1 || v[2] >= r.Captains.Count || v.Skip(3).Any(d => d < 0 || d >= r.Devices.Count)) return false;
            s.Fleet[i] = new FleetSlot { Ship = v[0], Name = v[1], Captain = v[2], Devices = [.. v.Skip(3)] };
        }
        foreach (string key in c.HasSection("captains") ? c.GetSectionKeys("captains") : [])
        {
            if (!int.TryParse(key, out int i) || r.Unpack(i, (float[]?)c.GetValue("captains", key)) is not { } captain) return false;
            s.Captains[i] = captain;
        }
        if (!MissionView.ReadSave(c)) return false;
        s.Skirmish = MissionView.LoadedSkirmish;
        Screens.State = s;
        return true;
    }
}

public sealed partial class LoadDialog : ListDialog
{
    readonly string[] _names = Saves.List();
    readonly Widget _ok;
    readonly bool _back;
    protected override int Count => _names.Length;

    public LoadDialog(bool back = false) : base(600, 450, S[1133])
    {
        _back = back;
        List(142, 62, 4, 9, 6, 13, 458);
        Button(0x485, 80, 388, 0x15, S[1123], Cancel);
        _ok = Button(0x483, 340, 388, 0x15, S[1129], Start);
        _ok.Disabled = true;
    }

    protected override void Cancel() { if (_back) Switch(new EscapeDialog()); else Close(); }
    protected override void Choose(int row) { if (row == Selected) { Start(); return; } Selected = row; _ok.Disabled = false; }

    void Start()
    {
        if (!Saves.Resume(_names[Selected])) Screens.Open(new MessageDialog($"{_names[Selected]} can't be read."));
    }

    protected override void DrawRow(int row, int x, int y, int width) => Text(6, _names[row], x + 36, y + 3, 0xfafafa);
}

public sealed partial class SaveDialog : ListDialog
{
    readonly string[] _names = Saves.List();
    readonly Widget _ok;
    string _name = Screens.State.Skirmish != null ? "Skirmish" : $"{(Screens.State.Side == 1 ? "Dom" : "Fed")}{Screens.State.Mission + 1:00}";
    protected override int Count => _names.Length;

    public SaveDialog() : base(600, 500, S.WidgetText(0x487, 0, 0))
    {
        // the scroll bar really stands inside the rows here
        List(69, 62, 5, 9, 6, 14, 355);
        Button(0x490, 80, 436, 0x15, S[1123], Cancel);
        _ok = Button(0x48d, 340, 436, 0x15, S[1128], Store);
        // name field: table at 0x44ee81
        Add(new Widget { Id = 0x48e, X = X0 + 142, Y = Y0 + 388, Draw = w =>
        {
            Pic(0x2a, w.X, w.Y);
            Text(6, _name + (Ticks / 30 % 2 == 0 ? "_" : ""), w.X + 2, w.Y + 3, 0x808094);
        } });
    }

    protected override void Cancel() => Switch(new EscapeDialog());
    protected override void Choose(int row) { Selected = row; _name = _names[row]; _ok.Disabled = false; }

    public override void Key(InputEventKey e)
    {
        if (e.Keycode is Godot.Key.Enter or Godot.Key.KpEnter) { if (_name != "") Store(); }
        else if (e.Keycode == Godot.Key.Backspace) { if (_name != "") _name = _name[..^1]; }
        else if (e.Unicode is > 32 and < 127 && (char.IsAsciiLetterOrDigit((char)e.Unicode) || e.Unicode is '-' or '_') && _name.Length < 43) _name += (char)e.Unicode;
        else base.Key(e);
        _ok.Disabled = _name == "";
    }

    void Store()
    {
        if (_name != Saves.Auto && _names.Contains(_name, StringComparer.OrdinalIgnoreCase)) Screens.Open(new MessageDialog($"Overwrite {_name}?", Write));
        else Write();
    }

    void Write()
    {
        var err = Saves.Save(_name);
        if (err == Error.Ok) Close(); else Screens.Open(new MessageDialog($"Can't save: {err}"));
    }

    protected override void DrawRow(int row, int x, int y, int width) => Text(6, _names[row], x + 36, y + 3, 0xfafafa);
}
