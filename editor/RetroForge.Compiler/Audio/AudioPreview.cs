// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

/// <summary>
/// What the audio editor shows and plays: envelope curves, encoder reports and previews of
/// songs, sound effects and single notes, including text that is not saved yet.
/// </summary>
public static class AudioPreview
{
    /// <summary>The envelope (0-1) over time for a note held until <paramref name="keyOff"/> seconds.</summary>
    public static IReadOnlyList<(double Seconds, double Level)> EnvelopeCurve(Envelope envelope, double keyOff = 1.5, double total = 2.5, int points = 250)
    {
        var (adsr1, adsr2, gain) = InstrumentCompiler.Registers(envelope);
        var ram = new byte[0x10000];
        ram[0x0201] = 0x03;                         // directory entry 0: start and loop $0300
        ram[0x0203] = 0x03;
        ram[0x0300] = BrrSample.EndFlag | BrrSample.LoopFlag;
        var dsp = new SDsp(ram);
        foreach (var (register, value) in new[] { (0x5D, 0x02), (0x6C, 0x20), (0x03, 0x10), (0x05, (int)adsr1), (0x06, adsr2), (0x07, gain), (0x4C, 1) })
        {
            dsp.Write(register, value);
        }
        var curve = new List<(double, double)>();
        var total32 = (int)(total * SDsp.SampleRate);
        var off = (int)(keyOff * SDsp.SampleRate);
        var step = Math.Max(1, total32 / points);
        for (var n = 0; n <= total32; n++)
        {
            if (n == off)
            {
                dsp.Write(0x5C, 1);
            }
            if (n % step == 0)
            {
                curve.Add((n / (double)SDsp.SampleRate, dsp.Envelope(0) / 2047.0));
            }
            dsp.Step();
        }
        return curve;
    }

    /// <summary>The instrument's WAV file converted with its settings, or an error message.</summary>
    public static (ConvertedSample? Sample, string? Error) Convert(ProjectFolder folder, Instrument instrument)
    {
        var problems = InstrumentCompiler.Validate(instrument).ToList();
        if (problems.Count > 0)
        {
            return (null, string.Join(" ", problems));
        }
        try
        {
            var wav = WavFile.Read(folder.Resolve(instrument.Sample));
            return (SampleConverter.Convert(wav, InstrumentCompiler.Options(instrument.Conversion)), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>The encoder report: size, rate, quality, loop and the converter's notes.</summary>
    public static string Report(ConvertedSample sample)
    {
        var lines = new List<string>
        {
            Invariant($"{sample.Brr.Data.Length} bytes ({sample.Brr.BlockCount} BRR blocks) at {sample.SampleRate:0.##} Hz, {sample.Pcm.Length / sample.SampleRate:0.00} s"),
            Invariant($"Signal-to-noise {sample.SnrDb:0.0} dB: {sample.Quality switch { SampleQuality.Good => "good", SampleQuality.Acceptable => "acceptable", _ => "poor" }}"),
            sample.Loop is { } loop ? Invariant($"Loop {loop.Start}..{loop.End} ({loop.Length} samples)") : "No loop (plays once)",
            "Filters 0/1/2/3: " + string.Join("/", sample.FilterUsage()),
        };
        lines.AddRange(sample.Notes.Where(n => !n.Text.EndsWith(" dB.", StringComparison.Ordinal) || n.IsWarning).Select(n => n.ToString()));
        return string.Join("\n", lines);
    }

    /// <summary>A song given as MML (saved or not) with the project's instruments, or null with errors.</summary>
    public static RenderedAudio? RenderSong(CompiledAudio audio, string mml, IReadOnlyList<string> instruments, ICollection<string> errors, double? seconds = null)
    {
        var parsed = MmlParser.Parse(mml, "song", instruments);
        if (!Check(parsed, errors))
        {
            return null;
        }
        var song = SequenceCompiler.Compile(parsed.Song);
        var length = seconds ?? Math.Min(AudioRenderer.MaxCheckSeconds, SongPlayer.Length(parsed.Song).Seconds + 1);
        return Place(audio, song.Size, errors, (dsp, driver, address) =>
        {
            song.Relocate(address).CopyTo(dsp.Ram, address);
            driver.Play(address);
        }, length);
    }

    /// <summary>A sound effect given as MML, or null with errors.</summary>
    public static RenderedAudio? RenderEffect(CompiledAudio audio, string mml, IReadOnlyList<string> instruments, ICollection<string> errors)
    {
        var parsed = MmlParser.Parse(mml, "effect", instruments, effect: true);
        if (!Check(parsed, errors))
        {
            return null;
        }
        var table = SequenceCompiler.EffectTable([SequenceCompiler.CompileEffect(parsed.Song)]);
        var length = Math.Min(30, SongPlayer.Length(parsed.Song).Seconds + 0.5);
        return Place(audio, table.Size, errors, (dsp, driver, address) =>
        {
            table.Relocate(address).CopyTo(dsp.Ram, address);
            driver.PlayEffect(0, address);
        }, length);
    }

    /// <summary>One note of an instrument (MIDI note, held for half the time).</summary>
    public static RenderedAudio? RenderNote(CompiledAudio audio, int instrument, int note = 60, double seconds = 1.5)
    {
        var song = new Song();
        var track = new SongTrack(1);
        track.Commands.Add(new InstrumentCommand(instrument));
        track.Commands.Add(new NoteCommand(Math.Clamp(note, Song.LowestNote, Song.HighestNote), (int)(seconds / 2 * 96)));
        song.Tracks.Add(track);
        var compiled = SequenceCompiler.Compile(song);
        return Place(audio, compiled.Size, [], (dsp, driver, address) =>
        {
            compiled.Relocate(address).CopyTo(dsp.Ram, address);
            driver.Play(address);
        }, seconds);
    }

    private static bool Check(MmlResult parsed, ICollection<string> errors)
    {
        foreach (var error in parsed.Errors)
        {
            errors.Add(error.ToString());
        }
        if (parsed.Success && parsed.Song.Tracks.Count == 0)
        {
            errors.Add("Nothing to play: no tracks.");
        }
        return parsed.Success && parsed.Song.Tracks.Count > 0;
    }

    /// <summary>Runs a preview with data at the song area (if it fits) or in free ARAM.</summary>
    private static RenderedAudio? Place(CompiledAudio audio, int size, ICollection<string> errors, Action<SDsp, DriverSimulator, int> start, double seconds)
    {
        var plan = audio.Plan;
        var free = plan.Regions.Where(r => r.Kind == AramRegionKind.Free).OrderByDescending(r => r.Size).FirstOrDefault();
        int address;
        if (plan.Bytes(AramRegionKind.Songs) >= size)
        {
            address = plan.SongAddress;
        }
        else if (free is not null && free.Size >= size)
        {
            address = free.Address;
        }
        else
        {
            errors.Add(Invariant($"Not enough free ARAM for the preview ({size} bytes)."));
            return null;
        }
        var dsp = new SDsp(AudioRenderer.AramImage(audio, null));
        var driver = new DriverSimulator(dsp, plan);
        start(dsp, driver, address);
        return AudioRenderer.Render(driver, dsp, seconds);
    }
}
