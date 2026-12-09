// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Audio;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Instruments, the instrument table and the ARAM planner.</summary>
public sealed class InstrumentTests
{
    private static float[] Sine(int count, double frequency, int rate, double amplitude = 0.8, double decay = 0) =>
        [.. Enumerable.Range(0, count).Select(i => (float)(amplitude * Math.Exp(-decay * i / rate) * Math.Sin(2 * Math.PI * frequency * i / rate + 0.01)))];

    /// <summary>
    /// A copy of the starter with three instruments (two share a looping 32 kHz tone whose
    /// "smpl" chunk names note 69; a 16 kHz bell with GAIN) and an echo delay of 2.
    /// </summary>
    internal static ProjectFolder ProjectWithInstruments(string root)
    {
        var folder = WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(root, "Sound", "Sound.rfproj"), "Sound"));
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        var audio = Path.Combine(folder.Root, "assets", "audio");
        Directory.CreateDirectory(audio);
        File.WriteAllBytes(Path.Combine(audio, "tone.wav"), WavFile.Write([Sine(2000, 400, 32000)], 32000, 16, new SampleLoop(800, 1280), unityNote: 69));
        File.WriteAllBytes(Path.Combine(audio, "bell.wav"), WavFile.Write([Sine(4000, 880, 16000, decay: 3)], 16000, 16));
        folder.Audio = new AudioData
        {
            EchoDelay = 2,
            Instruments =
            [
                new Instrument { Name = "Tone", Sample = "assets/audio/tone.wav" },
                new Instrument { Name = "Soft tone", Sample = "assets/audio/tone.wav", Volume = 80, Envelope = new Envelope { Attack = 10, SustainLevel = 4, SustainRate = 12 } },
                new Instrument
                {
                    Name = "Bell", Sample = "assets/audio/bell.wav", RootNote = 72,
                    Envelope = new Envelope { Mode = EnvelopeMode.Gain, GainMode = GainMode.Direct, GainValue = 100 },
                    Conversion = new SampleSettings { FadeOutMs = 20 },
                },
            ],
        };
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    /// <summary>
    /// Takes the starter's sound out of a copy: instruments, songs, sound effects, map music and
    /// the sound commands of its events (all at the top of event pages).
    /// </summary>
    internal static ProjectFolder WithoutAudio(ProjectFolder folder)
    {
        folder.Audio = new AudioData();
        folder.Songs.Clear();
        folder.SoundEffects.Clear();
        folder.Project.TitleScreen.Music = null;
        (folder.Project.Battle.Music, folder.Project.Battle.VictoryMusic) = (null, null);
        foreach (var map in folder.Maps.Values)
        {
            map.Music = new MapMusic();
            foreach (var page in map.Events.SelectMany(e => e.Pages))
            {
                page.Commands.RemoveAll(c => c is PlaySound);
            }
        }
        return folder;
    }

    private static ProjectFolder EmptyProject(string root, params Instrument[] instruments)
    {
        var folder = new ProjectFolder(Path.Combine(root, "P.rfproj"), new RfProject());
        folder.Audio.Instruments.AddRange(instruments);
        return folder;
    }

    // --- model ---

    [Fact]
    public void Audio_settings_round_trip_through_audio_json()
    {
        var folder = ProjectWithInstruments(TestPaths.NewWorkDirectory("audio-json"));

        Assert.Equal(2, folder.Audio.EchoDelay);
        Assert.Equal(["Tone", "Soft tone", "Bell"], folder.Audio.Instruments.Select(i => i.Name));
        var bell = folder.Audio.Instruments[2];
        Assert.Equal(72, bell.RootNote);
        Assert.Equal(EnvelopeMode.Gain, bell.Envelope.Mode);
        Assert.Equal(100, bell.Envelope.GainValue);
        Assert.Equal(20, bell.Conversion.FadeOutMs);
        Assert.Null(folder.Audio.Instruments[0].RootNote);
        var json = File.ReadAllText(Path.Combine(folder.Root, ProjectFolder.AudioFile));
        Assert.Contains("\"mode\": \"gain\"", json, StringComparison.Ordinal);
        Assert.Contains("\"loop\": \"fromFile\"", json, StringComparison.Ordinal);

        var plain = new ProjectFolder(Path.Combine(TestPaths.NewWorkDirectory("audio-json-none"), "P.rfproj"), new RfProject());
        plain.Save();
        Assert.False(File.Exists(Path.Combine(plain.Root, ProjectFolder.AudioFile)));               // no sound, no audio.json
    }

    // --- instrument compiler ---

    [Fact]
    public void Instruments_compile_into_table_entries_and_share_identical_samples()
    {
        var folder = ProjectWithInstruments(TestPaths.NewWorkDirectory("instruments-compile"));
        List<string> errors = [], warnings = [];

        var compiled = InstrumentCompiler.Compile(folder, errors, warnings);

        Assert.Empty(errors);
        Assert.Empty(warnings);
        Assert.Equal(2, compiled.Samples.Count);
        Assert.Equal([0, 0, 1], compiled.Instruments.Select(i => i.SampleNumber));
        Assert.Equal([69, 69, 72], compiled.Instruments.Select(i => i.RootNote));       // tone: note from the smpl chunk
        Assert.Equal(new byte[] { 0, 0xFF, 0xE0, 0x7F, unchecked((byte)-9), 0, 127, 0 }, compiled.Instruments[0].Entry);
        Assert.Equal(new byte[] { 0, 0xFA, 0x8C, 0x7F, unchecked((byte)-9), 0, 80, 0 }, compiled.Instruments[1].Entry);
        Assert.Equal(new byte[] { 1, 0x7F, 0xE0, 100, unchecked((byte)-24), 0, 127, 0 }, compiled.Instruments[2].Entry);
        Assert.Equal(24, compiled.Table().Length);
        Assert.Equal(0x1000, compiled.Instruments[0].Pitch(69));                         // the root note plays the recording
        Assert.Equal(0x0800, compiled.Instruments[2].Pitch(72));                         // 16 kHz: half the 32 kHz rate
        Assert.Equal(0x1000, compiled.Instruments[2].Pitch(84));
        Assert.Equal(InstrumentCompiler.MaxPitch, compiled.Instruments[0].Pitch(127));   // clamped
    }

    [Fact]
    public void Instrument_problems_name_the_instrument()
    {
        var root = TestPaths.NewWorkDirectory("instruments-errors");
        var folder = EmptyProject(root,
            new Instrument { Name = "Harp", Sample = "assets/audio/missing.wav" },
            new Instrument { Name = "Horn", Sample = "x.wav", Envelope = new Envelope { Attack = 16 }, Volume = 200 },
            new Instrument { Name = "Empty" });
        List<string> errors = [], warnings = [];

        var compiled = InstrumentCompiler.Compile(folder, errors, warnings);

        Assert.Empty(compiled.Instruments);
        Assert.Contains(errors, e => e.StartsWith("Instrument 0 'Harp': assets/audio/missing.wav cannot be read", StringComparison.Ordinal));
        Assert.Contains("Instrument 1 'Horn': volume 200 is outside 0-127.", errors);
        Assert.Contains(errors, e => e.StartsWith("Instrument 1 'Horn': ADSR 16/7/7/0 is outside", StringComparison.Ordinal));
        Assert.Contains("Instrument 2 'Empty': no sound file is chosen.", errors);
    }

    [Fact]
    public void Conversion_warnings_name_the_instrument()
    {
        var root = TestPaths.NewWorkDirectory("instruments-warnings");
        File.WriteAllBytes(Path.Combine(root, "loud.wav"), WavFile.Write([Sine(3200, 400, 32000, 0.9)], 32000));
        var folder = EmptyProject(root, new Instrument { Name = "Loud", Sample = "loud.wav", Conversion = new SampleSettings { GainDb = 6 } });
        List<string> errors = [], warnings = [];

        InstrumentCompiler.Compile(folder, errors, warnings);

        Assert.Empty(errors);
        Assert.Contains(warnings, w => w.StartsWith("Instrument 0 'Loud': The gain drives the sound", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(32000, 60, 0, 0, 0)]
    [InlineData(16000, 60, 0, -12, 0)]
    [InlineData(32000, 69, 0, -9, 0)]
    [InlineData(32000, 60, 50, 0, 128)]                    // half a semitone
    [InlineData(22050, 57, 10, -4, 167)]                   // 3 − 6.447 + 0.1 = −3.347 semitones
    public void Tuning_maps_the_root_note_to_the_sample_rate(int rate, int root, int cents, int transpose, int fine)
    {
        Assert.Equal((transpose, fine), InstrumentCompiler.Tuning(rate, root, cents));

        var expected = 4096.0 * rate / 32000 * Math.Pow(2, cents / 1200.0);
        Assert.InRange(InstrumentCompiler.Pitch(unchecked((byte)transpose), (byte)fine, root), expected * 0.9995 - 1, expected * 1.0005 + 1);
    }

    [Fact]
    public void Envelopes_become_register_values()
    {
        Assert.Equal(((byte)0xFF, (byte)0xE0, (byte)0x7F), InstrumentCompiler.Registers(new Envelope()));
        Assert.Equal(((byte)0x9A, (byte)0x4C, (byte)0x7F), InstrumentCompiler.Registers(new Envelope { Attack = 10, Decay = 1, SustainLevel = 2, SustainRate = 12 }));
        static byte Gain(GainMode mode, int value) => InstrumentCompiler.Registers(new Envelope { Mode = EnvelopeMode.Gain, GainMode = mode, GainValue = value }).Gain;
        Assert.Equal(0x64, Gain(GainMode.Direct, 100));
        Assert.Equal(0x85, Gain(GainMode.LinearDecrease, 5));
        Assert.Equal(0xB4, Gain(GainMode.ExponentialDecrease, 20));
        Assert.Equal(0xC1, Gain(GainMode.LinearIncrease, 1));
        Assert.Equal(0xFF, Gain(GainMode.BentIncrease, 31));
        Assert.Equal(0x7F, InstrumentCompiler.Registers(new Envelope { Mode = EnvelopeMode.Gain }).Adsr1);   // bit 7 clear: GAIN
    }

    // --- ARAM planner ---

    private static BrrSample Blocks(int count, int? loop = null)
    {
        var data = new byte[count * BrrSample.BlockSize];
        data[^BrrSample.BlockSize] = (byte)(BrrSample.EndFlag | (loop is null ? 0 : BrrSample.LoopFlag));
        return new BrrSample(data, loop);
    }

    private static readonly AramBlock[] Driver = [new("driver", 0x0200, new byte[0x2F0])];

    [Fact]
    public void The_plan_puts_data_behind_the_driver_and_the_echo_buffer_at_the_top()
    {
        var plan = AramPlanner.Plan(Driver, 0x04F0, new AramContent { Samples = [Blocks(4), Blocks(10, 2)], InstrumentCount = 3, EchoDelay = 2 });

        Assert.Empty(plan.Errors);
        Assert.Equal(0x0500, plan.DirectoryAddress);
        Assert.Equal(0x0508, plan.InstrumentAddress);
        Assert.Equal([0x0520, 0x0520 + 36], plan.SampleAddresses);
        Assert.Equal(0x0520 + 36 + 90, plan.SongAddress);
        Assert.Equal(0xEF00, plan.EchoAddress);                     // $FFC0 − 4 KB, on a page
        Assert.Equal(4096, plan.Bytes(AramRegionKind.Echo));
        Assert.Equal(0xEF00 - plan.SongAddress, plan.FreeBytes);
        var position = 0;
        foreach (var region in plan.Regions)
        {
            Assert.Equal(position, region.Address);                 // the regions cover all 64 KB without gaps or overlaps
            position = region.End;
        }
        Assert.Equal(AramPlan.Size, position);
        Assert.Contains("$0500-$0507      8  sample directory (2 samples)\n", plan.Text(), StringComparison.Ordinal);
        Assert.Contains("$FFC0-$FFFF     64  IPL ROM\n", plan.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public void Too_much_data_is_an_error_and_little_free_space_a_warning()
    {
        var full = AramPlanner.Plan(Driver, 0x04F0, new AramContent { Samples = [Blocks(6500)], EchoDelay = 4 });
        var error = Assert.Single(full.Errors);
        Assert.Contains("does not fit into ARAM", error, StringComparison.Ordinal);
        Assert.Contains("or a shorter echo", error, StringComparison.Ordinal);

        var tight = AramPlanner.Plan(Driver, 0x04F0, new AramContent { Samples = [Blocks(6950)] });
        Assert.Empty(tight.Errors);
        Assert.Contains(tight.Warnings, w => w.StartsWith("Only ", StringComparison.Ordinal));

        var many = AramPlanner.Plan(Driver, 0x04F0, new AramContent { Samples = [.. Enumerable.Repeat(Blocks(1), 257)] });
        Assert.Contains(many.Errors, e => e.Contains("at most 256", StringComparison.Ordinal));
    }

    [Fact]
    public void The_build_writes_the_plan_into_the_driver_and_the_directory()
    {
        var errors = new List<string>();
        var driverSource = Path.Combine(TestPaths.Root, "engine", "spc", "driver.s");
        var oneShot = Blocks(4);
        var looped = Blocks(4, 2);

        var audio = AudioCompiler.Compile(driverSource, errors, new AudioInput { Samples = [oneShot, looped], InstrumentTable = new byte[16], EchoDelay = 1 });

        Assert.True(audio is not null, string.Join("\n", errors));
        var plan = audio.Plan;
        var symbols = audio.Driver.Symbols;
        Assert.Equal((symbols["DriverEnd"] + 0xFF) & ~0xFF, plan.DirectoryAddress);
        var driver = audio.DriverBlocks.Single();
        byte At(string symbol, int offset = 0) => driver.Data[symbols[symbol] + offset - driver.Address];
        Assert.Equal(plan.DirectoryAddress >> 8, At("LayoutDir"));
        Assert.Equal(plan.EchoAddress >> 8, At("LayoutEcho"));
        Assert.Equal(1, At("LayoutEchoDelay"));
        Assert.Equal(plan.InstrumentAddress, At("LayoutInstruments") | At("LayoutInstruments", 1) << 8);
        Assert.Equal(plan.SongAddress, At("LayoutSongs") | At("LayoutSongs", 1) << 8);
        Assert.Equal(0, audio.Driver.Blocks.Single().Data[symbols["LayoutInstruments"] - driver.Address]);   // the assembled program stays as it was

        var first = plan.DirectoryAddress + 8 + 16;                 // behind the directory and the instrument table
        var second = first + 36;
        Assert.Equal(["sample directory", "instrument table", "sample 0", "sample 1", "sound effects"], audio.Uploads.Select(u => u.Name));
        Assert.Equal(
            new byte[] { (byte)first, (byte)(first >> 8), (byte)first, (byte)(first >> 8),
                         (byte)second, (byte)(second >> 8), (byte)(second + 18), (byte)((second + 18) >> 8) },
            audio.Uploads[0].Data);
        Assert.Equal([first, second], audio.Uploads.Skip(2).Take(2).Select(u => u.Address));
        Assert.Contains(audio.Plan.SampleAddresses, a => a == first);

        Assert.Null(AudioCompiler.Compile(driverSource, errors, new AudioInput { Samples = [Blocks(7200)] }));
        Assert.Contains(errors, e => e.Contains("bytes too many", StringComparison.Ordinal));
    }
}
