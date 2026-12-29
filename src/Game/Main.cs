using System;
using System.Linq;
using System.Runtime.InteropServices;
using DW.Formats;
using Godot;

namespace DW.Game;

/// <summary>Entry point: finds the player's installation, then starts the game.
/// Command line (after --): --data=DIR, --settings=FILE (instead of the player's), --screen=NAME, --shot=FILE.png, --shot-after=SECONDS</summary>
public partial class Main : Node
{
    /// <summary>Installation path and options.</summary>
    public static readonly string ConfigPath = Arg("settings") ?? "user://settings.cfg";
    public static GameData Data { get; private set; } = null!;

    /// <summary>Pictures are taken while somebody works at the computer: the real mouse must be left alone.</summary>
    public static readonly bool Test = Arg("shot") != null;

    public static string? Arg(string name) =>
        OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith($"--{name}="))?[(name.Length + 3)..];

    public override void _Ready()
    {
        var cfg = new ConfigFile();
        cfg.Load(ConfigPath);
        Ui.UiOptions.Load();
        Graphics.Load();
        string dir = Arg("data") ?? (string)cfg.GetValue("game", "data", "");
        if (dir == "") AskForInstall(Suggest());
        else if (Open(dir)) Start();
        else AskForInstall(dir);
        Graphics.Apply();
        if (Arg("shot") is not { } file) return;
        (GetWindow().Unfocusable, GetWindow().MousePassthrough) = (true, true);     // see Test
        Shoot(file, [.. (Arg("shot-after") ?? "1").Split(',').Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture))]);
    }

    // 0x433620: without the focus the original stands still; pictures are taken without it
    public override void _Notification(int what)
    {
        if (!Test && what is (int)NotificationApplicationFocusOut or (int)NotificationApplicationFocusIn) Away(what == NotificationApplicationFocusOut);
    }

    public static void Away(bool on)
    {
        ((SceneTree)Engine.GetMainLoop()).Paused = on && LanPlay.Session == null;      // the others play on
        Sound.Away(on);
    }

    public override void _ShortcutInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false, AltPressed: true, Keycode: Key.Enter }) return;
        Graphics.Now.Window = !Graphics.Now.Window;
        Graphics.Apply();
        GetViewport().SetInputAsHandled();
    }

    /// <summary>First start: an installation near this program or in the top two levels of a drive. The player still has to confirm it.</summary>
    static string? Suggest() => new[] { OS.GetExecutablePath() }.Concat(System.IO.DriveInfo.GetDrives().Where(d => d is { DriveType: System.IO.DriveType.Fixed, IsReady: true }).Select(d => d.Name))
        .SelectMany(GameData.Find).FirstOrDefault();

    /// <summary>False: not usable, and the player has been told why.</summary>
    static bool Open(string picked)
    {
        try { Data = GameData.Open(picked); return true; }
        catch (Exception e) when (e is System.IO.InvalidDataException or System.IO.IOException or UnauthorizedAccessException) { Tell(e.Message); return false; }
    }

    static void Tell(string text)
    {
        GD.PushWarning(text);
        if (!Test) OS.Alert(text, "Dominion Wars");
    }

    /// <summary>Lets the player choose the installation, until one is usable or the player gives up. With a game running already the new one is used after a restart.</summary>
    /// <param name="at">where the dialog begins</param>
    public void AskForInstall(string? at)
    {
        bool running = Data != null;
        var dlg = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenDir, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true,
            Title = "Select your Star Trek: Dominion Wars folder (contains ds9dw.exe)",
        };
        AddChild(dlg);
        if (System.IO.Directory.Exists(at)) dlg.CurrentDir = at;
        dlg.Canceled += () => { if (running) dlg.QueueFree(); else GetTree().Quit(); };
        dlg.DirSelected += dir =>
        {
            if (!Open(dir)) { dlg.CurrentDir = dir; Show(); return; }
            dlg.QueueFree();
            var cfg = new ConfigFile();
            cfg.Load(ConfigPath);
            cfg.SetValue("game", "data", Data!.Root);
            cfg.Save(ConfigPath);
            if (Data.Missing.Count > 0)
                Tell("The game can be played. These files are missing, so there is no sound or film from them. If they are on your CD, copy them into the game's folder:\n\n" + string.Join('\n', Data.Missing));
            if (!running) { Start(); return; }
            // everything read so far belongs to the old one
            OS.SetRestartOnExit(true, ["--", .. OS.GetCmdlineUserArgs().Where(a => !a.StartsWith("--data="))]);
            GetTree().Quit();
        };
        Show();

        void Show() { if (!Test) dlg.PopupCentered(); }
    }

    void Start()
    {
        GD.Print($"Game data: {Data.Root}, {Data.Strings.Count} texts{(Data.Missing.Count > 0 ? ", without " + string.Join(", ", Data.Missing) : "")}");
        Callable.From(UseGameIcon).CallDeferred();       // Godot sets its own after the first _Ready
        // --screen=NAME opens DW.Game.<NAME> directly (development)
        var type = Type.GetType("DW.Game." + (Arg("screen") ?? "MainMenu"));
        if (type != null) AddChild((Node)Activator.CreateInstance(type)!);
        else GD.PushError($"no screen {Arg("screen") ?? "MainMenu"}");
    }

    /// <summary>Window and taskbar show the icon of the player's own game; Godot can only set one from a file.</summary>
    static void UseGameIcon()
    {
        if (!OperatingSystem.IsWindows()) return;
        nint[] large = new nint[1], small = new nint[1];
        ExtractIconEx(Data.Program, 0, large, small, 1);
        nint window = (nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        if (small[0] != 0) SendMessage(window, 0x80, 0, small[0]);      // WM_SETICON
        if (large[0] != 0) SendMessage(window, 0x80, 1, large[0]);
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    static extern uint ExtractIconEx(string file, int index, nint[] large, nint[] small, uint count);
    [DllImport("user32", EntryPoint = "SendMessageW")]
    static extern nint SendMessage(nint window, uint message, nint w, nint l);

    /// <summary>--shot-after=1,3,8 takes a series: x.png, x-1.png, x-2.png.</summary>
    async void Shoot(string file, double[] after)
    {
        await MissionView.Loading;
        for (int i = 0; i < after.Length; i++)
        {
            await ToSignal(GetTree().CreateTimer(after[i] - (i > 0 ? after[i - 1] : 0)), SceneTreeTimer.SignalName.Timeout);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            GetViewport().GetTexture().GetImage().SavePng(i == 0 ? file : file[..^4] + $"-{i}.png");
        }
        // --shots=N,STEP: N pictures in all, one every STEP frames, _00, _01 .. added to the name
        if (Arg("shots")?.Split(',') is { Length: 2 } more)
            for (int i = 0; i < int.Parse(more[0]); i++)
            {
                GetViewport().GetTexture().GetImage().SavePng(file.Replace(".png", $"_{i:00}.png"));
                for (int k = 0; k < int.Parse(more[1]); k++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            }
        GetTree().Quit();
    }
}
