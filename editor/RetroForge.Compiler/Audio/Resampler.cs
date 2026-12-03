// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Audio;

/// <summary>
/// Band-limited sample rate conversion: windowed sinc (Kaiser window,
/// 16 zero crossings per side). When the rate goes down, the cut-off follows the new
/// Nyquist frequency, so high tones do not fold back as aliases.
/// </summary>
public static class Resampler
{
    private const int ZeroCrossings = 16;
    private const double KaiserBeta = 8.6;
    private const double CutoffMargin = 0.97;               // a little below Nyquist for the transition band

    /// <summary>
    /// Samples of <paramref name="signal"/> at the input positions
    /// <c>start + k / ratio</c> for k = 0 .. count-1, where ratio = output rate / input rate.
    /// <paramref name="signal"/> may be asked for any index, also outside the source (silence,
    /// or the repeated loop).
    /// </summary>
    public static float[] Resample(Func<long, float> signal, double ratio, double start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ratio);
        var cutoff = Math.Min(1.0, ratio) * CutoffMargin;   // in cycles per input sample × 2
        var halfWidth = ZeroCrossings / cutoff;              // in input samples
        var output = new float[count];
        for (var k = 0; k < count; k++)
        {
            var t = start + k / ratio;
            var first = (long)Math.Ceiling(t - halfWidth);
            var last = (long)Math.Floor(t + halfWidth);
            double sum = 0, weights = 0;
            for (var i = first; i <= last; i++)
            {
                var d = t - i;
                var w = cutoff * Sinc(cutoff * d) * Kaiser(d / halfWidth);
                sum += w * signal(i);
                weights += w;
            }
            output[k] = (float)(weights == 0 ? 0 : sum / weights);   // normalized: no level change at DC
        }
        return output;
    }

    /// <summary>A whole sample at a new rate (silence outside the source).</summary>
    public static float[] Resample(float[] input, double ratio)
    {
        var count = (int)Math.Ceiling(input.Length * ratio - 1e-9);
        return Resample(i => i >= 0 && i < input.Length ? input[i] : 0f, ratio, 0, count);
    }

    private static double Sinc(double x) => x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    private const int WindowSteps = 4096;
    private static readonly double[] Window = [.. Enumerable.Range(0, WindowSteps + 2).Select(i =>
    {
        var x = Math.Min(1.0, (double)i / WindowSteps);
        return BesselI0(KaiserBeta * Math.Sqrt(1 - x * x)) / BesselI0(KaiserBeta);
    })];

    /// <summary>Kaiser window over -1 .. 1, from a table with linear interpolation.</summary>
    private static double Kaiser(double x)
    {
        var position = Math.Abs(x) * WindowSteps;
        if (position >= WindowSteps)
        {
            return 0;
        }
        var index = (int)position;
        var fraction = position - index;
        return Window[index] + (Window[index + 1] - Window[index]) * fraction;
    }

    private static double BesselI0(double x)
    {
        double sum = 1, term = 1, half = x / 2;
        for (var k = 1; k < 50; k++)
        {
            term *= half / k;
            var square = term * term;
            sum += square;
            if (square < sum * 1e-12)
            {
                break;
            }
        }
        return sum;
    }
}
