using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

namespace DW.Formats;

/// <summary>Decoded sound: interleaved signed 16-bit samples.</summary>
public sealed record Pcm(short[] Samples, int Rate, int Channels)
{
    public double Seconds => (double)Samples.Length / Channels / Rate;

    /// <summary>PCM entry (0x1a), ds9dw.exe 0x4a4340/0x4a3fc0: u8 flags (1 stereo, 2 packed 4:1), u8 bits, u16 rate, u32 bytes,
    /// u32 pointer slot, data. 16-bit samples are big-endian, 8-bit ones unsigned.</summary>
    public static Pcm Parse(ReadOnlySpan<byte> d)
    {
        int bits = d[1], size = Size(d);
        if ((d[0] & 2) != 0 || bits != 8 && bits != 16) throw new InvalidDataException($"PCM flags {d[0]}, {bits} bit"); // unused in the retail data
        var src = d.Slice(HeaderSize, size);
        var o = new short[size * 8 / bits];
        if (bits == 16) BinaryPrimitives.ReverseEndianness(MemoryMarshal.Cast<byte, short>(src)[..o.Length], o);
        else for (int i = 0; i < o.Length; i++) o[i] = (short)(src[i] - 128 << 8);
        return new(o, BinaryPrimitives.ReadUInt16LittleEndian(d[2..]), 1 + (d[0] & 1));
    }

    const int HeaderSize = 12;
    static int Size(ReadOnlySpan<byte> d) => BinaryPrimitives.ReadInt32LittleEndian(d[4..]);

    /// <summary>Uncompressed PCM entry straight from the archive file. Two music tracks are over 16 MB, which Bolt's 24-bit
    /// entry size cannot express; the PCM header has the real size.</summary>
    public static Pcm ReadFrom(string archive, int offset)
    {
        using var f = File.OpenRead(archive);
        f.Position = offset;
        var head = new byte[HeaderSize];
        f.ReadExactly(head);
        int size = Size(head);
        if (size < 0 || size > f.Length - f.Position) throw new InvalidDataException("PCM size");
        var d = new byte[HeaderSize + size];
        head.CopyTo(d, 0);
        f.ReadExactly(d, HeaderSize, size);
        return Parse(d);
    }
}
