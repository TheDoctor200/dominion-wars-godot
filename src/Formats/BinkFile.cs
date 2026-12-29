using System;
using System.Buffers.Binary;
using System.IO;

namespace DW.Formats;

/// <summary>Bink 1 container, revision 'i' (all of Dominion Wars). Reads one frame at a time, so a film never sits in memory.</summary>
public sealed class BinkFile : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    public int FrameCount { get; }
    public double Fps { get; }
    public int AudioRate { get; }       // 0 = no sound track
    public int AudioChannels { get; }

    readonly Stream _s;
    readonly long _start;
    readonly int _tracks;
    readonly uint[] _offsets;           // FrameCount + 1; bit 0 = key frame

    /// <summary>One frame's packets inside <see cref="Buffer"/>, which the next ReadFrame reuses. The audio packet includes its
    /// leading u32 (decoded bytes); AudioLength 0 = none.</summary>
    public readonly record struct Frame(byte[] Buffer, int AudioStart, int AudioLength, int VideoStart, int VideoLength);
    byte[] _buffer = [];

    public BinkFile(Stream s)
    {
        _s = s;
        _start = s.Position;
        var h = new byte[44];
        s.ReadExactly(h);
        uint U(int p) => BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(p));
        if (U(0) != 0x694b4942) throw new InvalidDataException("not a BIKi file");
        FrameCount = (int)U(8);
        Width = (int)U(20); Height = (int)U(24);
        _tracks = (int)U(40);
        if (FrameCount is < 1 or > 1000000 || Width is < 1 or > 4096 || Height is < 1 or > 4096 || U(28) == 0 || U(32) == 0 || _tracks is < 0 or > 1)
            throw new InvalidDataException("Bink header");
        if ((U(36) & 0x00120000) != 0) throw new NotSupportedException("Bink alpha/grey video"); // unused by the game
        Fps = (double)U(28) / U(32);

        h = new byte[_tracks * 12 + (FrameCount + 1) * 4];
        s.ReadExactly(h);
        if (_tracks == 1)
        {
            uint a = U(4);
            AudioRate = (int)(a & 0xffff);
            AudioChannels = (a & 0x20000000) != 0 ? 2 : 1;
            if ((a & 0x10000000) != 0) throw new NotSupportedException("Bink DCT audio"); // every track of the game is RDFT
            if (AudioRate == 0) throw new InvalidDataException("Bink audio rate");
        }
        _offsets = new uint[FrameCount + 1];
        for (int i = 0; i <= FrameCount; i++) _offsets[i] = U(_tracks * 12 + i * 4);
    }

    public Frame ReadFrame(int i)
    {
        long from = _offsets[i] & ~1u, size = (_offsets[i + 1] & ~1u) - from;
        if (size < 4 * _tracks || size > 1 << 26) throw new InvalidDataException("Bink frame index");
        if (_buffer.Length < size) _buffer = new byte[size];
        _s.Position = _start + from;
        _s.ReadExactly(_buffer, 0, (int)size);
        int audio = _tracks == 0 ? 0 : BinaryPrimitives.ReadInt32LittleEndian(_buffer);
        if (audio < 0 || audio > size - 4 * _tracks) throw new InvalidDataException("Bink audio packet");
        int v = 4 * _tracks + audio;
        return new(_buffer, 4 * _tracks, audio >= 4 ? audio : 0, v, (int)size - v);
    }

    public void Dispose() => _s.Dispose();

    /// <summary>Bink entry (0x0b): 4-byte prefix, then a Bink file with a dummy 4x4 picture; only its sound matters.</summary>
    public static Pcm DecodeSound(byte[] entry)
    {
        using var f = new BinkFile(new MemoryStream(entry) { Position = 4 });
        var a = new BinkAudio(f.AudioRate, f.AudioChannels);
        var o = new short[(int)(f.FrameCount / f.Fps * f.AudioRate + f.AudioRate) * f.AudioChannels];
        int n = 0, bytes = 0;
        for (int i = 0; i < f.FrameCount; i++)
        {
            var p = f.ReadFrame(i);
            if (p.AudioLength == 0) continue;
            var pcm = a.Decode(p.Buffer.AsSpan(p.AudioStart, p.AudioLength));
            if (n + pcm.Length > o.Length) Array.Resize(ref o, (n + pcm.Length) * 2);
            bytes += BinaryPrimitives.ReadInt32LittleEndian(p.Buffer.AsSpan(p.AudioStart));
            pcm.CopyTo(o.AsSpan(n));
            n += pcm.Length;
        }
        Array.Resize(ref o, Math.Clamp(bytes / 2, 0, n)); // the last block is padded
        return new(o, f.AudioRate, f.AudioChannels);
    }
}

/// <summary>Little-endian bit reader; reading past the end throws.</summary>
ref struct BitReader(ReadOnlySpan<byte> data)
{
    readonly ReadOnlySpan<byte> _d = data;
    readonly int _end = data.Length * 8;
    public int Pos;
    public readonly int Left => _end - Pos;

    /// <summary>The next 25+ bits without consuming them; zeros after the end.</summary>
    public readonly uint Peek()
    {
        int p = Pos >> 3;
        if (p + 4 <= _d.Length) return BinaryPrimitives.ReadUInt32LittleEndian(_d[p..]) >> (Pos & 7);
        uint v = 0;
        for (int i = p; i < _d.Length; i++) v |= (uint)_d[i] << (i - p) * 8;
        return v >> (Pos & 7);
    }

    public void Skip(int n) { if ((Pos += n) > _end) throw new InvalidDataException("Bink bitstream overrun"); }
    /// <param name="n">0..25</param>
    public int Bits(int n) { int v = (int)(Peek() & (1u << n) - 1); Skip(n); return v; }
    public bool Bit() => Bits(1) != 0;
    /// <summary>n-bit magnitude, then a sign bit unless it is 0</summary>
    public int Signed(int n) { int v = Bits(n); return v != 0 && Bit() ? -v : v; }
    public void Align32() => Skip(-Pos & 31);
}
