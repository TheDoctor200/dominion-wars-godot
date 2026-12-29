// Port to C# of FFmpeg's Bink audio decoder (FFmpeg n7.1, libavcodec/binkaudio.c), reduced to what Bink 'i' files need.
// Copyright (c) 2007-2011 Peter Ross (pross@xvid.org), Copyright (c) 2009 Daniel Verkamp (daniel@drv.nu)
// Changes: translated to C#, strict bounds checks, 2026.
//
// This file is free software; you can redistribute it and/or modify it under the terms of the GNU Lesser General Public
// License as published by the Free Software Foundation; either version 2.1 of the License, or (at your option) any later
// version. It is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty
// of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU Lesser General Public License for more details:
// https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html
using System;
using System.IO;

namespace DW.Formats;

/// <summary>Bink audio, RDFT variant. Feed the packets of one track in order.</summary>
public sealed class BinkAudio
{
    static ReadOnlySpan<int> CriticalFreqs => // same as in WMA
    [
        100, 200, 300, 400, 510, 630, 770, 920, 1080, 1270, 1480, 1720, 2000, 2320, 2700, 3150,
        3700, 4400, 5300, 6400, 7700, 9500, 12000, 15500, 24500,
    ];
    static ReadOnlySpan<byte> RunLengths => [2, 3, 4, 5, 6, 8, 9, 10, 11, 12, 13, 14, 15, 16, 32, 64];

    readonly int _channels, _len, _overlap, _bandCount;
    readonly int[] _bands = new int[26];
    readonly float[] _quant = new float[96], _coeffs, _out, _previous, _cos, _sin;
    readonly float _root;
    readonly int[] _reversed;
    short[] _pcm = [];
    bool _first = true;

    /// <summary>Samples per block and channel.</summary>
    public int BlockSamples => (_len - _overlap) / _channels;

    public BinkAudio(int rate, int channels)
    {
        _channels = channels;
        int bits = (rate < 22050 ? 9 : rate < 44100 ? 10 : 11) + (channels == 2 ? 1 : 0); // stereo is interleaved before the transform
        _len = 1 << bits;
        _overlap = _len / 16;
        _root = (float)(2 / (Math.Sqrt(_len) * 32768));
        for (int i = 0; i < 96; i++) _quant[i] = MathF.Exp(i * 0.15289164787221953823f) * _root;
        int half = (rate * channels + 1) / 2;
        for (_bandCount = 1; _bandCount < 25 && half > CriticalFreqs[_bandCount - 1]; _bandCount++) { }
        _bands[0] = 2;
        for (int i = 1; i < _bandCount; i++) _bands[i] = (int)((long)CriticalFreqs[i - 1] * _len / half) & ~1;
        _bands[_bandCount] = _len;

        _coeffs = new float[_len + 2];
        _out = new float[_len];
        _previous = new float[_overlap];
        _cos = new float[_len / 2];
        _sin = new float[_len / 2];
        for (int i = 0; i < _len / 2; i++) (_sin[i], _cos[i]) = ((float, float))Math.SinCos(2 * Math.PI * i / _len);
        _reversed = new int[_len / 2];
        for (int i = 1; i < _len / 2; i++) _reversed[i] = _reversed[i >> 1] >> 1 | (i & 1) << bits - 2;
    }

    /// <summary>Interleaved samples of one packet; the span is valid until the next call.</summary>
    public ReadOnlySpan<short> Decode(ReadOnlySpan<byte> packet)
    {
        var b = new BitReader(packet);
        b.Skip(32); // decoded size
        int n = 0, count = _len - _overlap;
        while (b.Left > 0)
        {
            DecodeBlock(ref b);
            b.Align32();
            if (_pcm.Length < n + count) Array.Resize(ref _pcm, n + count);
            for (int i = 0; i < count; i++) _pcm[n + i] = (short)Math.Clamp(MathF.Round(_out[i] * 32768), -32768, 32767);
            n += count;
        }
        return _pcm.AsSpan(0, n);
    }

    static float Float(ref BitReader b)
    {
        int power = b.Bits(5);
        float f = MathF.ScaleB(b.Bits(23), power - 23);
        return b.Bit() ? -f : f;
    }

    void DecodeBlock(ref BitReader b)
    {
        var c = _coeffs;
        c[0] = Float(ref b) * _root;
        c[1] = Float(ref b) * _root;
        Span<float> quant = stackalloc float[25];
        for (int n = 0; n < _bandCount; n++) quant[n] = _quant[Math.Min(b.Bits(8), 95)];

        int k = 0, i = 2;
        float q = quant[0];
        while (i < _len)
        {
            int end = Math.Min(i + 8 * (b.Bit() ? RunLengths[b.Bits(4)] : 1), _len), width = b.Bits(4);
            if (width == 0)
            {
                Array.Clear(c, i, end - i);
                i = end;
                while (_bands[k] < i) q = quant[k++];
                continue;
            }
            for (; i < end; i++)
            {
                if (_bands[k] == i) q = quant[k++];
                c[i] = q * b.Signed(width);
            }
        }

        InverseRdft();
        if (!_first)
            for (int n = 0; n < _overlap; n++) // linear cross-fade with the previous block
                _out[n] = (_previous[n] * (_overlap - n) + _out[n] * n) / _overlap;
        Array.Copy(_out, _len - _overlap, _previous, 0, _overlap);
        _first = false;
    }

    // Real signal from its half spectrum: _coeffs = re(0), re(N/2), then (re, -im) pairs. Half-size complex FFT, radix 2.
    void InverseRdft()
    {
        int n = _len / 2;
        float[] c = _coeffs, o = _out;
        float nyquist = c[1];
        for (int k = 0; k < n; k++)
        {
            float ar = c[2 * k], ai = k == 0 ? 0 : -c[2 * k + 1], br, bi; // b = conj(X[N/2 - k])
            if (k == 0) (br, bi) = (nyquist, 0); else (br, bi) = (c[2 * (n - k)], c[2 * (n - k) + 1]);
            float dr = ar - br, di = ai - bi, wr = _cos[k], wi = _sin[k];
            float tr = dr * wr - di * wi, ti = dr * wi + di * wr;
            int r = _reversed[k] * 2;
            o[r] = 0.5f * (ar + br - ti);
            o[r + 1] = 0.5f * (ai + bi + tr);
        }
        for (int half = 1; half < n; half *= 2)
        {
            int step = n / half; // index step in the size-N twiddle table
            for (int s = 0; s < n; s += half * 2)
                for (int j = 0; j < half; j++)
                {
                    int p = (s + j) * 2, r = p + half * 2;
                    float wr = _cos[j * step], wi = _sin[j * step];
                    float xr = o[r] * wr - o[r + 1] * wi, xi = o[r] * wi + o[r + 1] * wr;
                    o[r] = o[p] - xr; o[r + 1] = o[p + 1] - xi;
                    o[p] += xr; o[p + 1] += xi;
                }
        }
    }
}
