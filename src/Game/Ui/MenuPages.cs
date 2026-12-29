using System;
using System.Collections.Generic;
using System.Globalization;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>The two still pictures after the intro movies (screens 5 and 6).</summary>
public sealed partial class LogoPage(ScreenId screen) : Page
{
    // the publishers' signs spread; the title stays in the middle
    static readonly Band[] bands = [new(600, new(250), new(600))];
    protected override Band[] Bands => bands;

    protected override void Paint()
    {
        bool first = screen == ScreenId.Logo1;
        if (first || Extra == 0) Back(first ? 0x101 : 0x103);
        else
        {
            Sky(0x103, new Rect2(620, 0, 180, 400));
            Pic(0x103, 0, 0);
        }
        if (Time > (first ? 6 : 8)) Next();
    }
    void Next() => Screens.Goto(screen == ScreenId.Logo1 ? ScreenId.Logo2 : ScreenId.MainMenu);
    public override void Key(InputEventKey e) => Next();
    public override void _GuiInput(InputEvent e) { if (e is InputEventMouseButton { Pressed: true }) Next(); }
}

public sealed partial class MainMenuPage : Page
{
    // frame counts of 0x46b440: hover plays 25 pictures and repeats from LoopStart, a click plays 9 more, then acts
    const int HoverFrames = 25, SelectFrames = 9, TicksPerFrame = 5;
    Widget? _chosen;
    int _start;
    Widget? _last;

    public MainMenuPage()
    {
        Item(0x3f3, 50, 2, 12, () => Screens.Goto(ScreenId.Map));
        Item(0x3f4, 115, 107, 12, () => Screens.Open(new LoadDialog()));
        Item(0x3f7, 185, 37, 11, () => Screens.Open(LanGamesPage.AskName()));
        Item(0x3f6, 255, 142, 12, () => Screens.Open(new OptionsDialog()));
        Item(0x3f8, 325, 72, 12, () => Screens.Goto(ScreenId.Credits));
        Item(0x3f5, 395, 177, 12, () => Screens.Goto(ScreenId.Quit));
    }

    Widget Item(int id, int y, int entry, int loop, Action act)
    {
        var w = Add(new Widget { Id = id, X = 320, Y = y, Pic = 0x200 + entry });
        w.Click = () => { if (_chosen == null) { _chosen = w; _start = Ticks; } };
        w.Draw = _ =>
        {
            int frame = 0;
            if (_chosen == w)
            {
                int k = (Ticks - _start) / TicksPerFrame;
                if (k >= SelectFrames) { _chosen = null; act(); return; }
                frame = 1 + HoverFrames + k;
            }
            else if (_chosen == null && w.Hover && !w.Disabled)
            {
                int k = (Ticks - _start) / TicksPerFrame;
                frame = 1 + (k < HoverFrames ? k : loop + (k - loop) % (HoverFrames - loop));
            }
            Pic(w.Pic + frame, w.X, w.Y);
        };
        return w;
    }

    // logo at the left, entries in the middle
    static readonly Band[] bands = [new(600, new(200), new(700))];
    protected override Band[] Bands => bands;

    protected override void Paint()
    {
        if (Hot != _last) { _last = Hot; if (_chosen == null) _start = Ticks; }
        if (Extra == 0) Back(0x201);
        else
        {
            const int galaxy = 440;      // the row where it begins
            float scale = Size.X / 800;
            Sky(0x201, new Rect2(150, 0, 650, galaxy));
            PicPart(0x201, -Shift(400, 0), 0, new Rect2(0, 0, 150, 130));
            DrawTextureRectRegion(UiArt.Get(0x201).Texture, new Rect2(0, 600 - (600 - galaxy) * scale, Size.X, (600 - galaxy) * scale), new Rect2(0, galaxy, 800, 600 - galaxy));
        }
        Text(4, "Godot port", 700, 580, 0x2af5a7);     // the original shows its version here
    }

    public override void Key(InputEventKey e) { if (e.Keycode == Godot.Key.Escape) Screens.Open(new MessageDialog(S[1131] + "?", () => Screens.Goto(ScreenId.Quit))); }
}

/// <summary>New game: the galaxy map with the campaigns (screen 10, 0x4724f0).</summary>
public sealed partial class MapPage : Page
{
    readonly Widget _fed, _dom;
    ImageTexture? _wide;

    // the map in the middle with everything on it
    static readonly Band[] bands = [new(600, new(0), new(800))];
    protected override Band[] Bands => bands;

    public override void Place() { base.Place(); _wide = Extra == 0 ? null : Widen((int)Size.X); }

    /// <summary>Rows of the picture with labels, signs or a bright star near its sides: top and height, in the order they are painted over.</summary>
    static readonly (int, int)[] marks = [(174, 10), (284, 10), (363, 10), (403, 10), (493, 10), (572, 10), (237, 27), (312, 32), (50, 48), (422, 46), (385, 40)];

    /// <summary>The galaxy goes on beside the map and ends in space: next to the edge the mirror image without the labels, over it
    /// the upper part of the picture turned by 90 degrees, so that the mirror doesn't show, then stars.</summary>
    static ImageTexture Widen(int width)
    {
        const int arms = 140, mirror = 80, overlap = 30;
        var (map, stars) = (UiArt.Get(0x801).Rgba, UiArt.Get(0x302).Rgba);
        var clean = (byte[])map.Clone();
        foreach (var (top, height) in marks) for (int k = 0; k < height; k++) for (int x = 0; x < 800; x++) for (int c = 0; c < 3; c++)
        {
            // from the rows above and below, mirrored; nothing changes at the very edge, where the mirror image begins
            float down = (k + 0.5f) / height, much = Math.Min(1, Math.Min(x, 799 - x) / 6f);
            float v = Mathf.Lerp(clean[At(x, top - 1 - k, c)], clean[At(x, Math.Min(599, top + 2 * height - 1 - k), c)], down);
            clean[At(x, top + k, c)] = (byte)Mathf.Lerp(map[At(x, top + k, c)], v, much);
        }
        int side = (width - 800) / 2;
        var rgb = new byte[width * 600 * 3];
        for (int y = 0; y < 600; y++) for (int x = 0; x < width; x++)
        {
            bool left = x < width / 2;
            int d = left ? side - x : x - side - 799;      // distance from the map, 0 or less on it
            float arm = d >= arms ? 0 : Math.Clamp(1 + (float)d / overlap, 0, 1), space = Math.Clamp((d - arms + 60) / 60f, 0, 1);
            for (int c = 0; c < 3; c++)
            {
                float v = d <= 0 ? map[At(x - side, y, c)] : space * stars[At(x % 800, y, c)];
                if (d is > 0 and < mirror) v += (1 - (float)d / mirror) * clean[At(left ? d - 1 : 800 - d, y, c)];
                if (arm > 0) v += arm * map[At(left ? 200 + y : 650 - y, arms - 1 - d, c)];
                rgb[(y * width + x) * 3 + c] = (byte)Math.Min(255, v);
            }
        }
        return ImageTexture.CreateFromImage(Image.CreateFromData(width, 600, false, Image.Format.Rgb8, rgb));

        static int At(int x, int y, int c) => (y * 800 + x) * 4 + c;
    }

    public MapPage()
    {
        _fed = Label(0x441, 128, 48, 0x802, () => Screens.NewCampaign(0));
        _dom = Label(0x440, 128, 94, 0x802, () => Screens.NewCampaign(1));
        Label(0x442, 510, 140, 0x15, () => Screens.Open(new CustomMissionDialog()));
        Label(0x443, 310, 140, 0x15, () => { Screens.State = SkirmishPage.New(); Sound.StopMusic(); Screens.Goto(ScreenId.Skirmish); });
        Label(0x445, 110, 140, 0x15, () => Screens.Open(new TutorialDialog()));
        Button(0x446, 40, 558, 0x12, S[1123], () => Screens.Goto(ScreenId.MainMenu));

        Widget Label(int id, int x, int y, int pic, Action click) => Button(id, x, y, pic, S.WidgetText(id, x, y), click);
    }

    protected override void Paint()
    {
        if (_wide != null) DrawTexture(_wide, Vector2.Zero); else Back(0x801);
        Pic(0x806, 85, 178); Pic(0x805, 112, 448); Pic(0x808, 156, 517); Pic(0x807, 673, 433);
        int f = _fed.Hover ? 1 : 0, d = _dom.Hover ? 1 : 0;
        Pic(0x809 + f, 195, 523); Pic(0x80d + f, 516, 439);
        Pic(0x80f + d, 132, 187); Pic(0x80b + d, 153, 456);
    }

    public override void Key(InputEventKey e) { if (e.Keycode == Godot.Key.Escape) Screens.Goto(ScreenId.MainMenu); }
}

/// <summary>Credits (screen 15, 0x474a50): changing pictures and the scrolling text of ds9blt 3/6.</summary>
public sealed partial class CreditsPage : Page
{
    readonly record struct Line(string Text, int Font, Color Color, int Y);
    readonly List<Line> _lines = [];
    readonly int _height;
    // which part of each picture stays when it is enlarged: 0 the upper, 1 the lower
    static readonly float[] keep = [0.3f, 0, 0.5f, 1, 1, 0];

    protected override bool Fills => true;

    public CreditsPage()
    {
        int font = 7, advance = 20, y = 0;
        var color = Colors.White;
        foreach (string line in Strings.Decode(Main.Data.Art.Read(3, 6)).TrimEnd('\0').Replace("\r", "").Split('\n'))
        {
            if (line.StartsWith("[FONTCOLOR]"))
            {
                var c = line[11..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                color = Color.Color8(byte.Parse(c[0], CultureInfo.InvariantCulture), byte.Parse(c[1], CultureInfo.InvariantCulture), byte.Parse(c[2], CultureInfo.InvariantCulture));
            }
            else if (line.StartsWith("[FONT]"))
            {
                int size = int.Parse(line[6..].Trim(), CultureInfo.InvariantCulture);
                font = size < 11 ? 4 : size < 13 ? 5 : size < 15 ? 6 : size < 19 ? 7 : size < 31 ? 8 : 9;
                advance = size + 2;
            }
            else { if (line != "") _lines.Add(new(line, font, color, y)); y += advance; }
        }
        _height = y;
    }

    protected override void Paint()
    {
        int picture = Ticks / 540 % 6;
        Cover(0x300 + picture, keep[picture]);
        int top = 599 - Ticks;     // one pixel per tick (0x474d3c, speed 1.0 at 0x75f058)
        foreach (var l in _lines)
            if (top + l.Y is > -90 and < 600) UiFont.Get(l.Font).Draw(this, l.Text, (int)Size.X / 2, top + l.Y, l.Color, 1);
        if (top + _height < 0) Screens.Goto(ScreenId.MainMenu);
    }

    public override void Key(InputEventKey e) => Screens.Goto(ScreenId.MainMenu);
    public override void _GuiInput(InputEvent e) { if (e is InputEventMouseButton { Pressed: true }) Screens.Goto(ScreenId.MainMenu); }
}
