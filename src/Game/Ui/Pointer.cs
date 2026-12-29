using System.Collections.Generic;
using Godot;

namespace DW.Game.Ui;

/// <summary>The engine's cursors, numbered as in 0x43ad30. No...: the same picture smaller, over the panel while a target is picked.</summary>
public enum CursorKind
{
    Arrow = 0, Move = 1, Attack = 2, Own = 3, PickScan = 0xc, Scan = 0xd, NoScan = 0xe, Beam = 0x10, PickBeam = 0x12, NoBeam = 0x13,
    PickGuard = 0x14, Guard = 0x15, NoGuard = 0x16, Dock = 0x18,
}

/// <summary>The mouse: where it is and how it looks. It is the system's own pointer, so it never lags behind the picture.
/// While a test takes pictures the real mouse is left alone and the cursor is drawn into the picture instead.</summary>
public partial class Pointer : TextureRect
{
    /// <summary>Last position in the window. From the events, so that it is right for the invented clicks of a test too.</summary>
    public static Vector2 At { get; private set; }

    CursorKind _kind;
    double _ticks;
    float _scale;
    Texture2D? _shown;
    Vector2 _hot;
    readonly Dictionary<UiPic, Texture2D> _scaled = [];

    /// <summary>Pictures, hot spot and ticks per picture (0x43ad30; lists from 0x4dc5c0). Picture and hot spot do not always fit on the Dominion's side; they are the original's.</summary>
    static (int[] Pictures, int X, int Y, int Ticks) Look(CursorKind kind) => kind switch
    {
        CursorKind.Move => UiArt.Dominion ? ([0xaf89], 3, 4, 4) : ([0xaf89], 0, 11, 4),
        CursorKind.Attack => ([0xaf8b], 0, 11, 4),
        CursorKind.Own => ([0xaf8a], 0, 11, 4),
        CursorKind.PickScan => ([0xaf94, 0xaf95, 0xaf96, 0xaf97], 0, 0, 8),
        CursorKind.Scan => ([0xaf94, 0xaf95, 0xaf96, 0xaf97, 0xaf96, 0xaf95], 0, 0, 4),
        CursorKind.NoScan => ([0xaf98, 0xaf99, 0xaf9a, 0xaf9b], 0, 0, 6),
        CursorKind.Beam => ([0xafa0, 0xafa1, 0xafa2], 0, 0, 6),
        CursorKind.PickBeam => ([0xafa0], 0, 0, 6),
        CursorKind.NoBeam => ([0xafa3, 0xafa4, 0xafa5], 0, 0, 6),
        CursorKind.PickGuard => ([0xafa7], 0, 0, 4),
        CursorKind.Guard => ([0xafa6, 0xafa7, 0xafa8, 0xafa9, 0xafaa, 0xafab, 0xafac], 0, 0, 4),
        CursorKind.NoGuard => ([0xafad, 0xafae], 0, 0, 4),
        CursorKind.Dock => ([0xaf9c, 0xaf9d], 11, 11, 4),
        _ => ([0xaf87], 0, 0, 4),
    };

    public override void _Ready() => (MouseFilter, Visible) = (MouseFilterEnum.Ignore, false);

    // a captured mouse reports the middle of the window; it comes back to where it was
    public override void _Input(InputEvent e) { if (e is InputEventMouse m && Input.MouseMode != Input.MouseModeEnum.Captured) At = m.Position; }

    public override void _Process(double delta)
    {
        var kind = Screens.DialogOpen || MissionView.Current is not { } mission ? CursorKind.Arrow : mission.CursorAt(At);
        _ticks = kind == _kind ? _ticks + delta * 60 : 0;
        _kind = kind;
        var look = Look(kind);
        // 0x43b162: the next picture comes when the clock is past the time, so one tick later
        var pic = UiArt.Get(look.Pictures[(int)_ticks / (look.Ticks + 1) % look.Pictures.Length]);
        var window = (Vector2)GetWindow().Size;      // real pixels, unlike the coordinates of the events
        float scale = Mathf.Min(Mathf.Min(window.X / 800, window.Y / 600), 7.5f);       // the system's limit is 256 pixels
        if (scale != _scale) { _scaled.Clear(); _scale = scale; }
        if (!_scaled.TryGetValue(pic, out var texture)) texture = _scaled[pic] = Scaled(pic, scale);
        var hot = (new Vector2(look.X, look.Y) * scale).Floor();
        if (Main.Test)
        {
            Visible = At != Vector2.Zero;       // a test without a mouse
            Scale = GetViewportRect().Size / window;
            (Texture, Position) = (texture, At - hot * Scale);
        }
        else if (texture != _shown || hot != _hot) Input.SetCustomMouseCursor(texture, Input.CursorShape.Arrow, hot);
        (_shown, _hot) = (texture, hot);
    }

    /// <summary>First by a whole number, so that the pixels stay square, then smoothly to the size.</summary>
    static ImageTexture Scaled(UiPic p, float scale)
    {
        var img = Image.CreateFromData(p.W, p.H, false, Image.Format.Rgba8, p.Rgba);
        int whole = Mathf.CeilToInt(scale);
        img.Resize(p.W * whole, p.H * whole, Image.Interpolation.Nearest);
        img.FixAlphaEdges();
        img.Resize(Mathf.Max(1, Mathf.RoundToInt(p.W * scale)), Mathf.Max(1, Mathf.RoundToInt(p.H * scale)), Image.Interpolation.Bilinear);
        return ImageTexture.CreateFromImage(img);
    }
}
