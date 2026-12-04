// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

/// <summary>Stereo audio from <see cref="AudioRenderer"/> and what the checks found.</summary>
public sealed class RenderedAudio
{
    public required short[] Left { get; init; }

    public required short[] Right { get; init; }

    public required MixStats Stats { get; init; }

    public double Seconds => Left.Length / (double)SDsp.SampleRate;

    /// <summary>Energy of the mono mix (L+R)/2 against the stereo energy, in dB (0 = nothing lost).</summary>
    public double MonoLossDb { get; init; }

    /// <summary>Peak of the output in dB relative to full scale.</summary>
    public double PeakDb { get; init; }

    public byte[] ToWav() =>
        WavFile.Write([.. new[] { Left, Right }.Select(c => c.Select(s => s / 32768f).ToArray())], SDsp.SampleRate);
}

/// <summary>
/// Renders songs and sound effects offline: the ARAM image the build uploads, the driver's
/// sequencer (<see cref="DriverSimulator"/>) and the S-DSP model (<see cref="SDsp"/>).
/// </summary>
public static class AudioRenderer
{
    /// <summary>The checks render at most this long.</summary>
    public const double MaxCheckSeconds = 180;

    /// <summary>Mono loss beyond this hints at opposite phases (uncorrelated stereo loses 3 dB).</summary>
    public const double MonoLossLimitDb = -4.5;

    /// <summary>The 64 KB ARAM as the engine leaves it: driver, uploads, and the song (if any) at the song address.</summary>
    public static byte[] AramImage(CompiledAudio audio, byte[]? song)
    {
        var ram = new byte[0x10000];
        foreach (var block in audio.DriverBlocks.Concat(audio.Uploads))
        {
            block.Data.CopyTo(ram, block.Address);
        }
        song?.CopyTo(ram, audio.Plan.SongAddress);
        return ram;
    }

    /// <summary>Song <paramref name="number"/> for <paramref name="seconds"/>.</summary>
    public static RenderedAudio RenderSong(CompiledAudio audio, int number, double seconds)
    {
        var dsp = new SDsp(AramImage(audio, audio.SongImages[number]));
        var driver = new DriverSimulator(dsp, audio.Plan);
        driver.Play();
        return Render(driver, dsp, seconds);
    }

    /// <summary>Sound effect <paramref name="number"/> for <paramref name="seconds"/> (no music).</summary>
    public static RenderedAudio RenderEffect(CompiledAudio audio, int number, double seconds)
    {
        var dsp = new SDsp(AramImage(audio, null));
        var driver = new DriverSimulator(dsp, audio.Plan);
        driver.PlayEffect(number);
        return Render(driver, dsp, seconds);
    }

    /// <summary>Runs a prepared driver and DSP for <paramref name="seconds"/> and measures the result.</summary>
    public static RenderedAudio Render(DriverSimulator driver, SDsp dsp, double seconds)
    {
        var count = (int)Math.Ceiling(seconds * SDsp.SampleRate);
        var left = new short[count];
        var right = new short[count];
        double energyL = 0, energyR = 0, energyMono = 0;
        var peak = 0;
        for (var i = 0; i < count; i++)
        {
            var (l, r) = driver.Step();
            left[i] = l;
            right[i] = r;
            energyL += (double)l * l;
            energyR += (double)r * r;
            var mono = (l + r) / 2.0;
            energyMono += mono * mono;
            peak = Math.Max(peak, Math.Max(Math.Abs((int)l), Math.Abs((int)r)));
        }
        var stereo = (energyL + energyR) / 2;
        return new RenderedAudio
        {
            Left = left,
            Right = right,
            Stats = dsp.Stats,
            MonoLossDb = stereo == 0 ? 0 : energyMono == 0 ? -120 : 10 * Math.Log10(energyMono / stereo),
            PeakDb = peak == 0 ? -120 : 20 * Math.Log10(peak / 32768.0),
        };
    }

    /// <summary>
    /// The build's checks for one song: renders the intro and one pass through the loop (plus
    /// a second for the release, at most <see cref="MaxCheckSeconds"/>) and reports clipping
    /// and losses in mono.
    /// </summary>
    public static IReadOnlyList<string> Check(CompiledAudio audio, int number, BuiltSong song)
    {
        var warnings = new List<string>();
        var echo = song.Song.Echo;
        if (echo.Delay > 0 && (echo.VolumeLeft < 0 || echo.VolumeRight < 0) && Math.Sign(echo.VolumeLeft) != Math.Sign(echo.VolumeRight))
        {
            warnings.Add($"{song.File}: the echo volumes have opposite signs ({echo.VolumeLeft}/{echo.VolumeRight}); the echo cancels out in mono.");
        }
        var rendered = RenderSong(audio, number, Math.Min(MaxCheckSeconds, song.Seconds + 1));
        var stats = rendered.Stats;
        if (stats.ClippedSamples > 0)
        {
            var at = stats.FirstClip / (double)SDsp.SampleRate;
            warnings.Add(Invariant($"{song.File}: the mix clips in {stats.ClippedSamples} samples (first at {(int)at / 60}:{at % 60:00.0}), ") +
                         Invariant($"up to {20 * Math.Log10(stats.Peak):0.0} dB over full scale; lower the track volumes (v) or the instruments' volumes."));
        }
        if (rendered.MonoLossDb < MonoLossLimitDb)
        {
            warnings.Add(Invariant($"{song.File}: {-rendered.MonoLossDb:0.0} dB are lost when left and right are mixed to mono (opposite phases)."));
        }
        return warnings;
    }
}
