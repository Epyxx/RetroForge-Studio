// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Audio;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The sound driver's arithmetic as DriverModel mirrors it, and the driver's tables.</summary>
public sealed class DriverModelTests
{
    private static CompiledAudio Driver()
    {
        var errors = new List<string>();
        var audio = AudioCompiler.Compile(Path.Combine(TestPaths.Root, "engine", "spc", "driver.s"), errors);
        Assert.True(audio is not null, string.Join("\n", errors));
        return audio;
    }

    private static int Word(CompiledAudio audio, string symbol, int index)
    {
        var block = audio.DriverBlocks.Single();
        var offset = audio.Driver.Symbols[symbol] + index * 2 - block.Address;
        return block.Data[offset] | block.Data[offset + 1] << 8;
    }

    [Fact]
    public void The_driver_tables_match_the_model()
    {
        var audio = Driver();

        Assert.Equal(DriverModel.SemitoneTable, Enumerable.Range(0, 13).Select(i => Word(audio, "PitchTable", i)));
        Assert.Equal(
            Enumerable.Range(0, 12).Select(i => DriverModel.SemitoneTable[i + 1] - DriverModel.SemitoneTable[i]),
            Enumerable.Range(0, 12).Select(i => Word(audio, "PitchStep", i)));
        Assert.Equal(SongPlayer.DefaultVolume, DriverModel.DefaultVolume);
        Assert.Equal(SequenceCompiler.FormatVersion, audio.Driver.Symbols["SONG_VERSION"]);
    }

    [Fact]
    public void Pitches_follow_the_ideal_tuning_closely()
    {
        Assert.Equal(0x1000, DriverModel.Pitch(60, 0, 0));
        Assert.Equal(0x0800, DriverModel.Pitch(48, 0, 0));
        Assert.Equal(0x2000, DriverModel.Pitch(72, 0, 0));
        Assert.Equal(InstrumentCompiler.MaxPitch, DriverModel.Pitch(107, 0, 0));      // above $3FFF: clamped
        Assert.Equal(0, DriverModel.Pitch(12, -100, 0));                              // far too low: silent
        for (var transpose = -40; transpose <= 10; transpose += 5)
        {
            foreach (var fine in new[] { 0, 1, 95, 128, 255 })
            {
                for (var note = 12; note <= 107; note++)
                {
                    var ideal = InstrumentCompiler.Pitch(unchecked((byte)transpose), (byte)fine, note);
                    if (ideal is >= 256 and < InstrumentCompiler.MaxPitch)
                    {
                        var pitch = DriverModel.Pitch(note, transpose, fine);
                        Assert.True(Math.Abs(pitch - ideal) <= ideal * 0.0015 + 1, $"note {note}, transpose {transpose}, fine {fine}: {pitch} vs {ideal}");
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(127, 127, 64, 124, 125)]
    [InlineData(100, 127, 64, 97, 98)]
    [InlineData(100, 127, 0, 98, 0)]
    [InlineData(100, 127, 127, 0, 98)]
    [InlineData(80, 64, 30, 39, 18)]
    [InlineData(0, 127, 64, 0, 0)]
    public void Volumes_combine_track_instrument_and_panning(int track, int instrument, int pan, int left, int right)
    {
        Assert.Equal((left, right), DriverModel.Volume(track, instrument, pan));
    }

    [Theory]
    [InlineData(24, 6, 18)]
    [InlineData(6, 1, 1)]
    [InlineData(192, 8, 192)]
    [InlineData(200, 3, 75)]
    [InlineData(1000, 7, 875)]
    public void Gates_shorten_notes_in_eighths(int duration, int gate, int ticks)
    {
        Assert.Equal(ticks, DriverModel.GateTicks(duration, gate));
    }

    [Fact]
    public void Echo_waits_until_the_old_echo_buffer_has_passed()
    {
        Assert.Equal(0, DriverModel.EchoWaitSteps(0));
        Assert.Equal(121, DriverModel.EchoWaitSteps(2));           // 240 ms in 2 ms steps, plus one
        Assert.Equal(121, DriverModel.EchoWaitSteps(15));
    }

    [Fact]
    public void Songs_with_notes_need_instruments()
    {
        var folder = new ProjectFolder(Path.Combine(TestPaths.NewWorkDirectory("songs-no-instruments"), "P.rfproj"), new RfProject());
        folder.Songs["quiet"] = "#1 r1";
        folder.Songs["tune"] = "#1 r4 c d";
        var errors = new List<string>();

        var songs = SongBuilder.Compile(folder, errors);

        Assert.Equal(["quiet"], songs.Select(s => s.Key));
        Assert.Equal(["data/songs/tune.mml(1,7): the song plays notes, but the project has no instruments yet."], errors);
    }

    [Fact]
    public void A_boot_song_is_uploaded_to_the_song_address()
    {
        var song = SequenceCompiler.Compile(MmlParser.Parse("#1 c d e / f", "s").Song);
        var errors = new List<string>();

        var audio = AudioCompiler.Compile(Path.Combine(TestPaths.Root, "engine", "spc", "driver.s"), errors, new AudioInput { BootSong = song });

        Assert.True(audio is not null, string.Join("\n", errors));
        var upload = audio.Uploads.Single(u => u.Name == "song");
        Assert.Equal(audio.Plan.SongAddress, upload.Address);
        Assert.Equal(song.Relocate(audio.Plan.SongAddress), upload.Data);
        Assert.Equal(song.Size, audio.Plan.Bytes(AramRegionKind.Songs));
    }
}
