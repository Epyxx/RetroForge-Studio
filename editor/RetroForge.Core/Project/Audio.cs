// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Core.Project;

/// <summary>Sound data of a project (data/audio.json).</summary>
public sealed class AudioData
{
    /// <summary>
    /// Echo delay reserved in ARAM (0-15, the S-DSP's EDL: 16 ms and 2 KB per step).
    /// Songs can use echo up to this delay; 0 = no echo, no buffer.
    /// </summary>
    public int EchoDelay { get; set; }

    /// <summary>Instruments; the number in songs is the position in this list.</summary>
    public List<Instrument> Instruments { get; set; } = [];

    /// <summary>Sound effects the engine plays by itself.</summary>
    public SystemSounds SystemSounds { get; set; } = new();
}

/// <summary>Sound effect keys (data/sfx/&lt;key&gt;.mml) for the engine's own actions; null = silent.</summary>
public sealed class SystemSounds
{
    /// <summary>The choice cursor moves.</summary>
    public string? Cursor { get; set; }

    /// <summary>A choice is picked.</summary>
    public string? Confirm { get; set; }

    /// <summary>A choice is cancelled with B.</summary>
    public string? Cancel { get; set; }
}

/// <summary>
/// A sampled instrument: a WAV file converted to BRR, an envelope, its tuning and volume.
/// </summary>
public sealed class Instrument
{
    public const int MiddleC = 60;

    public string Name { get; set; } = "Instrument";

    /// <summary>WAV file relative to the project folder (usually assets/audio/).</summary>
    public string Sample { get; set; } = string.Empty;

    /// <summary>How the WAV file becomes BRR data.</summary>
    public SampleSettings Conversion { get; set; } = new();

    /// <summary>
    /// MIDI note (0-127, 60 = middle C) at which the sample sounds at its recorded pitch;
    /// null takes the note from the WAV file's "smpl" chunk, or 60.
    /// </summary>
    public int? RootNote { get; set; }

    /// <summary>Fine tuning in cents (-100 .. 100).</summary>
    public int FineTune { get; set; }

    public Envelope Envelope { get; set; } = new();

    /// <summary>Instrument volume (0-127).</summary>
    public int Volume { get; set; } = 127;
}

public enum LoopMode
{
    /// <summary>The loop of the WAV file's "smpl" chunk, or none.</summary>
    FromFile,
    None,
    /// <summary><see cref="SampleSettings.LoopStart"/> .. <see cref="SampleSettings.LoopEnd"/>.</summary>
    Custom,
}

/// <summary>Options of the WAV to BRR conversion (see RetroForge.Compiler.Audio.SampleOptions).</summary>
public sealed class SampleSettings
{
    /// <summary>Target rate in Hz; null keeps the file's rate up to 32000 Hz.</summary>
    public int? SampleRate { get; set; }

    public LoopMode Loop { get; set; } = LoopMode.FromFile;

    /// <summary>First sample frame of a custom loop.</summary>
    public int LoopStart { get; set; }

    /// <summary>Sample frame after the custom loop (exclusive).</summary>
    public int LoopEnd { get; set; }

    public bool SnapToZeroCrossings { get; set; } = true;

    public double FadeInMs { get; set; }

    public double FadeOutMs { get; set; }

    /// <summary>Level change in dB before the conversion.</summary>
    public double GainDb { get; set; }

    public bool Normalize { get; set; }
}

public enum EnvelopeMode
{
    /// <summary>Attack, decay, sustain level and sustain rate (the S-DSP's ADSR unit).</summary>
    Adsr,
    /// <summary>A fixed level or a simple ramp (the S-DSP's GAIN register).</summary>
    Gain,
}

public enum GainMode
{
    /// <summary>A fixed level (<see cref="Envelope.GainValue"/> 0-127).</summary>
    Direct,
    LinearDecrease,
    ExponentialDecrease,
    LinearIncrease,
    /// <summary>Linear up to 3/4, then slower.</summary>
    BentIncrease,
}

/// <summary>
/// Volume envelope in the S-DSP's own terms (Book I, DSP registers ADSR1/ADSR2/GAIN): rates
/// are register values, higher = faster. Key-off always releases at the hardware's rate.
/// </summary>
public sealed class Envelope
{
    public EnvelopeMode Mode { get; set; } = EnvelopeMode.Adsr;

    /// <summary>Attack rate 0-15 (15 = at once).</summary>
    public int Attack { get; set; } = 15;

    /// <summary>Decay rate 0-7.</summary>
    public int Decay { get; set; } = 7;

    /// <summary>Sustain level 0-7: (level + 1) / 8 of full volume.</summary>
    public int SustainLevel { get; set; } = 7;

    /// <summary>Sustain rate 0-31 (0 = the level holds).</summary>
    public int SustainRate { get; set; }

    public GainMode GainMode { get; set; } = GainMode.Direct;

    /// <summary>Level 0-127 for <see cref="GainMode.Direct"/>, else rate 0-31.</summary>
    public int GainValue { get; set; } = 127;
}
