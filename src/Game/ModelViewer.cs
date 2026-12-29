using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DW.Formats;
using DW.Game.Space;
using Godot;
using Num = System.Numerics;

namespace DW.Game;

/// <summary>Development screen: --screen=ModelViewer with one of
/// --mesh=N [--state=0..3] | --meshes=A,B,.. (contact sheet) | --effects=1 | --layout=N [--at=X,Y,Z --look=X,Y,Z] | --ball=N --parallax=N.
/// Left button turns, wheel zooms; --yaw, --pitch (degrees) and --dist set the start.</summary>
public partial class ModelViewer : Node3D
{
    readonly Camera3D _cam = new() { Fov = 31.9f, Near = 1, Far = 1.6e6f };   // the original's vertical field of view
    float _yaw = Num("yaw", 215), _pitch = Num("pitch", 25), _dist = 1000;
    Vector3 _target;

    static float Num(string name, float otherwise) => Main.Arg(name) is { } s ? float.Parse(s, CultureInfo.InvariantCulture) : otherwise;
    static Num.Vector3? Vec(string name) => Main.Arg(name)?.Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray() is { } v
        ? new Num.Vector3(v[0], v[1], v[2]) : null;

    public override void _Ready()
    {
        AddChild(_cam);
        if (Main.Arg("layout") is { } n) ShowLayout(int.Parse(n));
        else
        {
            var space = new SpaceEnvironment((int)Num("ball", 1), (int)Num("parallax", 1), 0xff191823);
            AddChild(space);
            space.AddLight(3, Colors.White, 0, Coords.Center, new Num.Vector3(1, -1, 1));
            if (Main.Arg("effects") != null) ShowEffects();
            else if (Main.Arg("meshes") is { } list) ShowMeshes(list.Split(',').Select(int.Parse).ToArray());
            else if (Main.Arg("mesh") is { } mesh) ShowMesh(int.Parse(mesh));
            if (Main.Arg("weapon") is { } weapon) Shoot(Convert.ToInt32(weapon, 16));
        }
        _dist = Num("dist", _dist);
        Aim();
    }

    void ShowMesh(int id)
    {
        var n = ModelFactory.Create(id);
        for (int p = 0; p < 4; p++)
            if (Main.Arg("state") is { } s) n.SetPart((ShipPart)p, int.Parse(s), int.Parse(s) < 3, int.Parse(s) < 2, int.Parse(s) == 2);
        AddChild(n);
        _target = n.Bounds.GetCenter();
        _dist = n.Bounds.Size.Length() * 1.9f;
        var e = ModelCatalog.Find(id);
        Caption($"mesh {id}, model {e?.Handle:x4} \"{(e is { } x ? ModelFactory.Load(x.Handle).Name : "none")}\", {n.Bounds.Size.X:0} x {n.Bounds.Size.Y:0} x {n.Bounds.Size.Z:0} m");
    }

    /// <summary>--weapon=HEX --from=X,Y,Z [--shield=1] [--past=1] with --mesh: a shot from there (ship's axes, metres) at the ship every two seconds, or past it.</summary>
    async void Shoot(int weapon)
    {
        var look = Effects.Weapon(weapon)!.Value;
        var ship = GetChildren().OfType<ModelNode>().First();
        var c = new ShipData(Main.Data).Classes.First(c => ModelCatalog.MeshOfShipType(c.ObjectType) == ship.MeshId);
        Vector3 from = Coords.Direction(Vec("from") ?? new Num.Vector3(0, 100, 1500));
        var way = Main.Arg("past") != null ? new Vector3(0, 0, -Mathf.Sign(from.Z) * 3000) : -from;
        var end = way.Length() < 2999 && c.Shape!.Surface(new(from.X, from.Y, -from.Z), default, _ => true) is { } p ? Coords.Direction(p) : from + way;
        for (; ; await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout))
        {
            Node3D shot = look.Beam > 0 ? Effects.Beam(weapon, from, from) : Effects.Projectile(weapon);
            AddChild(shot);
            for (float t = 0; t < 1; t += 1 / 40f)
            {
                if (shot is BeamEffect b) b.To = from.Lerp(end, t); else shot.Position = from.Lerp(end, t);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            shot.QueueFree();
            if (Main.Arg("past") != null) continue;
            foreach (var hit in new[] { Effects.Hit(weapon, look.Beam > 0), Effects.Strike(weapon, look.Beam > 0) })
            {
                hit.Position = end - way.Normalized() * (hit is SpriteEffect ? 0 : 60);
                AddChild(hit);
            }
            if (Main.Arg("shield") != null) Effects.ShieldHit(ship, c, c.Race is Race.Cardassian or Race.JemHadar or Race.Breen, from, end, 1);
        }
    }

    void ShowMeshes(int[] ids)
    {
        int cols = Mathf.CeilToInt(Mathf.Sqrt(ids.Length * 1.6f));
        for (int i = 0; i < ids.Length; i++)
        {
            var n = ModelFactory.Create(ids[i]);
            float s = 90 / Mathf.Max(n.Bounds.Size.Length(), 1);
            // each cell shows the same view: turn the model, not the camera
            n.Basis = new Basis(Vector3.Right, Mathf.DegToRad(_pitch)) * new Basis(Vector3.Up, Mathf.DegToRad(-_yaw)).Scaled(Vector3.One * s);
            n.Position = new Vector3((i % cols - (cols - 1) / 2f) * 100, ((ids.Length - 1) / cols / 2f - i / cols) * 90, 0) - n.Basis * n.Bounds.GetCenter();
            AddChild(n);
        }
        (_yaw, _pitch, _dist) = (0, 0, Mathf.Max(((ids.Length - 1) / cols + 1) * 90, cols * 60) / 0.572f + 60);
    }

    void ShowEffects()
    {
        var ship = ModelFactory.Create(7);
        var classes = new ShipData(Main.Data).Classes;
        AddChild(ship);
        _dist = 3800;
        (_yaw, _pitch) = (Num("yaw", 180), Num("pitch", 20));
        int[] beams = [0x0f, 0x10, 0x11, 0x13, 0x15, 0x18, 0x19, 0x21];
        for (int i = 0; i < beams.Length; i++) AddChild(Effects.Beam(beams[i], new Vector3(-1500, 900 - i * 60, 0), new Vector3(-300, 900 - i * 60, 0)));
        int[] shots = [0x12, 0x14, 0x16, 0x17, 0x1b, 0x1d, 0x1e, 0x20, 0x23, 0x2c];
        for (int i = 0; i < shots.Length; i++) Put(Effects.Projectile(shots[i]), 100 + i * 150, 800);
        var bird = ModelFactory.Create(9);
        Put(bird, 800, -300);
        Effects.Cloak(bird, true);
        var jumper = ModelFactory.Create(16);
        jumper.Basis = new Basis(Vector3.Up, -Mathf.Pi / 2);
        Put(jumper, -700, 300);
        var jump = Effects.Warp(jumper, 300, true);
        jump.Finished += () => AddChild(Effects.Warp(jumper, 300, false));
        AddChild(jump);
        // everything short-lived starts again and again
        var timer = new Timer { WaitTime = 2.5, Autostart = true };
        timer.Timeout += Burst;
        AddChild(timer);
        Burst();

        void Burst()
        {
            Explosion[] kinds = Enum.GetValues<Explosion>();
            for (int i = 0; i < kinds.Length; i++) Put(Effects.Explode(kinds[i], 130), -1300 + i * 430, -750);
            Effects.ShieldHit(ship, classes.First(c => ModelCatalog.MeshOfShipType(c.Index + 0x11) == 7), false, new Vector3(300, 100, -900), Vector3.Zero, 1);
            Put(new SpriteEffect(40, 200), 1200, 0);
            int[] muzzles = [0x18, 0x15, 0x0f, 0x10, 0x1b, 0x1e, 0x21];
            for (int i = 0; i < muzzles.Length; i++) Put(Effects.Muzzle(muzzles[i])!, 200 + i * 180, 550);
            var wave = Effects.Shockwave(0)!;
            Put(wave, -1200, -100);
        }
        void Put(Node3D n, float x, float y) { n.Position = new Vector3(x, y, 0); AddChild(n); }
    }

    /// <summary>Raw look at a retail layout; the game itself uses the mission loader.</summary>
    void ShowLayout(int entry)
    {
        string text = Encoding.Latin1.GetString(Main.Data.Missions.Read(2, entry));
        static Dictionary<string, string> Fields(string block)
        {
            var d = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(block, @"^([^!\r\n]*?)\s*! ([^\r\n]*)", RegexOptions.Multiline)) d.TryAdd(m.Groups[2].Value.Trim(), m.Groups[1].Value.Trim());
            return d;
        }
        var head = Fields(text[..text.IndexOf("[OBJECTS START]")]);
        var space = new SpaceEnvironment(int.Parse(head["Uni-ball number"]), int.Parse(head["Uni-parallax number"]), Convert.ToUInt32(head["Ambient Light Level (ARGB)"], 16));
        AddChild(space);
        Num.Vector3? firstShip = null;
        foreach (var o in text.Split("[START]").Skip(1).Select(Fields))
        {
            float F(string k) => float.Parse(o[k], CultureInfo.InvariantCulture);
            int I(string k) => int.Parse(o[k]);
            var pos = new Num.Vector3(F("Object Location X"), F("Object Location Y"), F("Object Location Z"));
            var rot = new Num.Vector3(F("Object Rotation X"), F("Object Rotation Y"), F("Object Rotation Z"));
            switch (I("Object Class"))
            {
                case 1 when I("Object Type") == 0:
                    space.AddAsteroids(pos, F("Planet Object Radius (asteroid field)"), I("Planet Object Number (asteroid field)"), I("Planet Object Seed (asteroid field)"), F("Planet Object Scale"));
                    break;
                case 1:
                    space.AddPlanet(I("Object Mesh ID"), pos, rot, F("Planet Object Scale"), I("Planet Object Flags"), F("Planet Object Rotational Speed"));
                    break;
                case 2:
                    var ship = ModelFactory.Create(I("Object Mesh ID"));
                    ship.Position = Coords.Position(pos);
                    ship.Basis = Coords.Rotation(rot.X, rot.Y, rot.Z);
                    AddChild(ship);
                    if (firstShip == null) (firstShip, _dist, _yaw, _pitch) = (pos, ship.Bounds.Size.Length() * 2, Num("yaw", -rot.Y), Num("pitch", 12));   // seen from behind, as in the game
                    break;
                case 12:
                    var dir = o["Light Direction VEC"].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    space.AddLight(I("Light Object D3DType"), new Color(F("Light Object Red"), F("Light Object Green"), F("Light Object Blue")), F("Light Object Range"), pos, new Num.Vector3(dir[0], dir[1], dir[2]));
                    break;
            }
        }
        _target = Coords.Position(Vec("at") ?? firstShip ?? Coords.Center);
        Caption($"layout {entry} {head["Layout Name"]}, ball {head["Uni-ball number"]}, parallax {head["Uni-parallax number"]}");
    }

    void Caption(string text)
    {
        GD.Print(text);
        AddChild(new Label { Text = text, Position = new Vector2(10, 10) });
    }

    void Aim()
    {
        var b = new Basis(Vector3.Up, Mathf.DegToRad(_yaw)) * new Basis(Vector3.Right, Mathf.DegToRad(-_pitch));
        _cam.Transform = new Transform3D(b, _target + b.Z * _dist);
        if (Vec("look") is { } look) _cam.LookAtFromPosition(_target, Coords.Position(look));
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseMotion m && (m.ButtonMask & MouseButtonMask.Left) != 0) (_yaw, _pitch) = (_yaw - m.Relative.X * 0.3f, Mathf.Clamp(_pitch + m.Relative.Y * 0.3f, -89, 89));
        else if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }) _dist *= 0.9f;
        else if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }) _dist /= 0.9f;
        else return;
        Aim();
    }
}
