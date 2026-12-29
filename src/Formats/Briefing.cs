using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DW.Formats;

public enum ObjectiveKind { Primary, Secondary, Special }

/// <summary>Briefing text (ds9dat group 4, or rs/briefings/*.txt of custom missions), parser 0x414fa0.</summary>
public sealed class Briefing
{
    public readonly record struct Objective(ObjectiveKind Kind, int Credits, string Text);

    public int MissionNumber { get; private set; } = 1;
    public string Title { get; private set; } = "";
    public string Text { get; private set; } = "";
    /// <summary>Entries of ds9dat group 3, -1 = none: the tactical map (lower) and the emblem (upper).</summary>
    public int Map { get; private set; } = -1;
    public int Emblem { get; private set; } = -1;
    /// <summary>Files of custom missions instead of <see cref="Map"/> / <see cref="Emblem"/>.</summary>
    public string? MapFile { get; private set; }
    public string? EmblemFile { get; private set; }
    public List<Objective> Objectives { get; } = [];

    public static Briefing Parse(byte[] data)
    {
        var b = new Briefing();
        var lines = Strings.Decode(data).TrimEnd('\0').Replace("\r", "").Split('\n');
        var text = new StringBuilder();
        int i = 0;
        string Next() => i < lines.Length ? lines[i++] : "";
        int Number() => int.TryParse(Next().Trim(), out int n) ? n : 0;
        while (i < lines.Length)
        {
            string line = Next();
            switch (line.Trim())
            {
                case "[MISSION_NUM]": b.MissionNumber = Number(); break;
                case "[TITLE]": b.Title = Next(); break;
                case "[DISPLAY_PIC]": b.Map = Number(); break;
                case "[DISPLAY2_PIC]": b.Emblem = Number(); break;
                case "[DISPLAY_BMP]": b.MapFile = Next().Trim(); break;
                case "[DISPLAY2_BMP]": b.EmblemFile = Next().Trim(); break;
                case "[PLAY_WAV]": Next(); break;
                case "[TEXT]": break;
                case "[OBJECTIVE]":
                    var kind = Kind(Next());
                    int credits = Number();
                    b.Objectives.Add(new(kind, credits, Next()));
                    break;
                default: text.Append(line).Append('\n'); break;
            }
        }
        b.Text = text.ToString().TrimEnd('\n');
        return b;
    }

    // The engine compares with its own (localised) words; anything unknown is primary. German files use SEKUND.. / SPEZIAL..
    static ObjectiveKind Kind(string s) => s.Trim().ToUpperInvariant() switch
    {
        ['S', 'E', ..] => ObjectiveKind.Secondary,
        ['S', 'P', ..] or ['E', 'S', 'P', ..] => ObjectiveKind.Special,
        _ => ObjectiveKind.Primary,
    };
}
