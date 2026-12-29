using System;
using System.Linq;
using System.Numerics;
using Godot;

namespace DW.Game;

/// <summary>The graphics options: values, file (section "graphics" of <see cref="Main.ConfigPath"/>) and the one place that applies them.
/// Viewports and environments with a 3D picture register with <see cref="Adopt"/>.</summary>
public static class Graphics
{
    /// <param name="Width">0, like Height: the screen's own resolution</param>
    /// <param name="Msaa">samples, 0 = off</param>
    /// <param name="Filter">anisotropic samples, 0 = off</param>
    /// <param name="Limit">frames per second, 0 = none</param>
    /// <param name="Brightness">0..1 as the slider shows it, 0.5 = unchanged</param>
    public record struct Options(bool Window, int Width, int Height, int Msaa, int Filter, bool VSync, int Limit, float Brightness, bool Glow);

    public static readonly int[] MsaaLevels = [0, 2, 4, 8], FilterLevels = [0, 4, 8, 16], Limits = [0, 60, 120, 144, 240];
    public static Options Now = new(false, 0, 0, 4, 4, true, 0, 0.5f, false);

    const string Section = "graphics", Group = "graphics";
    static (bool, int, int)? _placed;
    static ColorRect? _gamma;

    static Godot.Window Root => ((SceneTree)Engine.GetMainLoop()).Root;

    /// <summary>A test must not depend on the monitor: its window stands for the screen.</summary>
    static Vector2I Screen => Main.Test ? Root.Size : DisplayServer.ScreenGetSize(Root.CurrentScreen);

    static readonly (int, int)[] usual =
    [
        (5120, 2160), (3840, 2160), (3840, 1600), (3440, 1440), (2560, 1600), (2560, 1440), (2560, 1080), (1920, 1200), (1920, 1080), (1680, 1050),
        (1600, 1200), (1600, 900), (1440, 900), (1400, 1050), (1366, 768), (1280, 960), (1280, 800), (1280, 720), (1024, 768), (800, 600),
    ];

    /// <summary>What fits the screen; first its own resolution as 0, 0.</summary>
    public static (int Width, int Height)[] Sizes()
    {
        var s = Screen;
        return [(0, 0), .. usual.Where(u => u.Item1 <= s.X && u.Item2 <= s.Y && u != (s.X, s.Y))];
    }

    public static string SizeText => Now.Width == 0 ? $"{Screen.X} x {Screen.Y} (native)" : $"{Now.Width} x {Now.Height}";

    /// <summary>Whatever the file says, only values the dialog offers get through.</summary>
    public static void Load()
    {
        var c = new ConfigFile();
        if (c.Load(Main.ConfigPath) != Error.Ok) return;
        var d = Now;
        (int, int) size = ((int)Get("width", 0), (int)Get("height", 0));
        if (!Sizes().Contains(size)) size = (0, 0);
        float brightness = (float)Get("brightness", d.Brightness);
        Now = new((bool)Get("window", d.Window), size.Item1, size.Item2, Of("msaa", MsaaLevels, d.Msaa), Of("filter", FilterLevels, d.Filter),
            (bool)Get("vsync", d.VSync), Of("limit", Limits, d.Limit), brightness is >= 0 and <= 1 ? brightness : d.Brightness, (bool)Get("glow", d.Glow));

        Variant Get(string key, Variant or) => c.GetValue(Section, key, or);
        int Of(string key, int[] all, int or) => (int)Get(key, or) is var v && all.Contains(v) ? v : or;
    }

    public static void Save()
    {
        var c = new ConfigFile();
        c.Load(Main.ConfigPath);      // the other options and the installation path are in there too
        Set("window", Now.Window); Set("width", Now.Width); Set("height", Now.Height); Set("msaa", Now.Msaa); Set("filter", Now.Filter);
        Set("vsync", Now.VSync); Set("limit", Now.Limit); Set("brightness", Now.Brightness); Set("glow", Now.Glow);
        c.Save(Main.ConfigPath);
        void Set(string key, Variant value) => c.SetValue(Section, key, value);
    }

    public static void Apply()
    {
        var root = Root;
        // only when it changed: a window the player has moved stays there
        if (!Main.Test && _placed != (Now.Window, Now.Width, Now.Height)) Place(root);
        _placed = (Now.Window, Now.Width, Now.Height);
        // Godot leaves the monitor's mode alone, so in full screen the resolution is that of the 3D picture
        root.Scaling3DScale = Now.Window || Now.Height == 0 ? 1 : Math.Min(1, (float)Now.Height / Screen.Y);
        Show(root);
        foreach (var n in root.GetTree().GetNodesInGroup(Group)) Show(n);
        Space.ModelFactory.ShineEngines();

        var sync = Now.VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled;
        if (DisplayServer.WindowGetVsyncMode() != sync) DisplayServer.WindowSetVsyncMode(sync);
        Engine.MaxFps = Now.Limit;

        _gamma ??= NewGamma(root);
        _gamma.Visible = Now.Brightness != 0.5f;
        float gamma = Now.Brightness + 0.5f;      // 0x436150: 0.5 to 1.5; the curve above 1 is the original's too (0x436423)
        ((ShaderMaterial)_gamma.Material).SetShaderParameter("power", gamma > 1 ? (2.01f - gamma) * (2.01f - gamma) : 1 / gamma);
    }

    /// <summary>For nodes that come later than the options: a viewport or a WorldEnvironment.</summary>
    public static void Adopt(Node n) { n.AddToGroup(Group); Show(n); }

    static void Show(Node n)
    {
        if (n is Viewport v)
        {
            // both enumerations count in powers of two
            v.Msaa3D = (Viewport.Msaa)BitOperations.Log2((uint)Now.Msaa);
            v.AnisotropicFilteringLevel = (Viewport.AnisotropicFiltering)BitOperations.Log2((uint)Now.Filter);
        }
        else if (n is WorldEnvironment e) e.Environment.GlowEnabled = Now.Glow;
    }

    static void Place(Godot.Window w)
    {
        int screen = w.CurrentScreen;
        if (!Now.Window) { w.Mode = Godot.Window.ModeEnum.Fullscreen; return; }
        // a window as large as the screen would have its title bar outside
        if (Now.Width == 0) { w.Mode = Godot.Window.ModeEnum.Maximized; return; }
        w.Mode = Godot.Window.ModeEnum.Windowed;
        w.Size = new Vector2I(Now.Width, Now.Height);
        var area = DisplayServer.ScreenGetUsableRect(screen);
        var border = w.Position - w.GetPositionWithDecorations();
        w.Position = area.Position + border + ((area.Size - w.GetSizeWithDecorations()) / 2).Max(Vector2I.Zero);      // too high: the title bar stays in reach
    }

    // over everything, like the original's gamma ramp (0x436400); hidden in the neutral position
    static ColorRect NewGamma(Node root)
    {
        var r = new ColorRect
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Material = new ShaderMaterial
            {
                Shader = new Shader
                {
                    Code = """
                        shader_type canvas_item;
                        uniform sampler2D screen : hint_screen_texture, filter_nearest;
                        uniform float power = 1.0;
                        void fragment() { COLOR = vec4(pow(textureLod(screen, SCREEN_UV, 0.0).rgb, vec3(power)), 1.0); }
                        """,
                },
            },
        };
        var layer = new CanvasLayer { Layer = 100 };
        layer.AddChild(r);
        r.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.GetNode("Main").AddChild(layer);
        return r;
    }
}
