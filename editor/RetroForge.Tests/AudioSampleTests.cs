// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using RetroForge.Compiler.Audio;

namespace RetroForge.Tests;

/// <summary>WAV import, rate conversion, BRR encoder/decoder and sample conversion.</summary>
public sealed class AudioSampleTests
{
    private static float[] Sine(int count, double frequency, int rate, double amplitude = 0.8, double phase = 0) =>
        [.. Enumerable.Range(0, count).Select(i => (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / rate + phase)))];

    private static double SnrDb(ReadOnlySpan<short> reference, ReadOnlySpan<short> actual)
    {
        double signal = 0, noise = 0;
        for (var i = 0; i < reference.Length; i++)
        {
            signal += (double)reference[i] * reference[i];
            noise += (double)(actual[i] - reference[i]) * (actual[i] - reference[i]);
        }
        return noise == 0 ? double.PositiveInfinity : 10 * Math.Log10(signal / noise);
    }

    private static short[] Pcm(float[] x) => [.. x.Select(v => (short)Math.Round(v * 32767))];

    // --- WAV ---

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void Wav_files_round_trip_in_every_integer_depth(int bits)
    {
        var left = Sine(500, 441, 22050);
        var right = Sine(500, 441, 22050, 0.5);
        var bytes = WavFile.Write([left, right], 22050, bits, new SampleLoop(100, 400), unityNote: 69);

        var wav = WavFile.Read(bytes);

        Assert.Equal(22050, wav.SampleRate);
        Assert.Equal(bits, wav.BitsPerSample);
        Assert.False(wav.IsFloat);
        Assert.Equal(2, wav.Channels.Count);
        Assert.Equal(500, wav.FrameCount);
        Assert.Equal(new SampleLoop(100, 400), wav.Loop);
        Assert.Equal(69, wav.UnityNote);
        var tolerance = 1.5 / Math.Pow(2, bits - 1);
        Assert.All(Enumerable.Range(0, 500), i => Assert.InRange(wav.Channels[0][i] - left[i], -tolerance, tolerance));
        var mono = wav.Mono();
        Assert.InRange(mono[123] - (left[123] + right[123]) / 2, -tolerance, tolerance);
    }

    [Fact]
    public void Float_extensible_wav_files_and_odd_chunks_are_read()
    {
        var samples = new[] { 0.25f, -0.5f, 1.0f };
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8);
        w.Write(0);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(40);
        w.Write((ushort)0xFFFE);                            // WAVE_FORMAT_EXTENSIBLE
        w.Write((ushort)1);
        w.Write(48000);
        w.Write(48000 * 4);
        w.Write((ushort)4);
        w.Write((ushort)32);
        w.Write((ushort)22);                                // extension size
        w.Write((ushort)32);                                // valid bits
        w.Write(4);                                         // channel mask
        w.Write(new byte[] { 3, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71 });   // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
        w.Write("LIST"u8);
        w.Write(3);                                         // odd size: one pad byte follows
        w.Write("abc"u8);
        w.Write((byte)0);
        w.Write("data"u8);
        w.Write(samples.Length * 4);
        foreach (var s in samples)
        {
            w.Write(s);
        }

        var wav = WavFile.Read(stream.ToArray());

        Assert.True(wav.IsFloat);
        Assert.Equal(48000, wav.SampleRate);
        Assert.Equal(samples, wav.Channels[0]);
        Assert.Null(wav.Loop);
    }

    [Theory]
    [InlineData("not RIFF", "not a WAV file")]
    [InlineData("adpcm", "compressed")]
    [InlineData("12 bit", "12-bit PCM")]
    [InlineData("no data", "no sample data")]
    public void Unsupported_wav_files_name_the_problem(string kind, string message)
    {
        var bytes = WavFile.Write([new float[10]], 8000, 16);
        switch (kind)
        {
            case "not RIFF":
                bytes[0] = (byte)'X';
                break;
            case "adpcm":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 2);
                break;
            case "12 bit":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 12);
                break;
            default:
                bytes = bytes[..36];
                break;
        }

        var error = Assert.Throws<InvalidDataException>(() => WavFile.Read(bytes));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    // --- rate conversion ---

    [Fact]
    public void Resampling_keeps_tones_and_removes_what_the_new_rate_cannot_hold()
    {
        var tone = Resampler.Resample(Sine(44100, 1000, 44100), 32000.0 / 44100);
        var ideal = Sine(tone.Length, 1000, 32000);
        var error = Enumerable.Range(1000, tone.Length - 2000).Max(i => Math.Abs(tone[i] - ideal[i]));
        Assert.Equal(32000, tone.Length);
        Assert.True(error < 0.002, $"1 kHz tone error {error}");

        var high = Resampler.Resample(Sine(44100, 12000, 44100), 16000.0 / 44100);   // above the new Nyquist (8 kHz)
        var rms = Math.Sqrt(high[1000..^1000].Average(v => (double)v * v));
        Assert.True(rms < 0.001, $"12 kHz tone leaks as an alias: rms {rms}");
    }

    // --- BRR ---

    [Fact]
    public void The_decoder_uses_the_hardware_arithmetic()
    {
        Assert.Equal(28672, BrrDecoder.Step(7, 12, 0, 0, 0));
        Assert.Equal(-32768, BrrDecoder.Step(-8, 12, 0, 0, 0));
        Assert.Equal(-4096, BrrDecoder.Step(-1, 13, 0, 0, 0));          // ranges 13-15: -2048 or 0
        Assert.Equal(0, BrrDecoder.Step(7, 15, 0, 0, 0));
        Assert.Equal(-4, BrrDecoder.Step(-3, 0, 0, 0, 0));               // range 0: -3 >> 1 = -2, doubled
        Assert.Equal(936, BrrDecoder.Step(0, 0, 1, 1000, 0));           // 15/16
        Assert.Equal(1342, BrrDecoder.Step(0, 0, 2, 1000, 600));        // 61/32, -15/16
        Assert.Equal(1308, BrrDecoder.Step(0, 0, 3, 1000, 600));        // 115/64, -13/16
        Assert.Equal(-25536, BrrDecoder.Finish(20000));                 // beyond 16383: wraps
        Assert.Equal(-2, BrrDecoder.Finish(40000));                     // clamped to 32767 first
    }

    [Fact]
    public void A_one_shot_sample_starts_with_filter_0_and_ends_with_a_silent_end_block()
    {
        var pcm = Pcm(Sine(100, 440, 32000));

        var brr = BrrEncoder.Encode(pcm);

        Assert.Equal(8, brr.BlockCount);                                 // 100 samples → 7 blocks + silent end block
        Assert.Null(brr.LoopBlock);
        Assert.Equal(0, brr.Filter(0));
        Assert.All(Enumerable.Range(0, 7), b => Assert.Equal(0, brr.Data[b * 9] & 3));
        Assert.Equal(new byte[] { BrrSample.EndFlag, 0, 0, 0, 0, 0, 0, 0, 0 }, brr.Data[^9..]);
        var decoded = BrrDecoder.Decode(brr);
        Assert.True(SnrDb(pcm, decoded.AsSpan(0, 100)) > 30);
        Assert.All(decoded[112..], v => Assert.Equal(0, v));             // the end block is silent
    }

    [Fact]
    public void A_looping_sample_repeats_exactly()
    {
        var pcm = Pcm(Sine(256, 32000.0 / 32, 32000).Concat(Sine(256, 32000.0 / 64, 32000)).ToArray());

        var brr = BrrEncoder.Encode(pcm, loopStart: 128);

        Assert.Equal(32, brr.BlockCount);
        Assert.Equal(8, brr.LoopBlock);
        Assert.Equal(8 * 9, brr.LoopOffset);
        Assert.Equal(0, brr.Filter(8));
        Assert.Equal(BrrSample.EndFlag | BrrSample.LoopFlag, brr.Data[31 * 9] & 3);
        Assert.All(Enumerable.Range(0, 31), b => Assert.Equal(0, brr.Data[b * 9] & 3));
        var decoded = BrrDecoder.Decode(brr, 512 + 384 * 2);
        Assert.Equal(decoded[128..512], decoded[512..896]);
        Assert.Equal(decoded[128..512], decoded[896..1280]);
        Assert.Throws<ArgumentException>(() => BrrEncoder.Encode(pcm, loopStart: 100));
    }

    [Fact]
    public void A_smooth_tone_uses_the_prediction_filters_and_sounds_clean()
    {
        var pcm = Pcm(Sine(32000, 440, 32000));

        var brr = BrrEncoder.Encode(pcm);
        var snr = SnrDb(pcm, BrrDecoder.Decode(brr, pcm.Length));

        Assert.True(snr > 40, $"SNR {snr:0.0} dB");
        Assert.True(Enumerable.Range(0, brr.BlockCount).Count(b => brr.Filter(b) >= 2) > brr.BlockCount / 2);
    }

    [Fact]
    public void Loud_edges_never_wrap_around()
    {
        // a full-scale square wave: overshooting filter predictions would wrap to the other sign
        var pcm = Enumerable.Range(0, 4096).Select(i => (short)(i / 37 % 2 == 0 ? 32767 : -32768)).ToArray();

        var decoded = BrrDecoder.Decode(BrrEncoder.Encode(pcm), pcm.Length);

        Assert.All(Enumerable.Range(0, pcm.Length), i => Assert.True(Math.Sign(decoded[i]) == Math.Sign(pcm[i]) || Math.Abs(decoded[i] - pcm[i]) < 8192,
            $"sample {i}: {pcm[i]} decoded as {decoded[i]}"));
        Assert.True(SnrDb(pcm, decoded) > 20);
    }

    // --- conversion ---

    [Fact]
    public void Loops_are_aligned_to_whole_blocks_by_adjusting_the_rate()
    {
        // one period of 100 samples, looped, after 50 samples of attack
        var source = Sine(50, 320, 32000).Concat(Sine(100, 320, 32000)).ToArray();

        var sample = SampleConverter.Convert(source, 32000, new SampleLoop(50, 150), new SampleOptions { SnapToZeroCrossings = false });

        Assert.Equal(new SampleLoop(48, 144), sample.Loop);                // 100 → 96 samples, rate × 0.96
        Assert.Equal(30720, sample.SampleRate, 6);
        Assert.Equal(3, sample.Brr.LoopBlock);
        Assert.Equal(144, sample.Pcm.Length);
        Assert.Equal(SampleQuality.Good, sample.Quality);
        Assert.Contains(sample.Notes, n => n.Text.Contains("30720 Hz", StringComparison.Ordinal));
        // the loop joins without a seam: its last value continues into its first like inside the loop
        var loop = sample.Pcm[48..144];
        var jump = Math.Abs(loop[0] - loop[^1]);
        var typical = Enumerable.Range(1, loop.Length - 1).Max(i => Math.Abs(loop[i] - loop[i - 1]));
        Assert.True(jump <= typical * 1.05, $"seam {jump} vs. steps up to {typical}");
    }

    [Fact]
    public void Loop_points_snap_to_rising_zero_crossings()
    {
        var source = Sine(2000, 400, 32000, phase: 0.01);                 // period 80 samples, rising crossings at 80, 160, ...

        var sample = SampleConverter.Convert(source, 32000, new SampleLoop(805, 1278));

        Assert.Contains(sample.Notes, n => n.Text.Contains("805..1278 → 800..1280", StringComparison.Ordinal));
        Assert.Equal(new SampleLoop(800, 1280), sample.Loop);              // 480 samples: already whole blocks
        Assert.Equal(32000, sample.SampleRate);
        Assert.True(sample.SnrDb > 35, $"SNR {sample.SnrDb:0.0} dB");
    }

    [Fact]
    public void One_shots_end_at_a_zero_crossing_and_can_fade()
    {
        var source = Sine(1000, 400, 32000, phase: 0.3);

        var plain = SampleConverter.Convert(source, 32000, null);
        var faded = SampleConverter.Convert(source, 32000, null, new SampleOptions { FadeInMs = 2, FadeOutMs = 5 });

        Assert.Contains(plain.Notes, n => n.Text.StartsWith("End moved to the last zero crossing", StringComparison.Ordinal));
        Assert.Contains(plain.Notes, n => n.IsWarning && n.Text.Contains("may click", StringComparison.Ordinal));
        Assert.Equal(0, faded.Pcm[0]);
        Assert.DoesNotContain(faded.Notes, n => n.IsWarning);
        var last = Array.FindLastIndex(faded.Pcm, v => v != 0);
        Assert.InRange(Math.Abs((int)faded.Pcm[last]), 0, 300);
        Assert.Equal(0, faded.Brr.Data[^9..].Skip(1).Sum(b => b));        // silent end block
    }

    [Fact]
    public void The_rate_drops_to_32_khz_at_most_and_warnings_report_clipping()
    {
        var wav = WavFile.Read(WavFile.Write([Sine(4410, 441, 44100)], 44100));
        var sample = SampleConverter.Convert(wav);
        Assert.Equal(32000, sample.SampleRate);
        Assert.InRange(sample.Pcm.Length, 3184, 3200);                     // 0.1 s, the end cut at a zero crossing

        var low = SampleConverter.Convert(Sine(2205, 441, 22050), 22050, null);
        Assert.Equal(22050, low.SampleRate);

        var loud = SampleConverter.Convert(Sine(1000, 441, 32000), 32000, null, new SampleOptions { Gain = 2 });
        Assert.Contains(loud.Notes, n => n.IsWarning && n.Text.Contains("clip", StringComparison.Ordinal));

        var normalized = SampleConverter.Convert(Sine(1000, 441, 32000, 0.1), 32000, null, new SampleOptions { Normalize = true });
        Assert.InRange(normalized.Pcm.Max(v => Math.Abs((int)v)), 31500, 32000);

        Assert.Throws<ArgumentException>(() => SampleConverter.Convert(Sine(100, 441, 32000), 32000, new SampleLoop(50, 101)));
    }
}
