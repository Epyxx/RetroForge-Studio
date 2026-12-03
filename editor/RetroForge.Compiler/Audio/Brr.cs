// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Audio;

/// <summary>
/// A sample in the S-DSP's BRR format (Book I, chapter 3-2): blocks of 9 bytes, a header
/// (range in bits 4-7, filter in bits 2-3, loop flag bit 1, end flag bit 0) and 16 signed
/// 4-bit values, high nibble first.
/// </summary>
public sealed class BrrSample
{
    public const int BlockSize = 9;
    public const int SamplesPerBlock = 16;
    public const byte EndFlag = 0x01;
    public const byte LoopFlag = 0x02;

    public BrrSample(byte[] data, int? loopBlock)
    {
        if (data.Length == 0 || data.Length % BlockSize != 0)
        {
            throw new ArgumentException("BRR data must consist of whole 9-byte blocks.", nameof(data));
        }
        if (loopBlock is { } l && (l < 0 || l >= data.Length / BlockSize))
        {
            throw new ArgumentOutOfRangeException(nameof(loopBlock));
        }
        Data = data;
        LoopBlock = loopBlock;
    }

    public byte[] Data { get; }

    /// <summary>The block the sample continues with after its end block, or null if it stops.</summary>
    public int? LoopBlock { get; }

    public int BlockCount => Data.Length / BlockSize;

    public int SampleCount => BlockCount * SamplesPerBlock;

    /// <summary>Byte offset of the loop start (the sample directory's second address).</summary>
    public int LoopOffset => (LoopBlock ?? 0) * BlockSize;

    public int Filter(int block) => (Data[block * BlockSize] >> 2) & 3;

    public int Range(int block) => Data[block * BlockSize] >> 4;
}

/// <summary>
/// BRR decoding with the S-DSP's integer arithmetic (the decoder of hardware-accurate
/// emulators, checked against Mesen 2 by a headless test). Filters predict from the last two
/// outputs: 1 = 15/16·p1, 2 = 61/32·p1 − 15/16·p2, 3 = 115/64·p1 − 13/16·p2.
/// Outputs are 16-bit values with bit 0 clear; sums are clamped to 16 bits before doubling,
/// so a predicted value beyond ±16383 wraps around (the encoder avoids that).
/// </summary>
public static class BrrDecoder
{
    /// <summary>One output from a 4-bit value; <paramref name="p1"/>/<paramref name="p2"/> are the last two outputs.</summary>
    public static int Step(int nibble, int range, int filter, int p1, int p2) =>
        Finish(Prediction(filter, p1, p2) + Scale(nibble, range));

    /// <summary>The filter's part of the next value (before clamping, in the 15-bit domain).</summary>
    public static int Prediction(int filter, int p1, int p2)
    {
        var half2 = p2 >> 1;
        return filter switch
        {
            0 => 0,
            1 => (p1 >> 1) + ((-p1) >> 5),
            2 => p1 - half2 + (half2 >> 4) + ((p1 * -3) >> 6),
            _ => p1 - half2 + ((p1 * -13) >> 7) + ((half2 * 3) >> 4),
        };
    }

    /// <summary>The 4-bit value shifted by the range (ranges 13-15 give -2048 or 0).</summary>
    public static int Scale(int nibble, int range)
    {
        var s = (nibble << range) >> 1;
        return range >= 13 ? (s < 0 ? -2048 : 0) : s;
    }

    /// <summary>Clamp to 16 bits, then double into a 16-bit value (wrapping above ±16383).</summary>
    public static int Finish(int s) => (short)(Math.Clamp(s, short.MinValue, short.MaxValue) * 2);

    /// <summary>
    /// The first <paramref name="count"/> outputs when the sample plays from the start: after
    /// the end block it continues at the loop block, or stops (the rest stays 0).
    /// </summary>
    public static short[] Decode(BrrSample sample, int? count = null)
    {
        var output = new short[count ?? sample.SampleCount];
        int p1 = 0, p2 = 0, block = 0, n = 0;
        while (n < output.Length)
        {
            var offset = block * BrrSample.BlockSize;
            var header = sample.Data[offset];
            int range = header >> 4, filter = (header >> 2) & 3;
            for (var i = 0; i < BrrSample.SamplesPerBlock && n < output.Length; i++)
            {
                var b = sample.Data[offset + 1 + i / 2];
                var nibble = (i & 1) == 0 ? (sbyte)b >> 4 : (sbyte)(b << 4) >> 4;
                var s = Step(nibble, range, filter, p1, p2);
                output[n++] = (short)s;
                p2 = p1;
                p1 = s;
            }
            if ((header & BrrSample.EndFlag) == 0)
            {
                block++;
            }
            else if ((header & BrrSample.LoopFlag) != 0 && sample.LoopBlock is { } loop)
            {
                block = loop;
            }
            else
            {
                break;
            }
        }
        return output;
    }
}

/// <summary>
/// BRR encoder: for each block of 16 samples it tries every filter (0-3)
/// and range (0-12), picks every 4-bit value by simulating the hardware decoder, and keeps the
/// combination with the smallest squared error. The first block and the loop block use filter 0,
/// so they do not depend on samples before them: the sound starts cleanly after key-on and
/// every pass through the loop decodes to the same values.
/// </summary>
public static class BrrEncoder
{
    /// <summary>
    /// Encodes 16-bit samples. A loop must start on a multiple of 16 and run to the end, which
    /// must then also be a multiple of 16. A sample without a loop is padded with silence and
    /// gets an extra silent end block, because the S-DSP mutes a voice as soon as it reaches
    /// an end block without the loop flag.
    /// </summary>
    public static BrrSample Encode(ReadOnlySpan<short> pcm, int? loopStart = null)
    {
        if (pcm.IsEmpty)
        {
            throw new ArgumentException("A sample needs at least one value.", nameof(pcm));
        }
        if (loopStart is { } ls && (ls < 0 || ls % BrrSample.SamplesPerBlock != 0 || ls >= pcm.Length || pcm.Length % BrrSample.SamplesPerBlock != 0))
        {
            throw new ArgumentException("A loop must start on a multiple of 16 samples, and the sample length must be a multiple of 16.", nameof(loopStart));
        }
        var blocks = (pcm.Length + BrrSample.SamplesPerBlock - 1) / BrrSample.SamplesPerBlock;
        var extra = loopStart is null ? 1 : 0;
        var data = new byte[(blocks + extra) * BrrSample.BlockSize];
        var loopBlock = loopStart / BrrSample.SamplesPerBlock;
        Span<short> target = stackalloc short[BrrSample.SamplesPerBlock];
        Span<byte> best = stackalloc byte[BrrSample.BlockSize];
        Span<byte> trial = stackalloc byte[BrrSample.BlockSize];
        int p1 = 0, p2 = 0;
        for (var block = 0; block < blocks; block++)
        {
            target.Clear();
            var start = block * BrrSample.SamplesPerBlock;
            pcm.Slice(start, Math.Min(BrrSample.SamplesPerBlock, pcm.Length - start)).CopyTo(target);
            var maxFilter = block == 0 || block == loopBlock ? 0 : 3;
            var bestError = long.MaxValue;
            int bestP1 = 0, bestP2 = 0;
            for (var filter = 0; filter <= maxFilter; filter++)
            {
                for (var range = 0; range <= 12; range++)
                {
                    var (error, q1, q2) = TryBlock(target, filter, range, p1, p2, trial, bestError);
                    if (error < bestError)
                    {
                        bestError = error;
                        (bestP1, bestP2) = (q1, q2);
                        trial.CopyTo(best);
                    }
                }
            }
            best.CopyTo(data.AsSpan(block * BrrSample.BlockSize));
            (p1, p2) = (bestP1, bestP2);
        }
        if (extra == 1)
        {
            data[blocks * BrrSample.BlockSize] = BrrSample.EndFlag;   // silent end block: range 0, filter 0, all zero
        }
        else
        {
            data[(blocks - 1) * BrrSample.BlockSize] |= BrrSample.EndFlag | BrrSample.LoopFlag;
        }
        return new BrrSample(data, loopBlock);
    }

    /// <summary>Squared error of one block with a fixed filter and range; stops early above <paramref name="limit"/>.</summary>
    private static (long Error, int P1, int P2) TryBlock(ReadOnlySpan<short> target, int filter, int range, int p1, int p2, Span<byte> block, long limit)
    {
        block.Clear();
        block[0] = (byte)(range << 4 | filter << 2);
        long error = 0;
        var step = 1 << range;                              // change of 2 × (nibble << range >> 1) per nibble step
        for (var i = 0; i < BrrSample.SamplesPerBlock; i++)
        {
            var prediction = BrrDecoder.Prediction(filter, p1, p2);
            var guess = (int)Math.Round((target[i] - 2.0 * prediction) / step);
            int bestNibble = 0, bestOut = 0;
            var bestDiff = long.MaxValue;
            for (var nibble = Math.Clamp(guess - 1, -8, 7); nibble <= Math.Clamp(guess + 1, -8, 7); nibble++)
            {
                var output = BrrDecoder.Finish(prediction + BrrDecoder.Scale(nibble, range));
                long diff = output - target[i];
                diff *= diff;
                if (diff < bestDiff)
                {
                    (bestDiff, bestNibble, bestOut) = (diff, nibble, output);
                }
            }
            error += bestDiff;
            if (error >= limit)
            {
                return (long.MaxValue, 0, 0);
            }
            block[1 + i / 2] |= (byte)((i & 1) == 0 ? (bestNibble & 0xF) << 4 : bestNibble & 0xF);
            p2 = p1;
            p1 = bestOut;
        }
        return (error, p1, p2);
    }
}
