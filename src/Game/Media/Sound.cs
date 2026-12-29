using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using DW.Formats;
using Godot;

namespace DW.Game;

/// <summary>Plays the original's sounds by engine sound id (docs/MEDIA.md). Main thread only. Unknown ids are silent.</summary>
public static class Sound
{
    /// <summary>Whose computer voice speaks: 0 Federation, 1 Dominion (0x71386c).</summary>
    public static int Side = 0;
    /// <summary>Camera position in the units of <see cref="PlayAt"/> (the original's world units).</summary>
    public static Vector3 Listener;

    // The engine has 10 slots for everything, so effects cut voices off. Here effects only replace effects, and voices get as many slots as they need.
    const int EffectSlots = 10, VoiceSlots = 6;

    sealed class Slot
    {
        public required AudioStreamPlayer Player;
        public readonly Queue<int> Next = [];
        public bool Busy => Player.Playing || Player.StreamPaused;       // Playing is false while paused
    }

    static Node? _host;
    static readonly List<Slot> _effects = [], _voices = [];
    static int _lastEffect, _lastVoice;
    static AudioStreamPlayer _music = null!;
    static int _musicId, _lastMusic, _briefingRequest;
    static bool _away, _held;
    static readonly Dictionary<int, AudioStreamWav?> Cache = [];    // by archive entry; null: damaged
    static readonly Dictionary<int, double> LastPlayed = [];        // by sound id
    static readonly Dictionary<int, double> LastInGroup = [];

    static readonly Dictionary<SoundCategory, float> Volumes = new() // defaults of 0x437ee0
        { [SoundCategory.Music] = 0.5f, [SoundCategory.Sfx] = 0.7f, [SoundCategory.Voice] = 0.7f, [SoundCategory.Movie] = 1 };

    /// <summary>Slider position 0..1 of a category; Briefing shares the Voice slider like in the original's options.</summary>
    public static float GetVolume(SoundCategory c) => Volumes[Slider(c)];

    public static void SetVolume(SoundCategory c, float volume)
    {
        c = Slider(c);
        Volumes[c] = Math.Clamp(volume, 0, 1);
        int bus = AudioServer.GetBusIndex(Bus(c));
        AudioServer.SetBusMute(bus, volume <= 0);
        AudioServer.SetBusVolumeDb(bus, Decibels(c, Volumes[c]));
    }

    static SoundCategory Slider(SoundCategory c) => c == SoundCategory.Briefing ? SoundCategory.Voice : c;

    /// <summary>Name of the Godot bus of a category: Music, Sfx, Voice, Movie. Creates the buses on first use.</summary>
    public static StringName Bus(SoundCategory c)
    {
        string name = Slider(c).ToString();
        if (AudioServer.GetBusIndex(name) < 0)
        {
            AudioServer.AddBus();
            AudioServer.SetBusName(AudioServer.BusCount - 1, name);
            SetVolume(c, Volumes[Slider(c)]);
        }
        return name;
    }

    // PCM: 0x4a4730 gives DirectSound 33.3 * log10(v) dB. Bink (voices): BinkSetVolume(32768 * v).
    // guess: BinkSetVolume is linear in amplitude
    static float Decibels(SoundCategory c, float v) =>
        (Slider(c) == SoundCategory.Voice ? 20f : 33.3f) * MathF.Log10(Math.Max(v, 1e-4f));

    static void Init()
    {
        if (GodotObject.IsInstanceValid(_host)) return;
        _host = new Node { Name = "Sound", ProcessMode = Node.ProcessModeEnum.Always };
        ((SceneTree)Engine.GetMainLoop()).Root.GetNode("Main").AddChild(_host);
        _effects.Clear();
        _voices.Clear();
        for (int i = 0; i < EffectSlots; i++) _effects.Add(NewSlot(SoundCategory.Sfx));
        for (int i = 0; i < VoiceSlots; i++) _voices.Add(NewSlot(SoundCategory.Voice));
        _music = new AudioStreamPlayer { Bus = Bus(SoundCategory.Music) };
        _host.AddChild(_music);
        // a big battle at full volume adds up to 1.4 times what the output can take
        if (AudioServer.GetBusEffectCount(0) == 0) AudioServer.AddBusEffect(0, new AudioEffectHardLimiter());
        SoundLog.Start(_host);
    }

    static Slot NewSlot(SoundCategory c)
    {
        var slot = new Slot { Player = new AudioStreamPlayer { Bus = Bus(c) } };
        slot.Player.Finished += () => { if (slot.Next.TryDequeue(out int id)) Start(slot, id, 1); };
        _host!.AddChild(slot.Player);
        return slot;
    }

    static AudioStreamWav Wav(Pcm p, bool loop) => new()
    {
        Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = p.Rate, Stereo = p.Channels == 2,
        Data = MemoryMarshal.AsBytes(p.Samples.AsSpan()).ToArray(),
        LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
        LoopEnd = p.Samples.Length / p.Channels,
    };

    static double Now => Time.GetTicksMsec() / 1000.0;

    static void Start(Slot slot, int id, float gain)
    {
        if (SoundTable.Find(id, Side) is not { } def) return;
        LastPlayed[id] = Now;
        if (!Cache.TryGetValue(def.Entry, out var wav))
        {
            try { wav = Wav(SoundTable.Decode(Main.Data, def), false); }
            catch (Exception e) { GD.PushWarning($"sound {id:x} (entry {def.Entry:x}) stays silent: {e.Message}"); }
            Cache[def.Entry] = wav;
        }
        SoundLog.Write(wav == null ? "damaged" : "play", id, def.Category, def.Volume * gain);
        if (wav == null) { if (slot.Next.TryDequeue(out int next)) Start(slot, next, 1); return; }
        slot.Player.Stream = wav;
        slot.Player.VolumeDb = Decibels(def.Category, def.Volume * gain);
        slot.Player.Play();
        if (_away) slot.Player.StreamPaused = true;
    }

    // Next free slot after the last one used, else the next one (0x455290)
    static Slot Take(List<Slot> slots, ref int last)
    {
        int pick = -1;
        for (int i = 1; i <= slots.Count && pick < 0; i++)
            if (!slots[(last + i) % slots.Count].Busy) pick = (last + i) % slots.Count;
        if (pick < 0 && slots == _voices) { pick = slots.Count; slots.Add(NewSlot(SoundCategory.Voice)); }
        if (pick < 0) pick = (last + 1) % slots.Count;
        slots[last = pick].Next.Clear();
        return slots[pick];
    }

    static bool Play(int id, float gain, params int[] then)
    {
        if (SoundTable.Find(id, Side) is not { } def) { SoundLog.Write("unregistered", id); return false; }
        switch (def.Category)
        {
            case SoundCategory.Music: Music(id); break;
            case SoundCategory.Briefing: Briefing(id, def); break;
            default:
                Init();
                var slot = def.Category == SoundCategory.Voice ? Take(_voices, ref _lastVoice) : Take(_effects, ref _lastEffect);
                foreach (int next in then) if (SoundTable.Find(next, Side) != null) slot.Next.Enqueue(next);
                Start(slot, id, gain);
                break;
        }
        return true;
    }

    /// <summary>0x454fe0 with one id. False if the id has no sound.</summary>
    public static bool Play(int soundId) => Play(soundId, 1);

    /// <summary>0x455300: full volume up to 5000 units from the listener, then ((d - 4000) / 1000)^-1/4. No panning, as in the original.</summary>
    public static bool PlayAt(int soundId, Vector3 pos)
    {
        float d = pos.DistanceTo(Listener), gain = d > 5000 ? MathF.Pow((d - 4000) * 0.001f, -0.25f) : 1;
        return gain >= 0.125f && Play(soundId, gain);
    }

    /// <summary>0x454fe0: speaks the ids one after the other, e.g. ship class name + "Destroyed". Nothing at all if the first one has no sound.</summary>
    public static bool PlayVoice(params int[] soundIds) => soundIds.Length > 0 && Play(soundIds[0], 1, soundIds[1..]);

    /// <summary>0x455530: like PlayVoice, but not within <paramref name="seconds"/> of the last call for the group
    /// (group -1: of the last time the first id was heard).</summary>
    public static bool PlayEvery(int group, double seconds, params int[] soundIds)
    {
        if (SoundTable.Find(soundIds[0], Side) == null) { SoundLog.Write("unregistered", soundIds[0]); return false; }
        double last = (group < 0 ? LastPlayed : LastInGroup).GetValueOrDefault(group < 0 ? soundIds[0] : group, double.NegativeInfinity);
        if (Now - last < seconds) { SoundLog.Write("too soon", soundIds[0]); return false; }
        if (group >= 0) LastInGroup[group] = Now;
        return PlayVoice(soundIds);
    }

    /// <summary>0x4557f0: one random id of those not heard for <paramref name="seconds"/>, at most once per that time and group.</summary>
    public static bool PlayRandom(int group, double seconds, params int[] soundIds)
    {
        if (group >= 0)
        {
            if (Now - LastInGroup.GetValueOrDefault(group, double.NegativeInfinity) < seconds) { SoundLog.Write("too soon", soundIds[0]); return false; }
            LastInGroup[group] = Now;
        }
        var rested = soundIds.Where(id => Now - LastPlayed.GetValueOrDefault(id, double.NegativeInfinity) > seconds).ToArray();
        return rested.Length > 0 && Play(rested[Random.Shared.Next(rested.Length)]);
    }

    /// <summary>0x45c710: replaces the music, from the start even if it is the same; it repeats until StopMusic. 0x59f is the menu music.</summary>
    public static void Music(int soundId)
    {
        Init();
        StopMusic();
        if (SoundTable.Find(soundId, Side) is not { Category: SoundCategory.Music } def) return;
        _musicId = _lastMusic = soundId;
        Decode(soundId, def, () => _musicId == soundId, wav =>
        {
            _music.Stream = wav;
            _music.VolumeDb = Decibels(def.Category, def.Volume);
            if (!_away) _music.Play();
        });
    }

    /// <summary>0x45c9c0: every mission starts with a random one of the 14 tracks.</summary>
    public static void MissionMusic() => Music(SoundTable.FirstMusic + Random.Shared.Next(SoundTable.MusicCount));

    /// <summary>0x45c900: the track that was stopped, from its start.</summary>
    public static void ResumeMusic() { if (_lastMusic != 0) Music(_lastMusic); }

    public static void StopMusic()
    {
        _musicId = 0;
        if (GodotObject.IsInstanceValid(_host)) { _music.Stop(); _music.Stream = null; }
    }

    /// <summary>Voices and briefing.</summary>
    public static void StopVoices() { _briefingRequest++; _held = false; Stop(_voices); }

    /// <summary>0x454a00: leaving a mission.</summary>
    public static void StopAll() { Init(); SoundLog.Write("stop all"); StopMusic(); StopVoices(); Stop(_effects); }

    /// <summary>The window loses the focus (0x434040): voices wait, effects end, the music stops. When it is back (0x434000) the voices go on and the music starts over.</summary>
    public static void Away(bool on)
    {
        if (_away == on || !GodotObject.IsInstanceValid(_host)) return;
        _away = on;
        SoundLog.Write(on ? "away" : "back");
        PauseVoices();
        if (on) { Stop(_effects); _music.Stop(); }
        else if (_music.Stream != null) _music.Play();
    }

    /// <summary>A dialog over the briefing (0x4157c0, 0x4156fb): the voice waits.</summary>
    public static void HoldVoices(bool on)
    {
        if (_held == on) return;
        _held = on;
        PauseVoices();
    }

    static void PauseVoices()
    {
        bool on = _away || _held;
        foreach (var s in _voices) if (on ? s.Player.Playing : s.Player.StreamPaused) s.Player.StreamPaused = on;
    }

    static void Stop(List<Slot> slots)
    {
        if (!GodotObject.IsInstanceValid(_host)) return;
        foreach (var s in slots) { s.Next.Clear(); s.Player.Stop(); s.Player.StreamPaused = false; }
    }

    static void Briefing(int id, SoundDef def)
    {
        Init();
        StopVoices();
        int request = _briefingRequest;
        Decode(id, def, () => _briefingRequest == request, wav =>
        {
            var p = Take(_voices, ref _lastVoice).Player;
            p.Stream = wav;
            p.VolumeDb = Decibels(def.Category, def.Volume);
            p.Play();
            PauseVoices();
        });
    }

    // Long sounds (up to 34 MB) are decoded off the main thread and not cached.
    static async void Decode(int id, SoundDef def, Func<bool> wanted, Action<AudioStreamWav> play)
    {
        try
        {
            var data = Main.Data;
            // resumes on Godot's main thread: its objects, made on another one, can crash the engine when the player quits meanwhile
            var wav = Wav(await Task.Run(() => SoundTable.Decode(data, def)), def.Loop);
            if (!wanted() || !GodotObject.IsInstanceValid(_host)) return;
            SoundLog.Write("play", id, def.Category, def.Volume);
            play(wav);
        }
        catch (Exception e) { GD.PushWarning($"sound {id:x} (entry {def.Entry:x}) stays silent: {e.Message}"); }
    }
}
