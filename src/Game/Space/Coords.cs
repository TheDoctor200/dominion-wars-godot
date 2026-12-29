using Godot;
using Num = System.Numerics;

namespace DW.Game.Space;

/// <summary>The only place where original coordinates meet Godot's. Original: left-handed, X right, Y up, Z forward, metres,
/// maps centred on (500000, 500000, 500000). Godot: right-handed, -Z forward, map centre at the origin (keeps floats
/// precise). So z changes its sign; the screen looks the same, a ship's nose points to -Z as Godot expects.</summary>
public static class Coords
{
    public static readonly Num.Vector3 Center = new(500000, 500000, 500000);

    /// <summary>map position -> Godot position</summary>
    public static Vector3 Position(float x, float y, float z) => new(x - Center.X, y - Center.Y, Center.Z - z);
    public static Vector3 Position(Num.Vector3 v) => Position(v.X, v.Y, v.Z);

    /// <summary>Godot position -> map position</summary>
    public static Num.Vector3 ToOriginal(Vector3 v) => new(v.X + Center.X, v.Y + Center.Y, Center.Z - v.Z);

    /// <summary>direction, offset or model vertex (no map centre); its own inverse</summary>
    public static Vector3 Direction(Num.Vector3 v) => new(v.X, v.Y, -v.Z);

    /// <summary>"Object Rotation X/Y/Z" in degrees. The original turns about Z, then X, then Y (0x452f50).</summary>
    public static Basis Rotation(float x, float y, float z) =>
        Basis.FromEuler(new Vector3(-Mathf.DegToRad(x), -Mathf.DegToRad(y), Mathf.DegToRad(z)), EulerOrder.Yxz);
}
