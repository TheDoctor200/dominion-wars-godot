using System;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>Mission briefing (screen 12, 0x415550 / 0x415b10).</summary>
public sealed partial class BriefingPage : Page
{
    readonly Briefing _b = Screens.Briefing();
    readonly UiPic? _map, _emblem;
    readonly bool _custom = Screens.State.Custom != null;
    readonly Control _window;
    int _textLines, _line, _first;
    double _scroll;
    bool _auto = true;
    const int Rows = 196 / 14;

    public BriefingPage()
    {
        // custom missions go straight into the mission
        Tag(0x3ee, 7, 10, 5, S[_custom ? 1142 : 1121], 18, 13, () => { if (_custom) Screens.Launch(); else Screens.Goto(ScreenId.Fleet); });
        Tag(0x3ec, 9, 556, 2, S[855], 15, 16, Exit);
        Tag(0x3f1, 69, 168, 11, "", 0, 0, () => Scroll(-1));
        Tag(0x3f2, 69, 189, 8, "", 0, 0, () => Scroll(1));
        Tag(0x3ef, 69, 369, 11, "", 0, 0, () => _first = Math.Max(0, _first - 1));
        Tag(0x3f0, 69, 389, 8, "", 0, 0, () => _first = Math.Clamp(_first + 1, 0, Math.Max(0, _b.Objectives.Count - 3)));
        // own node because the text moves smoothly behind the edges of its window
        var window = new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        window.Draw += () => UiFont.Get(5).DrawBox(window, _b.Text, 0, -(int)_scroll, (int)window.Size.X, 196, Rgb(0xeda7ed), 14, 0, _line);
        AddChild(window);
        _window = window;
        _map = Load(_b.Map, _b.MapFile);
        _emblem = Load(_b.Emblem, _b.EmblemFile);

        void Tag(int id, int x, int y, int entry, string text, int tx, int ty, Action click) =>
            Add(new Widget { Id = id, X = x, Y = y, Pic = 0xb100 + entry, Text = text, Font = 6, Tx = tx, Ty = ty, Align = 0, Color = Colors.Black, Click = click });
    }

    // the text gets the width gained, mission text and objectives at once
    static readonly Band[] bands = [new(88, new Cut(640)), new(600, new Cut(358))];
    protected override Band[] Bands => bands;

    public override void Place()
    {
        base.Place();
        _window.Position = new Vector2(Moved(121, 110), 110);
        _window.Size = new Vector2(Moved(361, 110) - Moved(121, 110), 196);
        _textLines = UiFont.Get(5).Lines(_b.Text, (int)_window.Size.X);
        _line = Math.Clamp(_line, 0, Math.Max(0, _textLines - Rows));
    }

    public override void _Ready() { if (!_custom) Sound.PlayVoice(0x58b + 10 * Screens.State.Side + Screens.State.Mission); }

    static UiPic? Load(int entry, string? file)
    {
        if (file != null)
        {
            var img = new Image();
            string path = Main.Data.PathOf("rs/briefings/" + file);
            if (!System.IO.File.Exists(path) || img.LoadBmpFromBuffer(System.IO.File.ReadAllBytes(path)) != Error.Ok) return null;
            return new UiPic { Texture = ImageTexture.CreateFromImage(img), Rgba = [], X = 0, Y = 0, W = img.GetWidth(), H = img.GetHeight() };
        }
        return entry >= 0 && entry < Main.Data.Missions.Groups[3].Length ? UiArt.From(Main.Data.Missions, 3, entry) : null;
    }

    void Scroll(int by) { _auto = false; _line = Math.Clamp(_line + by, 0, Math.Max(0, _textLines - Rows)); _scroll = 0; }
    protected override void Wheel(int lines) => Scroll(lines);
    static void Exit() => Screens.Open(new EscapeDialog());
    public override void Key(InputEventKey e) { if (e.Keycode == Godot.Key.Escape) Exit(); }

    public override void _Process(double delta)
    {
        base._Process(delta);
        Sound.HoldVoices(Screens.DialogOpen);
        _window.QueueRedraw();
        // the text scrolls by itself, line by line: 6 pixels a second after 360 ticks
        if (!_auto || Ticks < 360 || _line >= _textLines - Rows) return;
        if ((_scroll += delta * 6) >= 14) { _scroll = 0; _line++; }
    }

    protected override void Paint()
    {
        Back(0xb101);
        Text(8, string.Format(_custom ? "Custom Mission {0}" : "Mission {0}", _custom ? _b.MissionNumber : Screens.State.Mission + 1), _custom ? 164 : 204, 10, 0xe58a4c);
        Text(8, _b.Title, 318, 10, 0xe58a4c);
        Text(8, S[1461], 655, 10, 0x996d50);
        if (_emblem is { } e) DrawTexture(e.Texture, new Vector2(Moved(e, 470, 128), 128 + e.Y));
        if (_map is { } m) DrawTexture(m.Texture, new Vector2(Moved(m, 528, 351), 351 + m.Y));
        for (int n = 0; n < 3 && _first + n < _b.Objectives.Count; n++) Objective(_first + n, 0x147 + n * 0x42);
    }

    void Objective(int i, int y)
    {
        var o = _b.Objectives[i];
        int k = (int)o.Kind;
        Spread(0xb111, 121, y);
        Pic(0xb112 + k, 461, y + 15);
        Text(8, S[0x4f9 + k], 137, y, k == 0 ? 0xffaf17u : k == 1 ? 0xb92350u : 0x8489c2);
        Box(5, o.Text, 133, y + 28, 315, 25, 0xffdfc9, 15);
        Text(5, (i + 1).ToString(), 483, y + 34, 0xffdfc9);
    }
}
