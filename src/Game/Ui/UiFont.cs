using System;
using System.Collections.Generic;
using System.Linq;
using DW.Formats;
using Godot;

namespace DW.Game.Ui;

/// <summary>Draws text with the game's bitmap fonts (ds9blt group 20, entries 0..9) the way 0x4a2650 does.</summary>
public sealed class UiFont
{
    static readonly UiFont?[] Loaded = new UiFont?[10];

    readonly GameFont _font;
    readonly ImageTexture _atlas;
    readonly Rect2[] _cells;

    public static UiFont Get(int n) => Loaded[n] ??= new UiFont(GameFont.Parse(Main.Data.Art.Read(20, n)));

    UiFont(GameFont f)
    {
        _font = f;
        _cells = new Rect2[f.Glyphs.Count];
        int w = f.Glyphs.Sum(g => g.Width + 1), h = f.Glyphs.Max(g => g.Height);
        var px = new byte[w * h * 4];
        bool mono = f.Pixels.AsSpan(f.Glyphs[0].Data).IndexOfAnyExceptInRange((byte)0, (byte)1) < 0;     // font 0 has no ramp
        int x = 0;
        for (int i = 0; i < _cells.Length; i++)
        {
            var g = f.Glyphs[i];
            _cells[i] = new Rect2(x, 0, g.Width, g.Height);
            for (int j = 0; j < g.Width * g.Height; j++)
            {
                int v = f.Pixels[g.Data + j], q = (j / g.Width * w + x + j % g.Width) * 4;
                // colour ramp of 0x41e430: pixel value v of 8 is v/9 of the colour, over black and opaque
                px[q] = px[q + 1] = px[q + 2] = (byte)(mono ? 255 : v * 255 / 9);
                px[q + 3] = (byte)(v == 0 ? 0 : 255);
            }
            x += g.Width + 1;
        }
        _atlas = ImageTexture.CreateFromImage(Image.CreateFromData(w, h, false, Image.Format.Rgba8, px));
    }

    public int Width(string text) => _font.Measure(Strings.Encode(text));
    /// <summary>As much of a text as fits.</summary>
    /// <param name="end">its end instead of its beginning</param>
    public string Cut(string text, int width, bool end = false)
    {
        while (text != "" && Width(text) > width) text = end ? text[1..] : text[..^1];
        return text;
    }
    public int LineHeight => _font.LineHeight;

    /// <param name="align">0: x is the left edge, 1: the middle, 2: the right edge</param>
    public void Draw(CanvasItem on, string text, int x, int y, Color color, int align = 0) => Draw(on, Strings.Encode(text), x, y, color, align);

    void Draw(CanvasItem on, byte[] text, int x, int y, Color color, int align)
    {
        if (align != 0) x -= align == 1 ? _font.Measure(text) >> 1 : _font.Measure(text);
        foreach (var (i, dx) in _font.Layout(text))
        {
            var g = _font.Glyphs[i];
            on.DrawTextureRectRegion(_atlas, new Rect2(x + dx + g.X, y + _font.YOffset + g.Y, g.Width, g.Height), _cells[i], color);
        }
    }

    public int Lines(string text, int width) => _font.Wrap(Strings.Encode(text), width).Count;

    /// <summary>Wrapped text in a rectangle, 0x41e7f0. Returns the number of lines.</summary>
    /// <param name="lineHeight">0: the font's own</param>
    public int DrawBox(CanvasItem on, string text, int x, int y, int w, int h, Color color, int lineHeight = 0, int align = 0, int skip = 0)
    {
        if (lineHeight == 0) lineHeight = LineHeight;
        int n = 0;
        foreach (var line in _font.Wrap(Strings.Encode(text), w).Skip(skip))
        {
            if (n > 0 && n * lineHeight > h) break;
            Draw(on, line, align == 0 ? x : align == 1 ? x + w / 2 : x + w, y + n++ * lineHeight, color, align);
        }
        return n;
    }
}
