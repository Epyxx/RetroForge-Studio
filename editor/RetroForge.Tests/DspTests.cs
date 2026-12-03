// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Audio;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The S-DSP model, the driver simulator, the render checks and the exports.</summary>
public sealed class DspTests
{
    /// <summary>A DSP with one looping sample of constant value 12288 (range 12, nibble 3) at $0300.</summary>
    private static SDsp Dsp(int adsr1 = 0x8F, int adsr2 = 0xE0, int gain = 0x7F, int voices = 1, int volume = 127)
    {
        var ram = new byte[0x10000];
        ram[0x0200] = 0x00; ram[0x0201] = 0x03; ram[0x0202] = 0x00; ram[0x0203] = 0x03;   // directory: start, loop
        ram[0x0300] = 0xC3;                                                                // range 12, end + loop
        for (var i = 1; i < 9; i++)
        {
            ram[0x0300 + i] = 0x33;
        }
        var dsp = new SDsp(ram);
        dsp.Write(0x5D, 0x02);
        dsp.Write(0x6C, 0x20);                     // no reset, no mute, echo writes off
        dsp.Write(0x0C, 0x7F);
        dsp.Write(0x1C, 0x7F);
        for (var v = 0; v < voices; v++)
        {
            var b = v << 4;
            dsp.Write(b, volume);
            dsp.Write(b + 1, volume);
            dsp.Write(b + 2, 0x00);
            dsp.Write(b + 3, 0x10);                // pitch $1000
            dsp.Write(b + 4, 0);
            dsp.Write(b + 5, adsr1);
            dsp.Write(b + 6, adsr2);
            dsp.Write(b + 7, gain);
        }
        dsp.Write(0x4C, (1 << voices) - 1);
        return dsp;
    }

    private static int SamplesUntil(SDsp dsp, Func<SDsp, bool> condition, int limit = 200_000)
    {
        for (var n = 0; n < limit; n++)
        {
            if (condition(dsp))
            {
                return n;
            }
            dsp.Step();
        }
        return -1;
    }

    [Fact]
    public void The_gaussian_table_is_the_hardware_table()
    {
        Assert.Equal(512, SDsp.Gauss.Length);
        Assert.True(SDsp.Gauss.Zip(SDsp.Gauss.Skip(1)).All(p => p.First <= p.Second));
        Assert.All(Enumerable.Range(0, 256), o =>
            Assert.InRange(SDsp.Gauss[255 - o] + SDsp.Gauss[511 - o] + SDsp.Gauss[256 + o] + SDsp.Gauss[o], 2047, 2049));
        Assert.Equal(1305, SDsp.Gauss[511]);
    }

    [Theory]
    [InlineData(0x8F, 2, 12)]                      // attack 15: at once
    [InlineData(0x8A, 1240, 1340)]                 // attack 10: 40 ms
    [InlineData(0x80, 127_000, 131_200)]           // attack 0: 63 steps of 2048 samples (4.0 s)
    public void Attack_times_follow_the_rate_table(int adsr1, int min, int max)
    {
        var dsp = Dsp(adsr1);

        Assert.InRange(SamplesUntil(dsp, d => d.Envelope(0) >= 0x7E0), min, max);   // the attack ends at the step that would pass $7FF
    }

    [Fact]
    public void Decay_sustain_release_and_gain()
    {
        var dsp = Dsp(adsr1: 0x8F | 7 << 4, adsr2: 3 << 5);                 // decay 7, sustain level 3 = 4/8, sustain rate 0
        SamplesUntil(dsp, d => d.Envelope(0) >= 0x7E0);
        for (var i = 0; i < 1400; i++)
        {
            dsp.Step();                                                     // decay 7: about 37 ms down to the level
        }
        var held = dsp.Envelope(0);
        Assert.InRange(held, 0x380, 0x420);                                 // the level can stop just above $400 (switch between two steps)
        for (var i = 0; i < 10_000; i++)
        {
            dsp.Step();
        }
        Assert.InRange(dsp.Envelope(0), held - 0x10, held);                 // sustain rate 0 holds
        dsp.Write(0x5C, 0x01);
        Assert.InRange(SamplesUntil(dsp, d => d.Envelope(0) == 0), held / 8 - 2, held / 8 + 4);   // release: 8 per sample

        var gain = Dsp(adsr1: 0x00, gain: 0x40);                            // GAIN direct, level $40
        Assert.InRange(SamplesUntil(gain, d => d.Envelope(0) == 0x400), 5, 12);
    }

    [Fact]
    public void A_constant_sample_comes_out_at_its_level()
    {
        var dsp = Dsp(gain: 0x7F, adsr1: 0x00);                             // GAIN direct full: env $7F0
        for (var i = 0; i < 100; i++)
        {
            dsp.Step();
        }
        var (left, right) = dsp.Step();

        // 12288 × $7F0/$800, × 127/128 voice volume, × 127/128 main volume
        Assert.InRange(left, 11_900, 12_100);
        Assert.Equal(left, right);
        Assert.Equal(0, dsp.Stats.ClippedSamples);
    }

    [Fact]
    public void Loud_voices_clip_and_opposite_volumes_cancel_in_mono()
    {
        var loud = Dsp(voices: 3);
        for (var i = 0; i < 200; i++)
        {
            loud.Step();
        }
        Assert.True(loud.Stats.ClippedSamples > 100);
        Assert.True(loud.Stats.Peak > 1.0);

        var wide = Dsp();
        wide.Write(0x01, -127);                                             // right side phase-inverted
        var (l, r) = (0, 0);
        for (var i = 0; i < 200; i++)
        {
            (l, r) = wide.Step();
        }
        Assert.True(l > 10_000 && r < -10_000 && Math.Abs(l + r) < 300);
    }

    [Fact]
    public void Echo_is_written_only_when_enabled_and_comes_back_after_the_delay()
    {
        SDsp Echo(bool writes)
        {
            var dsp = Dsp(gain: 0x40, adsr1: 0x00);
            dsp.Write(0x6D, 0x80);                 // echo buffer at $8000
            dsp.Write(0x7D, 1);                    // 2 KB = 512 samples
            dsp.Write(0x4D, 0x01);                 // voice 0 echoes
            dsp.Write(0x0F, 0x7F);                 // FIR: oldest tap only
            dsp.Write(0x2C, 0x40);
            dsp.Write(0x3C, 0x40);
            dsp.Write(0x6C, writes ? 0x00 : 0x20);
            return dsp;
        }
        var on = Echo(writes: true);
        var off = Echo(writes: false);
        var before = new List<(short, short)>();
        for (var i = 0; i < 1200; i++)
        {
            var a = on.Step();
            var b = off.Step();
            if (i < 500)
            {
                Assert.Equal(b, a);                // nothing in the buffer yet
            }
            before.Add(a);
        }
        Assert.True(before[1100].Item1 > before[400].Item1 + 1000, "the echo adds to the output after one buffer length");
        Assert.Contains(on.Ram.Skip(0x8000).Take(0x800), b => b != 0);
        Assert.DoesNotContain(off.Ram.Skip(0x8000).Take(0x800), b => b != 0);
    }

    [Fact]
    public void Noise_voices_play_the_noise_generator()
    {
        var dsp = Dsp(gain: 0x7F, adsr1: 0x00);
        dsp.Write(0x3D, 0x01);
        dsp.Write(0x6C, 0x20 | 0x1F);              // fastest noise clock
        var values = new HashSet<short>();
        for (var i = 0; i < 200; i++)
        {
            values.Add(dsp.Step().Left);
        }
        Assert.True(values.Count > 50);
    }

    // --- driver simulator, render, checks, exports ---

    private static (ProjectFolder Folder, AudioBuildResult Result) Project(string name, params (string Key, string Mml)[] songs)
    {
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory(name));
        folder.Audio.Instruments[1].FineTune = 37;
        foreach (var (key, mml) in songs)
        {
            folder.Songs[key] = mml;
        }
        List<string> errors = [], warnings = [];
        var result = AudioBuild.Compile(folder, Path.Combine(TestPaths.Root, "engine", "spc", "driver.s"), errors, warnings);
        Assert.True(result.Audio is not null && errors.Count == 0, string.Join("\n", errors));
        return (folder, result);
    }

    [Fact]
    public void The_driver_simulator_keys_notes_like_the_driver()
    {
        var (_, result) = Project("simulator", ("seqtest", SequencerExpectations.TestSong));
        var song = result.Songs[0].Song;
        const int ticks = 700;
        var (expectedKon, expectedKof, _) = SequencerExpectations.For(song, ticks);
        var dsp = new SDsp(AudioRenderer.AramImage(result.Audio!, result.Audio!.SongImages[0]));
        var driver = new DriverSimulator(dsp, result.Audio.Plan);
        Dictionary<int, int> kon = [], kof = [];
        driver.TickDone += (tick, on, off) =>
        {
            if (tick < ticks && on != 0) kon[(int)tick] = on;
            if (tick < ticks && off != 0) kof[(int)tick] = off;
        };

        driver.Play();
        while (driver.Ticks < ticks)
        {
            driver.Step();
        }

        Assert.Equal(expectedKon.OrderBy(k => k.Key), kon.OrderBy(k => k.Key));
        Assert.Equal(expectedKof.OrderBy(k => k.Key), kof.OrderBy(k => k.Key));
    }

    [Fact]
    public void Renders_have_the_tuned_pitch_and_the_checks_find_problems()
    {
        var (_, result) = Project("render-checks",
            ("clean", "#tempo 120\n#1 @Tone v60 o4 l4 / c c"),
            ("loud", "#1 @Bell v127 o4 c1\n#2 @Bell v127 o4 c1\n#3 @Bell v127 o4 c1"),
            ("wide", "#echo delay=2 left=60 right=-60\n#1 @Tone E1 o4 c1"));
        var audio = result.Audio!;

        var clean = AudioRenderer.RenderSong(audio, 0, 1);
        var crossings = Enumerable.Range(6401, 6400).Count(i => clean.Left[i - 1] < 0 && clean.Left[i] >= 0);
        Assert.InRange(crossings / 0.2, 233, 243);                       // c4 on the tone (400 Hz sample tuned to A4): 237.8 Hz
        Assert.Equal(0, clean.Stats.ClippedSamples);
        Assert.InRange(clean.MonoLossDb, -0.1, 0);
        Assert.Empty(AudioRenderer.Check(audio, 0, result.Songs[0]));

        var loud = AudioRenderer.Check(audio, 1, result.Songs[1]);
        Assert.Contains(loud, w => w.StartsWith("data/songs/loud.mml: the mix clips in ", StringComparison.Ordinal));
        var wide = AudioRenderer.Check(audio, 2, result.Songs[2]);
        Assert.Contains(wide, w => w.Contains("opposite signs (60/-60)", StringComparison.Ordinal));

        var wav = WavFile.Read(clean.ToWav());
        Assert.Equal((32000, 2, 32000), (wav.SampleRate, wav.Channels.Count, wav.FrameCount));
    }

    [Fact]
    public void Spc_files_hold_the_driver_the_song_and_the_start_address()
    {
        var (_, result) = Project("spc-file", ("tune", "#title Meadow tune\n#1 @Tone / c d e"));
        var audio = result.Audio!;

        var spc = SpcFile.Write(audio, 0, "Meadow tune", "Sound", 12);

        Assert.Equal(SpcFile.Size, spc.Length);
        Assert.Equal("SNES-SPC700 Sound File Data v0.30", Encoding.ASCII.GetString(spc, 0, 33));
        Assert.Equal(audio.Driver.Symbols["SpcStart"], spc[0x25] | spc[0x26] << 8);
        Assert.Equal("Meadow tune", Encoding.ASCII.GetString(spc, 0x2E, 32).TrimEnd('\0'));
        Assert.Equal("12", Encoding.ASCII.GetString(spc, 0xA9, 3).TrimEnd('\0'));
        var song = audio.SongImages[0];
        Assert.Equal(song, spc.AsSpan(0x100 + audio.Plan.SongAddress, song.Length).ToArray());
        var driver = audio.DriverBlocks.Single();
        Assert.Equal(driver.Data, spc.AsSpan(0x100 + driver.Address, driver.Data.Length).ToArray());
        Assert.Equal(0xE0, spc[0x10100 + 0x6C]);
    }
}
