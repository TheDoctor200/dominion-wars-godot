using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DW.Game.Space;

/// <summary>Normals from the shape. The ones in the files cannot be used for light from all sides: on the Galor and three others more than
/// half of the hull has them pointing inwards, on most ships 5 to 30 %. The winding is right everywhere, the original culls by it.</summary>
static class Normals
{
    const float Crease = 0.75f;      // guess: faces that meet at less than 41 degrees are one round surface

    /// <param name="corners">three per triangle, clockwise</param>
    /// <returns>one per corner</returns>
    public static Vector3[] Of(Vector3[] corners)
    {
        var faces = new Vector3[corners.Length / 3];      // as long as twice the area
        var around = new Dictionary<Vector3I, List<int>>();
        for (int i = 0; i < corners.Length; i++)
        {
            if (i % 3 == 0) faces[i / 3] = (corners[i + 2] - corners[i]).Cross(corners[i + 1] - corners[i]);
            var key = Key(corners[i]);
            if (!around.TryGetValue(key, out var list)) around[key] = list = [];
            list.Add(i / 3);
        }
        var result = new Vector3[corners.Length];
        for (int i = 0; i < corners.Length; i++)
        {
            var own = faces[i / 3].Normalized();
            Vector3 sum = default;
            foreach (int f in around[Key(corners[i])]) if (faces[f].Normalized().Dot(own) > Crease) sum += faces[f];
            result[i] = sum.IsZeroApprox() ? own : sum.Normalized();
        }
        return result;

        // parts and textures split the hull, so points of different surfaces that touch count as one
        static Vector3I Key(Vector3 p) => (Vector3I)(p * 4).Round();
    }
}
