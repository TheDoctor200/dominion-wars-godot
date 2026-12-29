using System.Collections.Generic;

namespace DW.Formats;

/// <summary>Sprite effect programs from the player's exe (table 0x4bd560, 148 programs and an empty one, see <see cref="Strings"/>), run by SpriteEffect.</summary>
public sealed class EffectScripts(IReadOnlyList<int[]> all)
{
    public int Count => all.Count;

    /// <summary>Program with that number, or an empty one that ends at once.</summary>
    public int[] Get(int id) => id >= 0 && id < all.Count ? all[id] : [-8];

    /// <summary>Numbers after an opcode, -1 = no opcode. Their meaning: SpriteEffect.Step.</summary>
    public static int Operands(int op) => op switch
    {
        -6 or -8 or -20 or -26 => 0,
        -1 or -2 or -5 or -7 or -12 or -16 or -18 => 1,
        -3 or -4 or -13 or -19 or -21 or -23 => 2,
        -9 or -11 or -14 or -24 or -27 => 3,
        -25 => 6,
        _ => -1,
    };

    /// <summary>Handles of all pictures a program and those it jumps to can show.</summary>
    public IEnumerable<int> Frames(int id)
    {
        var code = Get(id);
        for (int i = 0; i + 1 < code.Length; i++)
        {
            // only handles are that large, and they only follow these three
            if (code[i] == -7) foreach (int h in code[i + 1] == id ? [] : Frames(code[i + 1])) yield return h;
            if (code[i + 1] < 0x8000) continue;
            var (first, last) = code[i] switch
            {
                -2 => (code[i + 1], code[i + 1]), -3 => (code[i + 1], code[i + 2]),
                -4 when code[i + 2] > 0 => (code[i + 1], code[i + 1] + code[i + 2] - 1), -4 => (code[i + 1] + code[i + 2], code[i + 1]), _ => (1, 0),
            };
            for (int h = first; h <= last; h++) yield return h;
        }
    }
}
