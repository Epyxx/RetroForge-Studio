// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

/// <summary>How a sound file becomes a BRR sample.</summary>
public sealed record SampleOptions
{
    /// <summary>Target rate in Hz; null keeps the file's rate up to 32000 Hz (the S-DSP's output rate).</summary>
    public int? SampleRate { get; init; }

    /// <summary>Loop in the file's sample frames; null uses the file's own loop (see <see cref="UseFileLoop"/>).</summary>
    public SampleLoop? Loop { get; init; }

    /// <summary>Use the loop of the WAV file's "smpl" chunk when <see cref="Loop"/> is not set.</summary>
    public bool UseFileLoop { get; init; } = true;

    /// <summary>
    /// Move loop points to the nearest rising zero crossings (within 10 ms) and end a sample
    /// without a loop at its last zero crossing, so playback does not click (Book I 3-9 #8).
    /// </summary>
    public bool SnapToZeroCrossings { get; init; } = true;

    public double FadeInMs { get; init; }

    /// <summary>Fade at the end; ignored for looping samples.</summary>
    public double FadeOutMs { get; init; }

    /// <summary>Linear gain applied before everything else.</summary>
    public double Gain { get; init; } = 1.0;

    /// <summary>Scale the peak to 97 % of full scale (after <see cref="Gain"/>).</summary>
    public bool Normalize { get; init; }
}

public enum SampleQuality
{
    Poor,
    Acceptable,
    Good,
}

/// <summary>A remark of the conversion; warnings appear in the build log and the encoder report.</summary>
public sealed record SampleNote(bool IsWarning, string Text)
{
    public override string ToString() => (IsWarning ? "warning: " : "") + Text;
}

/// <summary>The result of <see cref="SampleConverter"/>: BRR data and what it sounds like.</summary>
public sealed class ConvertedSample
{
    public required BrrSample Brr { get; init; }

    /// <summary>Exact rate of the BRR data (the loop alignment may change it slightly); instruments tune with it.</summary>
    public required double SampleRate { get; init; }

    /// <summary>The 16-bit samples the encoder aimed at (rate converted, block aligned).</summary>
    public required short[] Pcm { get; init; }

    /// <summary>The BRR data decoded again, same length as <see cref="Pcm"/>.</summary>
    public required short[] Decoded { get; init; }

    /// <summary>The loop in BRR samples (multiples of 16), or null.</summary>
    public SampleLoop? Loop { get; init; }

    /// <summary>Signal-to-noise ratio of <see cref="Decoded"/> against <see cref="Pcm"/> in dB (capped at 120).</summary>
    public required double SnrDb { get; init; }

    /// <summary>Largest difference between <see cref="Decoded"/> and <see cref="Pcm"/> (16-bit units).</summary>
    public required int PeakError { get; init; }

    public required IReadOnlyList<SampleNote> Notes { get; init; }

    public SampleQuality Quality => SnrDb >= SampleConverter.GoodSnrDb ? SampleQuality.Good
        : SnrDb >= SampleConverter.AcceptableSnrDb ? SampleQuality.Acceptable
        : SampleQuality.Poor;

    /// <summary>How many blocks use filter 0, 1, 2 and 3.</summary>
    public int[] FilterUsage()
    {
        var usage = new int[4];
        for (var b = 0; b < Brr.BlockCount; b++)
        {
            usage[Brr.Filter(b)]++;
        }
        return usage;
    }
}

/// <summary>
/// Turns audio into a BRR sample: gain, zero-crossing snapping, fades,
/// band-limited rate conversion, loop alignment to whole BRR blocks, encoding, and a quality
/// score from decoding the result again.
/// </summary>
/// <remarks>
/// A BRR loop starts on a block boundary and has a length of whole blocks (16 samples). The
/// converter adjusts the rate so the loop length becomes a multiple of 16 (the instrument's
/// tuning uses the exact resulting <see cref="ConvertedSample.SampleRate"/>) and puts silence
/// before the start so the loop start falls on a block boundary. The loop is converted from
/// the repeated loop, so it joins without a seam.
/// </remarks>
public static class SampleConverter
{
    public const int MaxSampleRate = 32000;
    public const double GoodSnrDb = 30;
    public const double AcceptableSnrDb = 20;
    private const double NormalizePeak = 0.97;
    private const double SnapWindowSeconds = 0.010;

    public static ConvertedSample Convert(WavAudio audio, SampleOptions? options = null)
    {
        options ??= new SampleOptions();
        var loop = options.Loop ?? (options.UseFileLoop ? audio.Loop : null);
        return Convert(audio.Mono(), audio.SampleRate, loop, options);
    }

    /// <exception cref="ArgumentException">The audio is empty or the loop lies outside it.</exception>
    public static ConvertedSample Convert(float[] source, int sourceRate, SampleLoop? loop, SampleOptions? options = null)
    {
        options ??= new SampleOptions();
        if (source.Length == 0)
        {
            throw new ArgumentException("The sound has no samples.", nameof(source));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceRate);
        if (loop is { } given && (given.Start < 0 || given.End > source.Length || given.Length < 1))
        {
            throw new ArgumentException(Invariant($"The loop {given} lies outside the sound (0..{source.Length})."), nameof(loop));
        }
        var notes = new List<SampleNote>();
        var x = Level(source, options, notes);
        var snap = Math.Max(16, (int)(sourceRate * SnapWindowSeconds));

        if (loop is { } l && options.SnapToZeroCrossings)
        {
            var snapped = SnapLoop(x, l, snap);
            if (snapped != l)
            {
                notes.Add(new SampleNote(false, Invariant($"Loop moved to zero crossings: {l} → {snapped}.")));
            }
            loop = snapped;
        }
        if (loop is null && options.SnapToZeroCrossings)
        {
            var end = LastZeroCrossing(x, snap);
            if (end < x.Length)
            {
                notes.Add(new SampleNote(false, Invariant($"End moved to the last zero crossing ({x.Length - end} samples cut).")));
                x = x[..end];
            }
        }
        if (loop is not null)
        {
            x = x[..loop.Value.End];                        // nothing after the loop end is ever played
        }
        Fade(x, loop, options, sourceRate, notes);

        var targetRate = (double)(options.SampleRate ?? Math.Min(sourceRate, MaxSampleRate));
        if (targetRate > MaxSampleRate)
        {
            notes.Add(new SampleNote(true, Invariant($"{targetRate} Hz is above the S-DSP's 32000 Hz output rate: the extra detail only costs memory.")));
        }
        var (pcmFloat, rate, brrLoop) = loop is { } lp ? ResampleLooped(x, sourceRate, targetRate, lp, notes) : ResampleOneShot(x, sourceRate, targetRate);

        var pcm = new short[pcmFloat.Length];
        for (var i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (short)Math.Clamp(Math.Round(pcmFloat[i] * 32767.0), short.MinValue, short.MaxValue);
        }
        if (brrLoop is null && Math.Abs((int)pcm[0]) > 327)
        {
            notes.Add(new SampleNote(true, Invariant($"The sound starts at {Math.Abs((int)pcm[0]) * 100 / 32768} % level, so it may click: use a short fade in.")));
        }

        var brr = BrrEncoder.Encode(pcm, brrLoop?.Start);
        var decoded = BrrDecoder.Decode(brr, pcm.Length);
        double signal = 0, noise = 0;
        var peak = 0;
        for (var i = 0; i < pcm.Length; i++)
        {
            signal += (double)pcm[i] * pcm[i];
            var e = decoded[i] - pcm[i];
            noise += (double)e * e;
            peak = Math.Max(peak, Math.Abs(e));
        }
        var snr = noise == 0 ? 120 : signal == 0 ? 0 : Math.Min(120, 10 * Math.Log10(signal / noise));
        var result = new ConvertedSample
        {
            Brr = brr,
            SampleRate = rate,
            Pcm = pcm,
            Decoded = decoded,
            Loop = brrLoop,
            SnrDb = snr,
            PeakError = peak,
            Notes = notes,
        };
        if (result.Quality == SampleQuality.Poor && signal > 0)
        {
            notes.Add(new SampleNote(true, Invariant($"The BRR compression is audible (signal-to-noise {snr:0.0} dB, below {AcceptableSnrDb} dB): lower the volume of loud peaks or use a simpler sound.")));
        }
        notes.Add(new SampleNote(false, Invariant($"{brr.Data.Length} bytes, {brr.BlockCount} blocks at {rate:0.##} Hz, signal-to-noise {snr:0.0} dB.")));
        return result;
    }

    /// <summary>Gain, normalization and the clipping check.</summary>
    private static float[] Level(float[] source, SampleOptions options, List<SampleNote> notes)
    {
        var x = new float[source.Length];
        var peak = 0.0;
        for (var i = 0; i < x.Length; i++)
        {
            x[i] = (float)(source[i] * options.Gain);
            peak = Math.Max(peak, Math.Abs(x[i]));
        }
        if (options.Normalize && peak > 0)
        {
            var scale = NormalizePeak / peak;
            for (var i = 0; i < x.Length; i++)
            {
                x[i] = (float)(x[i] * scale);
            }
            peak = NormalizePeak;
        }
        var run = 0;
        var clipped = false;
        foreach (var v in x)
        {
            run = Math.Abs(v) >= 0.999f ? run + 1 : 0;
            clipped |= run >= 3;
        }
        if (peak > 1.0)
        {
            notes.Add(new SampleNote(true, Invariant($"The gain drives the sound {20 * Math.Log10(peak):0.0} dB over full scale: it will clip.")));
        }
        else if (clipped)
        {
            notes.Add(new SampleNote(true, "The sound is clipped (several samples in a row at full scale)."));
        }
        return x;
    }

    /// <summary>Moves both loop points to the nearest rising zero crossings within <paramref name="window"/> samples.</summary>
    public static SampleLoop SnapLoop(float[] x, SampleLoop loop, int window)
    {
        bool Rising(int i) => i > 0 && i < x.Length && x[i - 1] < 0 && x[i] >= 0;
        var start = Nearest(loop.Start, window, 1, x.Length - 1, Rising) ?? loop.Start;
        // the loop end is exclusive: the sample after the loop must be a rising crossing, like the start
        var end = Nearest(loop.End, window, start + 1, x.Length, i => i == x.Length ? x[i - 1] < 0 && x[start] >= 0 : Rising(i)) ?? loop.End;
        return end - start >= 1 ? new SampleLoop(start, end) : loop;
    }

    private static int? Nearest(int position, int window, int min, int max, Func<int, bool> accept)
    {
        for (var d = 0; d <= window; d++)
        {
            if (position - d >= min && position - d <= max && accept(position - d))
            {
                return position - d;
            }
            if (position + d >= min && position + d <= max && accept(position + d))
            {
                return position + d;
            }
        }
        return null;
    }

    /// <summary>The length that ends at the last zero crossing within the last <paramref name="window"/> samples.</summary>
    private static int LastZeroCrossing(float[] x, int window)
    {
        for (var i = x.Length - 1; i >= Math.Max(1, x.Length - window); i--)
        {
            if (x[i] == 0 || (x[i - 1] < 0) != (x[i] < 0))
            {
                return x[i] == 0 ? i + 1 : i;
            }
        }
        return x.Length;
    }

    private static void Fade(float[] x, SampleLoop? loop, SampleOptions options, int rate, List<SampleNote> notes)
    {
        var fadeIn = Math.Min(x.Length, (int)(options.FadeInMs * rate / 1000));
        if (loop is { } l && fadeIn > l.Start)
        {
            fadeIn = l.Start;                               // a fade inside the loop would repeat
            notes.Add(new SampleNote(true, "The fade in is shortened to end at the loop start."));
        }
        for (var i = 0; i < fadeIn; i++)
        {
            x[i] *= (float)i / fadeIn;
        }
        var fadeOut = Math.Min(x.Length, (int)(options.FadeOutMs * rate / 1000));
        if (fadeOut > 0 && loop is not null)
        {
            notes.Add(new SampleNote(true, "A looping sound has no end: the fade out is ignored."));
            return;
        }
        for (var i = 0; i < fadeOut; i++)
        {
            x[x.Length - 1 - i] *= (float)i / fadeOut;
        }
    }

    private static (float[] Pcm, double Rate, SampleLoop? Loop) ResampleOneShot(float[] x, int sourceRate, double targetRate)
    {
        var ratio = targetRate / sourceRate;
        var samples = ratio == 1 ? x : Resampler.Resample(x, ratio);
        var padded = new float[AlignUp(samples.Length)];
        samples.CopyTo(padded, 0);
        return (padded, sourceRate * ratio, null);
    }

    private static (float[] Pcm, double Rate, SampleLoop? Loop) ResampleLooped(float[] x, int sourceRate, double targetRate, SampleLoop loop, List<SampleNote> notes)
    {
        var length = loop.Length;
        var wanted = length * targetRate / sourceRate;
        var loopOut = Math.Max(BrrSample.SamplesPerBlock, (int)Math.Round(wanted / BrrSample.SamplesPerBlock) * BrrSample.SamplesPerBlock);
        var ratio = (double)loopOut / length;
        var natural = (int)Math.Ceiling(loop.Start * ratio);
        var preOut = AlignUp(natural);
        if (Math.Abs(ratio * sourceRate / targetRate - 1) > 0.001)
        {
            notes.Add(new SampleNote(false, Invariant($"Rate set to {sourceRate * ratio:0.##} Hz so the loop has whole BRR blocks ({loopOut} samples).")));
        }
        if (preOut > natural)
        {
            notes.Add(new SampleNote(false, Invariant($"{preOut - natural} silent samples put in front so the loop starts on a block.")));
        }

        float[] pre, body;
        if (loopOut == length && preOut == loop.Start)
        {
            pre = x[..loop.Start];                          // already aligned: no conversion
            body = x[loop.Start..loop.End];
        }
        else
        {
            // before the loop: the sound as it plays (silence before, then the repeated loop)
            float Played(long i) => i < 0 ? 0 : i < loop.End ? x[i] : x[loop.Start + (i - loop.Start) % length];
            // the loop itself: periodic on both sides, so its end joins its start
            float Periodic(long i) => x[loop.Start + (int)(((i - loop.Start) % length + length) % length)];
            pre = Resampler.Resample(Played, ratio, loop.Start - preOut / ratio, preOut);
            body = Resampler.Resample(Periodic, ratio, loop.Start, loopOut);
        }
        return ([.. pre, .. body], sourceRate * ratio, new SampleLoop(preOut, preOut + loopOut));
    }

    private static int AlignUp(int n) => (n + BrrSample.SamplesPerBlock - 1) / BrrSample.SamplesPerBlock * BrrSample.SamplesPerBlock;
}
