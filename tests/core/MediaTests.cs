using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DW.Formats;

static class MediaTests
{
    static void Sane(Pcm p, string what)
    {
        Check.That(p.Rate is 22050 or 44100 or 48000 && p.Channels is 1 or 2 && p.Samples.Length > 0, $"{what} format {p.Rate} {p.Channels} {p.Samples.Length}");
        double steps = 0, sum = 0;
        int full = 0, c = p.Channels;
        for (int i = c; i < p.Samples.Length; i++)
        {
            sum += p.Samples[i];
            steps += Math.Abs(p.Samples[i] - p.Samples[i - c]);
            if (p.Samples[i] is short.MaxValue or short.MinValue) full++;
        }
        // noise (wrong byte order, a decoder out of step) jumps by ~21000 a sample
        Check.That(steps / p.Samples.Length < 8000, $"{what} is noise: {steps / p.Samples.Length:f0}");
        Check.That(full < p.Samples.Length * 0.01 + 1, $"{what} clips: {full} of {p.Samples.Length}");
        Check.That(Math.Abs(sum / p.Samples.Length) < 0.01 * 32768, $"{what} is off centre by {sum / p.Samples.Length:f0}");
        int loudest = p.Samples.Max(s => Math.Abs((int)s));
        Check.That(what is "ds9blt 18/0" or "ds9blt 16/0" ? loudest == 0 : loudest > 1000, $"{what} is as loud as {loudest}");      // those two are STR_SFX_SILENCE
        // the recordings of these three weapons end in the middle of the noise
        bool cut = what is "ds9blt 15/2" or "ds9blt 15/12" or "ds9blt 15/14";
        Check.That(Math.Abs((int)p.Samples[0]) < 3300 && (cut || Math.Abs((int)p.Samples[^1]) < 3300), $"{what} clicks: {p.Samples[0]}, {p.Samples[^1]}");
    }

    // every id the exe (docs/MEDIA.md, "When each sound is played") and the mission scripts play
    static readonly int[] Played = [0x27b, 0x27c, .. Enumerable.Range(SoundTable.FirstBriefing, SoundTable.BriefingCount + SoundTable.MusicCount), 0x5b4, 0x5c2, 0x5d3, 0x5d6, 0x5d7,
        0x5de, 0x5e0, 0x5e1, 0x5e2, 0x5e3, 0x5e4, 0x5e5, 0x5e7, 0x5ea, 0x5ec, 0x5ed, 0x5f0, 0x5f1, 0x5f2, 0x5f3, 0x5fb, 0x5fc, 0x5ff, 0x601, 0x602, 0x603, 0x604, 0x605, 0x614, 0x617, 0x626, 0x62e,
        .. Enumerable.Range(0x1500, 0x19).Except([0x150b, 0x150f])];
    static readonly int[] OneSide = [0x61c, 0x61d, 0x625, 0x628, 0x629, 0x62a, 0x62b, 0x62c, 0x62d];
    static readonly int[] Silent = [0x279, 0x27a, 0x49d, 0x5bf, 0x5d5, 0x5dc, 0x5dd, 0x627];

    public static void EveryPlayedIdHasItsSound(GameData d)
    {
        for (int side = 0; side < 2; side++)
        {
            foreach (int id in Played) Check.That(SoundTable.Find(id, side) != null, $"side {side}: {id:x} is silent");
            foreach (int id in Silent) Check.That(SoundTable.Find(id, side) == null, $"side {side}: {id:x} was never registered");
        }
        foreach (int id in OneSide) Check.That(SoundTable.Find(id, 0) != null != (SoundTable.Find(id, 1) != null), $"{id:x} belongs to one side");
        foreach (var (id, s) in SoundTable.All(0)) Check.That(s.Loop == (s.Category == SoundCategory.Music), $"{id:x} repeats: {s.Loop}");
    }

    public static void DamagedSoundDoesNotHang(GameData d)
    {
        var bytes = d.Art.Read(0x18, 0x1b);
        var r = new Random(1);
        for (int n = 0; n < 200; n++)
        {
            var bad = bytes.ToArray();
            for (int i = 0; i < 20; i++) bad[r.Next(4, bad.Length)] ^= (byte)r.Next(1, 256);
            try { BinkFile.DecodeSound(bad); } catch (Exception e) when (e is not OutOfMemoryException) { }       // the game takes any exception as a silent sound
        }
        string cut = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(cut, [.. "BOLT"u8, .. new byte[100]]);
            try { Bolt.Open(cut); Check.That(false, "an incomplete archive was taken"); } catch (InvalidDataException e) { Check.That(e.Message.Contains(cut), e.Message); }
        }
        finally { File.Delete(cut); }
    }

    public static void EverySoundEntryDecodes(GameData d)
    {
        int pcm = 0, bink = 0;
        foreach (var (bolt, file) in new[] { (d.Art, "ds9blt"), (d.Media!, "ds9media") })
            Parallel.ForEach(bolt.Groups.SelectMany((g, gi) => g.Select((e, i) => (g: gi, i, e))), x =>
            {
                string what = $"{file} {x.g:x}/{x.i:x}";
                if (x.e.Type == ResType.Pcm)
                {
                    Interlocked.Increment(ref pcm);
                    Sane(Pcm.ReadFrom(d.PathOf($"rs/Bolts/{file}.blt"), x.e.Offset), what);
                }
                else if (x.e.Type == ResType.Bink)
                {
                    Interlocked.Increment(ref bink);
                    var data = bolt.Read(x.g, x.i);
                    var p = BinkFile.DecodeSound(data);
                    using var f = new BinkFile(new MemoryStream(data) { Position = 4 });
                    Check.That(Math.Abs(p.Seconds - f.FrameCount / f.Fps) < 0.1, $"{what} lasts {p.Seconds:f2} s, film {f.FrameCount / f.Fps:f2} s");
                    Sane(p, what);
                }
            });
        Check.That(pcm == 53 && bink == 256, $"{pcm} PCM, {bink} Bink entries");
    }

    public static void EverySoundIdHasItsEntry(GameData d)
    {
        for (int side = 0; side < 2; side++)
            foreach (var (id, s) in SoundTable.All(side))
            {
                var type = (s.Media ? d.Media! : d.Art).Groups[s.Entry >> 8][s.Entry & 0xff].Type;
                Check.That(type == (s.Category is SoundCategory.Voice or SoundCategory.Briefing ? ResType.Bink : ResType.Pcm), $"side {side} id {id:x}: {type}");
            }
        for (int i = 0; i < SoundTable.MusicCount; i++) // two of them are longer than the archive's 24-bit size says
            Check.That(SoundTable.Decode(d, SoundTable.Find(SoundTable.FirstMusic + i, 0)!.Value).Seconds > 60, $"music {i} too short");
        Check.That(SoundTable.Find(0x5e1, 0)!.Value.Entry == 0x1806 && SoundTable.Find(0x5e1, 1)!.Value.Entry == 0x1602, "Acknowledged");
        Check.That(SoundTable.Find(0x5d5, 0) == null, "0x5d5 was never registered");
        for (int id = SoundTable.FirstMovie; SoundTable.Movie(id) is { } name; id++) Check.That(File.Exists(d.PathOf($"rs/Video/{name}.bik")), name);
    }

    public static void EveryFilmDecodes(GameData d)
    {
        var files = Directory.GetFiles(d.PathOf("rs/Video"), "*.bik");
        Check.That(files.Length == 12, "12 films");
        var log = new List<string>();
        Parallel.ForEach(files, path =>
        {
            string name = Path.GetFileName(path);
            using var f = new BinkFile(File.OpenRead(path));
            var video = new BinkVideo(f.Width, f.Height);
            var audio = new BinkAudio(f.AudioRate, f.AudioChannels);
            long samples = 0, ticks = Stopwatch.GetTimestamp();
            for (int i = 0; i < f.FrameCount; i++)
            {
                var p = f.ReadFrame(i);
                if (p.AudioLength > 0) samples += audio.Decode(p.Buffer.AsSpan(p.AudioStart, p.AudioLength)).Length;
                int left = video.Decode(p.Buffer.AsSpan(p.VideoStart, p.VideoLength));
                Check.That(left == 0, $"{name} frame {i}: {left} bits left"); // each plane also checks its own value lists
            }
            double seconds = f.FrameCount / f.Fps, sound = (double)samples / f.AudioChannels / f.AudioRate, fps = f.FrameCount / Stopwatch.GetElapsedTime(ticks).TotalSeconds;
            Check.That(Math.Abs(seconds - sound) < 0.1, $"{name}: {seconds:f2} s of pictures, {sound:f2} s of sound");
            Check.That(fps > f.Fps, $"{name} decodes slower than real time: {fps:f0} fps");
            lock (log) log.Add($"{name} {fps:f0} fps");
        });
        Console.WriteLine("     " + string.Join(", ", log));
    }

    public static void DamagedFilmDoesNotHang(GameData d)
    {
        var bytes = File.ReadAllBytes(d.PathOf("rs/Video/SSLogo1.bik"));
        var r = new Random(1);
        for (int i = 0; i < 3000; i++) bytes[r.Next(5000, bytes.Length)] ^= (byte)r.Next(1, 256);
        using var f = new BinkFile(new MemoryStream(bytes));
        var video = new BinkVideo(f.Width, f.Height);
        int bad = 0;
        for (int i = 0; i < f.FrameCount; i++)
            try { var p = f.ReadFrame(i); video.Decode(p.Buffer.AsSpan(p.VideoStart, p.VideoLength)); }
            catch (InvalidDataException) { bad++; }
        Check.That(bad > 0, "damage went unnoticed");
    }
}
