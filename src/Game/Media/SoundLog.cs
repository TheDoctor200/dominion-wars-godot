using System;
using System.IO;
using DW.Formats;
using DW.Game.Ui;
using Godot;

namespace DW.Game;

/// <summary>Development: --soundlog=PATH writes PATH.txt (seconds of the recording, tick of the mission, what happened, id, category, volume, name)
/// and, at the end, what each bus played as PATH-Master.wav, PATH-Sfx.wav ...</summary>
static class SoundLog
{
    static readonly string? PathOf = Main.Arg("soundlog");
    static StreamWriter? _out;
    static ulong _start;

    public static void Start(Node host)
    {
        if (PathOf == null || _out != null) return;
        _out = new StreamWriter(PathOf + ".txt") { AutoFlush = true };
        foreach (var c in new[] { SoundCategory.Music, SoundCategory.Sfx, SoundCategory.Voice, SoundCategory.Movie }) Sound.Bus(c);
        for (int i = 0; i < AudioServer.BusCount; i++)
        {
            var r = new AudioEffectRecord { Format = AudioStreamWav.FormatEnum.Format16Bits };
            AudioServer.AddBusEffect(i, r);
            r.SetRecordingActive(true);
        }
        _start = Time.GetTicksMsec();
        host.TreeExiting += () =>
        {
            for (int i = 0; i < AudioServer.BusCount; i++)
                (AudioServer.GetBusEffect(i, AudioServer.GetBusEffectCount(i) - 1) as AudioEffectRecord)?.GetRecording()?.SaveToWav($"{PathOf}-{AudioServer.GetBusName(i)}.wav");
        };
    }

    public static void Write(string what, int id = 0, SoundCategory category = 0, float volume = 0) =>
        _out?.WriteLine(FormattableString.Invariant($"{(Time.GetTicksMsec() - _start) / 1000.0:f3}\t{MissionView.Current?.Battle.World.TickCount}\t{what}\t{id:x}\t{category}\t{volume:f3}\t{(id is > 0 and < 0x641 ? Screens.Strings[id] : "")}"));
}
