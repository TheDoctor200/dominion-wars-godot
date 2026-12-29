using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DW.Formats;
using Godot;

namespace DW.Game;

/// <summary>Plays a film of rs/Video, letterboxed on black over the whole control. Any key or mouse button skips it.</summary>
public partial class MoviePlayer : Control
{
    /// <summary>Once per Play: at the end, when skipped, or when the film cannot be played.</summary>
    [Signal] public delegate void FinishedEventHandler();

    /// <summary>Seconds since the first frame.</summary>
    public double Elapsed { get; private set; }
    /// <summary>Largest distance between picture clock and sound so far, in seconds (development).</summary>
    public double WorstDrift { get; private set; }

    const string YuvShader = """
        shader_type canvas_item;
        uniform sampler2D y_tex : filter_linear;
        uniform sampler2D u_tex : filter_linear;
        uniform sampler2D v_tex : filter_linear;
        void fragment() {
            // BT.601, 16..235
            float y = 1.164384 * (texture(y_tex, UV).r - 16.0 / 255.0);
            float u = texture(u_tex, UV).r - 128.0 / 255.0, v = texture(v_tex, UV).r - 128.0 / 255.0;
            COLOR = vec4(y + 1.596027 * v, y - 0.391762 * u - 0.812968 * v, y + 2.017232 * u, 1.0);
        }
        """;
    const int QueuedFrames = 12;
    static readonly string[] PlaneNames = ["y_tex", "u_tex", "v_tex"];

    /// <summary>What the decoder thread hands over; one per Play, so a stopped thread cannot disturb the next film.</summary>
    sealed class Job : IDisposable
    {
        public required BinkFile File;
        public readonly BlockingCollection<(int Index, byte[][] Planes)> Frames = new(QueuedFrames);
        public readonly ConcurrentBag<byte[][]> Free = [];
        public readonly ConcurrentQueue<Vector2[]> Sound = [];
        public readonly CancellationTokenSource Stop = new();

        public void Decode()
        {
            try
            {
                var video = new BinkVideo(File.Width, File.Height);
                var audio = File.AudioRate > 0 ? new BinkAudio(File.AudioRate, File.AudioChannels) : null;
                for (int i = 0; i < File.FrameCount; i++)
                {
                    var f = File.ReadFrame(i);
                    if (f.AudioLength > 0) Sound.Enqueue(Stereo(audio!.Decode(f.Buffer.AsSpan(f.AudioStart, f.AudioLength)), File.AudioChannels));
                    video.Decode(f.Buffer.AsSpan(f.VideoStart, f.VideoLength));
                    if (!Free.TryTake(out var planes)) planes = [Buffer(video.Y), Buffer(video.U), Buffer(video.V)];
                    Crop(video.Y, planes[0]); Crop(video.U, planes[1]); Crop(video.V, planes[2]);
                    Frames.Add((i, planes), Stop.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { GD.PushError($"film: {e.Message}"); }
            finally { Frames.CompleteAdding(); File.Dispose(); }
        }

        static byte[] Buffer(BinkVideo.Plane p) => new byte[p.Width * p.Height];

        static void Crop(BinkVideo.Plane p, byte[] to)
        {
            for (int y = 0; y < p.Height; y++) p.Data.AsSpan(y * p.Stride, p.Width).CopyTo(to.AsSpan(y * p.Width));
        }

        static Vector2[] Stereo(ReadOnlySpan<short> s, int channels)
        {
            var o = new Vector2[s.Length / channels];
            for (int i = 0; i < o.Length; i++) o[i] = new Vector2(s[i * channels], s[i * channels + channels - 1]) / 32768;
            return o;
        }

        public void Dispose() => Stop.Cancel();
    }

    readonly ColorRect _black = new() { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
    readonly ColorRect _picture = new() { Visible = false, MouseFilter = MouseFilterEnum.Ignore };
    readonly ShaderMaterial _material = new() { Shader = new Shader { Code = YuvShader } };
    readonly AudioStreamPlayer _speaker = new();
    readonly ImageTexture[] _textures = new ImageTexture[3];
    Job? _job;
    double _pushed; // seconds of sound handed to Godot
    bool _started;

    public MoviePlayer()
    {
        AddChild(_black);
        AddChild(_picture);
        AddChild(_speaker);
        _black.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _picture.Material = _material;
        Resized += Fit;
    }

    /// <param name="movieId">0x5c5 .. 0x5d0</param>
    public void Play(int movieId) => Play(SoundTable.Movie(movieId) ?? movieId.ToString("x"));

    /// <param name="name">file name in rs/Video without extension, e.g. IntroDS9. Call it while inside the tree.</param>
    public void Play(string name)
    {
        End();
        Sound.StopAll(); // 0x45c6c0 before every film
        try { _job = new Job { File = new BinkFile(File.OpenRead(Main.Data.PathOf($"rs/Video/{name}.bik"))) }; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            GD.PushWarning($"film {name}: {e.Message}");
            Callable.From(() => EmitSignal(SignalName.Finished)).CallDeferred();
            return;
        }
        var f = _job.File;
        for (int i = 0; i < 3; i++)
        {
            _textures[i] = ImageTexture.CreateFromImage(Image.CreateEmpty(f.Width >> Math.Min(i, 1), f.Height >> Math.Min(i, 1), false, Image.Format.R8));
            _material.SetShaderParameter(PlaneNames[i], _textures[i]);
        }
        Elapsed = WorstDrift = _pushed = 0;
        _started = false;
        if (f.AudioRate > 0)
        {
            _speaker.Bus = Sound.Bus(SoundCategory.Movie);
            _speaker.Stream = new AudioStreamGenerator { MixRate = f.AudioRate, BufferLength = 2 };
        }
        Fit();
        Task.Run(_job.Decode);
    }

    void Fit()
    {
        if (_job is not { File: var f }) return;
        float scale = Math.Min(Size.X / f.Width, Size.Y / f.Height);
        _picture.Size = new Vector2(f.Width, f.Height) * scale;
        _picture.Position = (Size - _picture.Size) / 2;
    }

    public override void _Process(double delta)
    {
        if (_job is not { } job) return;
        var frames = job.Frames;
        if (!_started)
        {
            if (frames.Count < QueuedFrames / 2 && !frames.IsAddingCompleted) return; // a short run-up against disk hiccups
            _started = true;
            if (job.File.AudioRate > 0) _speaker.Play();
        }
        else Elapsed += delta;
        FeedSound(job);

        byte[][]? show = null;
        while (frames.Count > 0 && _next / job.File.Fps <= Elapsed && frames.TryTake(out var f))
        {
            if (show != null) job.Free.Add(show);
            show = f.Planes;
            _next = f.Index + 1;
        }
        if (show != null)
        {
            for (int i = 0; i < 3; i++)
                _textures[i].Update(Image.CreateFromData(_textures[i].GetWidth(), _textures[i].GetHeight(), false, Image.Format.R8, show[i]));
            job.Free.Add(show);
            _picture.Visible = true;
        }
        if (frames.IsCompleted && Elapsed >= _next / job.File.Fps) Finish();
    }

    int _next; // index of the next frame to show

    void FeedSound(Job job)
    {
        if (!_speaker.Playing || _speaker.GetStreamPlayback() is not AudioStreamGeneratorPlayback p) return;
        while (job.Sound.TryPeek(out var s) && p.CanPushBuffer(s.Length))
        {
            p.PushBuffer(s);
            _pushed += (double)s.Length / job.File.AudioRate;
            job.Sound.TryDequeue(out _);
        }
        // The sound card's clock leads; frame times only fill the gaps between its steps. At the very end it stands still.
        double heard = _speaker.GetPlaybackPosition() + AudioServer.GetTimeSinceLastMix() - AudioServer.GetOutputLatency();
        if (heard <= 0 || heard > _pushed - 0.1) return;
        double drift = heard - Elapsed;
        WorstDrift = Math.Max(WorstDrift, Math.Abs(drift));
        Elapsed += Math.Abs(drift) > 0.1 ? drift : drift * 0.1;
    }

    public override void _Input(InputEvent e)
    {
        if (_job == null || e is not (InputEventKey { Pressed: true, Echo: false } or InputEventMouseButton { Pressed: true })) return;
        GetViewport().SetInputAsHandled();
        Finish();
    }

    void Finish()
    {
        End();
        EmitSignal(SignalName.Finished);
    }

    void End()
    {
        _job?.Dispose();
        _job = null;
        _next = 0;
        _speaker.Stop();
        _picture.Visible = false;
    }

    public override void _ExitTree() => End();
}
