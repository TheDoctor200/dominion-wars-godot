using System;
using System.Collections.Generic;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>One button or other active area, the engine's 0x90-byte widget record.</summary>
public sealed class Widget
{
    public int Id, X, Y, W, H;
    /// <summary>First picture, 0 = none. Three: normal, hover, pressed/selected. Two (<see cref="Two"/>): normal, hover.</summary>
    public int Pic;
    public int Palette = -1;
    public bool Two, Hidden, Disabled, Selected, PixelHit;
    /// <summary>On a page with a <see cref="Page.Bands"/>: opened at the cuts it crosses, like the background. Else it moves as a whole.</summary>
    public bool Spread;
    /// <summary>Column and row that say how far it moves, by default its middle (<see cref="Spread"/>: only the row).</summary>
    public int? Column, Row;
    public string Text = "";
    public int Font = 7, Tx, Ty = 6, Align = 1;
    public Color Color = Page.Rgb(0x808094);
    /// <summary>1 or 2: text colour from the side's table for normal/hover/selected/disabled instead of <see cref="Color"/></summary>
    public int ColorSet;
    public Action? Click, RightClick;
    /// <summary>Called while the button is held and the mouse moves, with coordinates inside the widget.</summary>
    public Action<int, int>? Drag;
    /// <summary>Replaces the normal drawing.</summary>
    public Action<Widget>? Draw;
    public string Tip = "";
    public bool Hover, Pressed;
}

/// <summary>A screen or dialog in the original's 800x600 coordinates, centred in the canvas unless it <see cref="Fills"/> it: a list of widgets, everything repainted every frame.
/// With a <see cref="Bands"/> it is as wide as the canvas, but still written in the original's coordinates.</summary>
public partial class Page : Control
{
    protected readonly List<Widget> Widgets = [];
    Widget? _hot, _held;
    double _hotSince;
    protected double Time { get; private set; }
    /// <summary>The engine's clock (0xa36db0) runs at 60 ticks per second (0x494390).</summary>
    protected int Ticks => (int)(Time * 60);

    public static Strings S => Screens.Strings;
    public static Color Rgb(uint c) => Color.Color8((byte)(c >> 16), (byte)(c >> 8), (byte)c);

    public Page()
    {
        MouseExited += () => SetHot(null);
    }

    /// <summary>The page lays itself out over the whole width (<see cref="UiCanvas.Wide"/>); x starts at the window's left edge.</summary>
    protected virtual bool Fills => Bands.Length > 0;

    /// <summary>A place where a wide page opens: what is at column X or right of it moves by Weight parts of the width gained, and column X is repeated in the gap.</summary>
    protected readonly record struct Cut(int X, int Weight = 1);
    /// <summary>The cuts of the rows above Bottom, down from the band before.</summary>
    protected readonly record struct Band(int Bottom, params Cut[] Cuts);
    /// <summary>Bands from top to bottom. Pictures, texts and widgets move with the background; without bands nothing moves.</summary>
    protected virtual Band[] Bands => [];

    Band[] _layout = [];
    /// <summary>Set: everything drawn moves by this much, whatever its place.</summary>
    protected int? Fix;
    int? _row;

    /// <summary>Width gained over the original's 800.</summary>
    protected int Extra => (int)Size.X - 800;

    /// <summary>How far the layout moves something at this place of the original's page.</summary>
    protected int Shift(int x, int y)
    {
        if (_layout.Length == 0) return 0;
        int all = 0, passed = 0;
        foreach (var c in BandAt(y).Cuts) { all += c.Weight; if (x >= c.X) passed += c.Weight; }
        return Extra * passed / all;
    }
    Band BandAt(int y) { foreach (var b in _layout) if (y < b.Bottom) return b; return _layout[^1]; }

    int ShiftOf(Widget w) => Shift(w.Column ?? w.X + w.W / 2, w.Row ?? w.Y + w.H / 2);

    /// <summary>Where a widget is on the wide page.</summary>
    protected Rect2 Area(Widget w)
    {
        if (!w.Spread) return new Rect2(w.X + ShiftOf(w), w.Y, w.W, w.H);
        int y = w.Row ?? w.Y + w.H / 2, left = w.X + Shift(w.X, y);
        return new Rect2(left, w.Y, w.X + w.W + Shift(w.X + w.W - 1, y) - left, w.H);
    }

    /// <summary>A place of the original's page on this one: with the widget there, else with the background.</summary>
    public Vector2 FromOriginal(Vector2 p)
    {
        var w = Widgets.FindLast(w => !w.Hidden && !w.Spread && new Rect2(w.X, w.Y, w.W, w.H).HasPoint(p));
        return p + new Vector2(w != null ? ShiftOf(w) : Shift((int)p.X, (int)p.Y), 0);
    }

    /// <summary>Called when the page is shown and whenever the window changes its shape.</summary>
    public virtual void Place()
    {
        Position = new Vector2(Fills ? 0 : (UiCanvas.Wide - 800) / 2, 0);
        Size = new Vector2(Fills ? UiCanvas.Wide : 800, 600);
        _layout = Bands;
    }

    protected Widget Add(Widget w)
    {
        if (w.W == 0 && w.Pic != 0) { var p = UiArt.Get(w.Pic, w.Palette); w.W = p.W; w.H = p.H; }
        Widgets.Add(w);
        return w;
    }

    protected Widget Button(int id, int x, int y, int pic, string text, Action click) =>
        Add(new Widget { Id = id, X = x, Y = y, Pic = pic, Text = text, Click = click });

    /// <summary>The background, below the widgets.</summary>
    protected virtual void Paint() { }
    protected virtual void PaintOver() { }
    /// <summary>A key in a line of text. False: it is no part of it.</summary>
    protected static bool Edit(ref string text, InputEventKey e, int max)
    {
        if (e.Keycode == Godot.Key.Backspace) { if (text != "") text = text[..^1]; return true; }
        if (e.Unicode is < 32 or > 255 || Net.Lan.Clean($".{(char)e.Unicode}.", 3).Length < 3) return false;
        if (text.Length < max) text += (char)e.Unicode;
        return true;
    }

    /// <summary>Key press; the topmost page gets it.</summary>
    public virtual void Key(InputEventKey e) { }

    public override void _Process(double delta) { Time += delta; QueueRedraw(); }

    public override void _Draw()
    {
        Paint();
        foreach (var w in Widgets)
        {
            if (w.Hidden) continue;
            (Fix, _row) = (w.Spread ? null : ShiftOf(w), w.Row);
            if (w.Draw != null) w.Draw(w); else DrawWidget(w);
        }
        (Fix, _row) = (null, null);
        PaintOver();
        if (_hot is { Disabled: false } t && t.Tip.Trim() != "" && Time - _hotSince > 1) Tip(t);
    }

    /// <summary>Tooltip after 60 ticks (0x421e80, 0x422030).</summary>
    void Tip(Widget w)
    {
        var f = UiFont.Get(1);
        int width = f.Width(w.Tip) + 6, height = f.LineHeight + 6;
        int x = Math.Clamp((int)Area(w).Position.X, 0, (int)Size.X - width), y = Math.Clamp(w.Y - height, 0, 600 - height);
        DrawRect(new Rect2(x, y, width, height), Rgb(0x0000ff));
        DrawRect(new Rect2(x + 1, y + 1, width - 2, height - 2), Colors.Black);
        f.Draw(this, w.Tip, x + 3, y + 3, Rgb(0xfafafa));    // the exe's entry 0x6a (0x422030) is a dark green in captures: white on purpose, to be readable
    }

    static readonly uint[,,] Themes =    // side, set, state
    {
        { { 0x53a4cf, 0x81e1fc, 0x002336, 0x202020 }, { 0x8beb64, 0x002336, 0x002336, 0x202020 } },
        { { 0x21995d, 0x2af5a7, 0x001c10, 0x202020 }, { 0x001c10, 0x34ffb1, 0x001c10, 0x202020 } },
    };

    protected void DrawWidget(Widget w)
    {
        bool down = w.Selected || w.Pressed && w.Hover, hover = w.Hover && !w.Disabled;
        int pic = w.Pic + (w.Disabled ? 0 : w.Two ? hover || down ? 1 : 0 : down ? 2 : hover ? 1 : 0);
        if (w.Spread) Spread(pic, w.X, w.Y, w.Palette); else if (w.Pic != 0) Pic(pic, w.X, w.Y, w.Palette);
        if (w.Text == "") return;
        var c = w.ColorSet > 0 ? Rgb(Themes[UiArt.Dominion ? 1 : 0, w.ColorSet - 1, w.Disabled ? 3 : down ? 2 : hover ? 1 : 0])
            : w.Disabled ? Rgb(0x504040) : w.Selected ? Rgb(0xfafafa) : w.Color;
        var f = UiFont.Get(w.Font);
        var (x, right) = (Moved(w.X + w.Tx, w.Y), Moved(w.X + w.W - w.Tx, w.Y));
        f.DrawBox(this, w.Text, x, w.Y + w.Ty, right - x, w.H - 2 * w.Ty, c, 0, w.Align);
    }

    protected UiPic Pic(int id, int x, int y, int palette = -1, Color? tint = null)
    {
        var p = UiArt.Get(id, palette);
        DrawTexture(p.Texture, new Vector2(Moved(p, x, y), y + p.Y), tint);
        return p;
    }

    protected int Moved(int x, int y) => x + (Fix ?? Shift(x, _row ?? y));
    /// <summary>A picture moves with its middle.</summary>
    protected int Moved(UiPic p, int x, int y) => x + p.X + (Fix ?? Shift(x + p.X + p.W / 2, _row ?? y + p.Y + p.H / 2));

    /// <summary>Full-screen picture; the engine draws these without transparency.</summary>
    protected void Back(int id) { DrawRect(new Rect2(Vector2.Zero, Size), Colors.Black); Spread(id, 0, 0); }

    /// <summary>A picture that belongs to the page's frame: opened at the cuts it crosses, the column there fills the gap.</summary>
    protected void Spread(int id, int x, int y, int palette = -1, Rect2I? part = null)
    {
        if (Extra == 0 && part == null) { Pic(id, x, y, palette); return; }
        var p = UiArt.Get(id, palette);
        var of = part ?? new Rect2I(0, 0, p.W, p.H);
        (x, y) = (x + p.X, y + p.Y);
        for (int from = of.Position.Y; from < of.End.Y;)
        {
            int row = _row ?? y + from, to = of.End.Y, left = of.Position.X;
            Cut[] cuts = [];
            if (_layout.Length > 0)
            {
                var band = BandAt(row);
                cuts = band.Cuts;
                if (_row == null && band.Bottom > row) to = Math.Min(to, band.Bottom - y);
            }
            foreach (var c in cuts)
            {
                int at = c.X - x;
                if (at <= left || at >= of.End.X) continue;
                Piece(left, at);
                int gap = c.X + Shift(c.X - 1, row);
                DrawTextureRectRegion(p.Texture, new Rect2(gap, y + from, c.X + Shift(c.X, row) - gap, to - from), new Rect2(at, from, 1, to - from));
                left = at;
            }
            Piece(left, of.End.X);
            from = to;

            void Piece(int a, int b) => DrawTextureRectRegion(p.Texture, new Rect2(x + a + Shift(x + a, row), y + from, b - a, to - from), new Rect2(a, from, b - a, to - from));
        }
    }

    /// <summary>Fills the page with a part of a picture that shows nothing but stars.</summary>
    protected void Sky(int id, Rect2 stars)
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Colors.Black);
        for (float y = 0; y < 600; y += stars.Size.Y) for (float x = 0; x < Size.X; x += stars.Size.X)
            DrawTextureRectRegion(UiArt.Get(id).Texture, new Rect2(x, y, stars.Size), stars);
    }

    /// <summary>A picture over the whole page, enlarged evenly; what is too high is cut off.</summary>
    /// <param name="keep">0: its upper part stays, 1: the lower one</param>
    protected void Cover(int id, float keep)
    {
        float h = 600 * 800 / Size.X;
        DrawRect(new Rect2(Vector2.Zero, Size), Colors.Black);
        DrawTextureRectRegion(UiArt.Get(id).Texture, new Rect2(Vector2.Zero, Size), new Rect2(0, (600 - h) * keep, 800, h));
    }

    /// <summary>A cut-out of a picture, drawn where it would be in the whole picture.</summary>
    protected void PicPart(int id, int x, int y, Rect2 part)
    {
        var p = UiArt.Get(id);
        part = part.Intersection(new Rect2(0, 0, p.W, p.H));
        if (part.HasArea()) DrawTextureRectRegion(p.Texture, new Rect2(Moved(p, x, y) - p.X + part.Position.X, y + part.Position.Y, part.Size), part);
    }

    protected void Text(int font, string text, int x, int y, uint color, int align = 0) => UiFont.Get(font).Draw(this, text, Moved(x, y), y, Rgb(color), align);
    protected int Box(int font, string text, int x, int y, int w, int h, uint color, int line = 0, int align = 0, int skip = 0) =>
        UiFont.Get(font).DrawBox(this, text, Moved(x, y), y, Moved(x + w, y) - Moved(x, y), h, Rgb(color), line, align, skip);

    protected Widget? At(Vector2 p)
    {
        for (int i = Widgets.Count - 1; i >= 0; i--)
        {
            var w = Widgets[i];
            if (w.Hidden || w.Click == null && w.RightClick == null && w.Drag == null && w.Tip == "" || !Area(w).HasPoint(p)) continue;
            if (w.PixelHit && w.Pic != 0 && !UiArt.Get(w.Pic, w.Palette).Opaque((int)p.X - (int)Area(w).Position.X, (int)p.Y - w.Y)) continue;
            return w;
        }
        return null;
    }

    protected Widget? Hot => _hot;

    void SetHot(Widget? w)
    {
        if (w == _hot) return;
        if (_hot != null) _hot.Hover = false;
        _hot = w;
        _hotSince = Time;
        if (w != null) w.Hover = true;
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseMotion m)
        {
            SetHot(At(m.Position));
            if (_held is { Disabled: false }) _held.Drag?.Invoke((int)m.Position.X - (int)Area(_held).Position.X, (int)m.Position.Y - _held.Y);
        }
        else if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
        {
            SetHot(At(b.Position));
            if (b.Pressed)
            {
                _held = _hot;
                if (_held is not { Disabled: false }) return;
                _held.Pressed = true;
                _held.Drag?.Invoke((int)b.Position.X - (int)Area(_held).Position.X, (int)b.Position.Y - _held.Y);
            }
            else if (_held is { } h)
            {
                _held = null;
                h.Pressed = false;
                if (h == _hot && !h.Disabled && h.Click != null) 
                {
                    // the only ones that make a sound: main menu 0x46af70, "Launch" 0x46cc40, campaign map 0x4729b0
                    if (h.Id is >= 0x3f3 and <= 0x3f8 or 0x417) Screens.Sound(0x1517); else if (h.Id is >= 0x440 and <= 0x446) Screens.Sound(0x1518);
                    h.Click();
                }
            }
        }
        else if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } r) { if (At(r.Position) is { Disabled: false } w) w.RightClick?.Invoke(); }
        else if (e is InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown, Pressed: true } s) Wheel(s.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
    }

    protected virtual void Wheel(int lines) { }
}
