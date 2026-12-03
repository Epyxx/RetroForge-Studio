// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

/// <summary>One instrument after the build: its sample and its entry in the driver's instrument table.</summary>
public sealed class CompiledInstrument
{
    public required Instrument Instrument { get; init; }

    /// <summary>The converted sample (shared with other instruments when the result is identical).</summary>
    public required ConvertedSample Sample { get; init; }

    /// <summary>Number of the sample in the sample directory (the voice's SRCN).</summary>
    public required int SampleNumber { get; init; }

    /// <summary>MIDI note that plays the sample at its recorded pitch.</summary>
    public required int RootNote { get; init; }

    /// <summary>The <see cref="InstrumentCompiler.EntrySize"/> bytes of the instrument table.</summary>
    public required byte[] Entry { get; init; }

    /// <summary>The S-DSP pitch register value for a MIDI note (see <see cref="InstrumentCompiler.Pitch"/>).</summary>
    public int Pitch(int note) => InstrumentCompiler.Pitch(Entry[4], Entry[5], note);
}

/// <summary>The instruments of a project, ready for the ARAM planner.</summary>
public sealed class CompiledInstruments
{
    public static CompiledInstruments Empty { get; } = new() { Instruments = [], Samples = [] };

    public required IReadOnlyList<CompiledInstrument> Instruments { get; init; }

    /// <summary>The distinct samples in directory order.</summary>
    public required IReadOnlyList<BrrSample> Samples { get; init; }

    /// <summary>The instrument table for the driver.</summary>
    public byte[] Table() => [.. Instruments.SelectMany(i => i.Entry)];
}

/// <summary>
/// Builds the instruments of data/audio.json: converts each WAV file with
/// <see cref="SampleConverter"/>, shares identical samples, and writes one table entry per
/// instrument for the driver.
/// </summary>
/// <remarks>
/// Table entry (<see cref="EntrySize"/> bytes):
/// <list type="table">
/// <item>+0 sample number (SRCN)</item>
/// <item>+1 ADSR1 (bit 7 set: ADSR; clear: GAIN), +2 ADSR2, +3 GAIN</item>
/// <item>+4 transpose (signed semitones), +5 fine tuning (1/256 semitone)</item>
/// <item>+6 volume (0-127), +7 reserved (0)</item>
/// </list>
/// Pitch: a note n sounds s = n + transpose + fine/256 − 60 semitones above the sample played
/// at the S-DSP's 32 kHz, so the pitch register is 4096 · 2^(s/12) (see <see cref="Pitch"/>).
/// </remarks>
public static class InstrumentCompiler
{
    public const int EntrySize = 8;
    public const int MaxInstruments = 256;
    public const int MaxPitch = 0x3FFF;

    public static CompiledInstruments Compile(ProjectFolder folder, ICollection<string> errors, ICollection<string> warnings)
    {
        var instruments = folder.Audio.Instruments;
        if (instruments.Count > MaxInstruments)
        {
            errors.Add(Invariant($"{instruments.Count} instruments: at most {MaxInstruments} are possible."));
            return CompiledInstruments.Empty;
        }
        var samples = new List<BrrSample>();
        var compiled = new List<CompiledInstrument>();
        for (var number = 0; number < instruments.Count; number++)
        {
            var instrument = instruments[number];
            var label = Invariant($"Instrument {number} '{instrument.Name}'");
            var problems = Validate(instrument).ToList();
            if (problems.Count > 0)
            {
                foreach (var problem in problems)
                {
                    errors.Add($"{label}: {problem}");
                }
                continue;
            }
            WavAudio wav;
            try
            {
                wav = WavFile.Read(folder.Resolve(instrument.Sample));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add($"{label}: {instrument.Sample} cannot be read: {ex.Message}");
                continue;
            }
            ConvertedSample sample;
            try
            {
                sample = SampleConverter.Convert(wav, Options(instrument.Conversion));
            }
            catch (ArgumentException ex)
            {
                errors.Add($"{label}: {ex.Message}");
                continue;
            }
            foreach (var note in sample.Notes.Where(n => n.IsWarning))
            {
                warnings.Add($"{label}: {note.Text}");
            }
            var root = instrument.RootNote ?? wav.UnityNote ?? Instrument.MiddleC;
            var (transpose, fine) = Tuning(sample.SampleRate, root, instrument.FineTune);
            if (transpose is < sbyte.MinValue or > sbyte.MaxValue)
            {
                errors.Add($"{label}: the tuning is out of range (root note {root} at {sample.SampleRate:0} Hz).");
                continue;
            }
            var sampleNumber = samples.FindIndex(s => s.LoopBlock == sample.Brr.LoopBlock && s.Data.AsSpan().SequenceEqual(sample.Brr.Data));
            if (sampleNumber < 0)
            {
                sampleNumber = samples.Count;
                samples.Add(sample.Brr);
            }
            var (adsr1, adsr2, gain) = Registers(instrument.Envelope);
            compiled.Add(new CompiledInstrument
            {
                Instrument = instrument,
                Sample = sample,
                SampleNumber = sampleNumber,
                RootNote = root,
                Entry = [(byte)sampleNumber, adsr1, adsr2, gain, (byte)(sbyte)transpose, (byte)fine, (byte)instrument.Volume, 0],
            });
        }
        return new CompiledInstruments { Instruments = compiled, Samples = samples };
    }

    public static SampleOptions Options(SampleSettings settings) => new()
    {
        SampleRate = settings.SampleRate,
        Loop = settings.Loop == LoopMode.Custom ? new SampleLoop(settings.LoopStart, settings.LoopEnd) : null,
        UseFileLoop = settings.Loop == LoopMode.FromFile,
        SnapToZeroCrossings = settings.SnapToZeroCrossings,
        FadeInMs = settings.FadeInMs,
        FadeOutMs = settings.FadeOutMs,
        Gain = Math.Pow(10, settings.GainDb / 20),
        Normalize = settings.Normalize,
    };

    /// <summary>Range problems of the instrument's values, in words.</summary>
    public static IEnumerable<string> Validate(Instrument instrument)
    {
        var e = instrument.Envelope;
        var c = instrument.Conversion;
        if (string.IsNullOrWhiteSpace(instrument.Sample))
        {
            yield return "no sound file is chosen.";
        }
        if (instrument.RootNote is < 0 or > 127)
        {
            yield return Invariant($"root note {instrument.RootNote} is not a MIDI note (0-127).");
        }
        if (instrument.FineTune is < -100 or > 100)
        {
            yield return Invariant($"fine tuning {instrument.FineTune} is outside -100 .. 100 cents.");
        }
        if (instrument.Volume is < 0 or > 127)
        {
            yield return Invariant($"volume {instrument.Volume} is outside 0-127.");
        }
        if (c.SampleRate is < 1000 or > 64000)
        {
            yield return Invariant($"sample rate {c.SampleRate} Hz is outside 1000-64000 Hz.");
        }
        if (c.Loop == LoopMode.Custom && (c.LoopStart < 0 || c.LoopEnd <= c.LoopStart))
        {
            yield return Invariant($"the loop {c.LoopStart}..{c.LoopEnd} is empty or negative.");
        }
        if (c.FadeInMs < 0 || c.FadeOutMs < 0 || double.IsNaN(c.GainDb) || Math.Abs(c.GainDb) > 48)
        {
            yield return "fades must not be negative and the gain must be within ±48 dB.";
        }
        if (e.Mode == EnvelopeMode.Adsr)
        {
            if (e.Attack is < 0 or > 15 || e.Decay is < 0 or > 7 || e.SustainLevel is < 0 or > 7 || e.SustainRate is < 0 or > 31)
            {
                yield return Invariant($"ADSR {e.Attack}/{e.Decay}/{e.SustainLevel}/{e.SustainRate} is outside attack 0-15, decay 0-7, sustain level 0-7, sustain rate 0-31.");
            }
        }
        else if (e.GainValue < 0 || e.GainValue > (e.GainMode == GainMode.Direct ? 127 : 31))
        {
            yield return Invariant($"GAIN value {e.GainValue} is outside {(e.GainMode == GainMode.Direct ? "0-127 (level)" : "0-31 (rate)")}.");
        }
    }

    /// <summary>ADSR1, ADSR2 and GAIN register values (Book I, DSP registers).</summary>
    public static (byte Adsr1, byte Adsr2, byte Gain) Registers(Envelope envelope)
    {
        var adsr1 = (byte)((envelope.Decay & 7) << 4 | envelope.Attack & 15);
        var adsr2 = (byte)((envelope.SustainLevel & 7) << 5 | envelope.SustainRate & 31);
        var gain = envelope.GainMode switch
        {
            GainMode.Direct => envelope.GainValue & 0x7F,
            GainMode.LinearDecrease => 0x80 | envelope.GainValue & 31,
            GainMode.ExponentialDecrease => 0xA0 | envelope.GainValue & 31,
            GainMode.LinearIncrease => 0xC0 | envelope.GainValue & 31,
            _ => 0xE0 | envelope.GainValue & 31,
        };
        return (envelope.Mode == EnvelopeMode.Adsr ? (byte)(adsr1 | 0x80) : adsr1, adsr2, (byte)gain);
    }

    /// <summary>
    /// Transpose (semitones) and fine tuning (1/256 semitone) so that the root note plays the
    /// sample at its own rate: transpose + fine/256 = 60 − root + 12·log2(rate / 32000) + cents/100.
    /// </summary>
    public static (int Transpose, int Fine) Tuning(double sampleRate, int rootNote, int cents)
    {
        var semitones = Instrument.MiddleC - rootNote + 12 * Math.Log2(sampleRate / 32000.0) + cents / 100.0;
        var steps = (int)Math.Round(semitones * 256);
        return (steps >> 8, steps & 0xFF);                   // floor division: fine is always 0-255
    }

    /// <summary>
    /// The pitch register value for a MIDI note, clamped to 1 .. $3FFF (the driver computes the
    /// same with a semitone table).
    /// </summary>
    public static int Pitch(byte transpose, byte fine, int note)
    {
        var semitones = note + (sbyte)transpose + fine / 256.0 - Instrument.MiddleC;
        return (int)Math.Clamp(Math.Round(4096 * Math.Pow(2, semitones / 12)), 1, MaxPitch);
    }
}
