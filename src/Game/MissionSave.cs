using System;
using System.IO;
using System.Linq;
using DW.Formats;
using DW.Game.Ui;
using DW.Sim;
using Godot;

namespace DW.Game;

/// <summary>Saving and loading a running mission: the battle and what the player was looking at. Called by <see cref="Saves"/>.</summary>
public partial class MissionView
{
    static (Battle Battle, ConfigFile View)? _loaded;    // waits for the next Start
    ConfigFile? _saved;

    /// <exception cref="NotSupportedException">a field of the simulation holds something <see cref="BattleSave"/> doesn't know</exception>
    public void Store(ConfigFile c)
    {
        c.SetValue("battle", "state", Convert.ToBase64String(BattleSave.Save(Battle, _data!, Pods)));
        c.SetValue("view", "camera", (float[])[_look.X, _look.Y, _look.Z, _turn, _pitch, _dist, _heading]);
        c.SetValue("view", "strategic", _strategic);
        c.SetValue("view", "follow", _follow?.Id ?? 0);
        c.SetValue("view", "scanned", _scanned);
        c.SetValue("view", "selected", Selected.Select(s => s.Id).ToArray());
        c.SetValue("view", "music", _music);
        c.SetValue("view", "lines", Lines.Select(l => l.Text).ToArray());
        c.SetValue("view", "until", Lines.Select(l => l.Until).ToArray());
    }

    /// <summary>Keeps the battle of a saved game, if it has one, for the next <see cref="Start"/>. False: it can't be read.</summary>
    public static bool ReadSave(ConfigFile c)
    {
        _loaded = null;
        if (!c.HasSection("battle")) return true;
        _data ??= new ShipData(Main.Data);
        try { _loaded = (BattleSave.Load(Convert.FromBase64String((string?)c.GetValue("battle", "state", "") ?? ""), _data, Pods), c); }
        catch (Exception e) when (e is InvalidDataException or FormatException) { GD.PushWarning($"saved battle: {e.Message} {e.InnerException?.Message}"); return false; }
        return true;
    }
    public static bool HasLoaded => _loaded != null;
    public static SkirmishState? LoadedSkirmish => _loaded?.Battle.Setup;

    static MissionView? Resumed()
    {
        if (_loaded is not { } l) return null;
        _loaded = null;
        return new MissionView { Battle = l.Battle, _saved = l.View };
    }

    void RestoreView(ConfigFile c)
    {
        Selected.Clear();
        foreach (int id in (int[]?)c.GetValue("view", "selected", System.Array.Empty<int>()) ?? [])
            if (Commanded.FirstOrDefault(s => s.Id == id) is { } s && !Selected.Contains(s)) Selected.Add(s);
        _scanned = (int)c.GetValue("view", "scanned", 0);
        _follow = Battle.World.Ships.Find(s => s.Id == (int)c.GetValue("view", "follow", 0));
        _strategic = (bool)c.GetValue("view", "strategic", false);
        if ((float[]?)c.GetValue("view", "camera", System.Array.Empty<float>()) is { Length: 7 } v && v.All(float.IsFinite))
        {
            _look = new(v[0], v[1], v[2]);
            (_turn, _pitch, _dist, _heading) = (v[3], v[4], v[5], v[6]);
            Zoom(1);                         // limits the distance
        }
        _music = (bool)c.GetValue("view", "music", true);
        if (!_music) Sound.StopMusic();
        Lines.Clear();
        Lines.AddRange(((string[]?)c.GetValue("view", "lines", System.Array.Empty<string>()) ?? []).Zip((int[]?)c.GetValue("view", "until", System.Array.Empty<int>()) ?? [],
            (text, until) => new Line { Text = text, Until = until, Typed = text.Length }));
    }
}
