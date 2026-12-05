// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Audio;

/// <summary>
/// The sound driver's integer arithmetic in C#, value for value (engine/spc/driver.s): tests
/// compare the driver's DSP registers with it, and the offline renderer uses it.
/// </summary>
public static class DriverModel
{
    /// <summary>Volume, panning and gate of a track before its first command.</summary>
    public const int DefaultVolume = SongPlayer.DefaultVolume;
    public const int DefaultPan = SongPlayer.DefaultPan;
    public const int DefaultGate = SongPlayer.DefaultGate;

    /// <summary>16384 · 2^(i/12) for i = 0..12 (the driver's PitchTable).</summary>
    public static readonly IReadOnlyList<int> SemitoneTable =
        [.. Enumerable.Range(0, 13).Select(i => (int)Math.Round(16384 * Math.Pow(2, i / 12.0)))];

    /// <summary>
    /// Pitch register for a note: u = note + transpose + 132 gives octave u / 12 (16 = middle C's
    /// octave) and semitone u % 12; the semitone value is interpolated by fine/256 towards the
    /// next one and shifted right by 18 − octave. Above $3FFF the pitch is clamped, far below it is 0.
    /// </summary>
    public static int Pitch(int note, int transpose, int fine)
    {
        var u = note + transpose + 132;
        if (u < 0)
        {
            return 0;
        }
        var octave = u / 12;
        var semitone = u % 12;
        var step = SemitoneTable[semitone + 1] - SemitoneTable[semitone];
        var value = SemitoneTable[semitone] + (step * fine >> 8);
        var shift = 18 - octave;
        return shift <= 0 ? InstrumentCompiler.MaxPitch : shift >= 16 ? 0 : value >> shift;
    }

    /// <summary>The driver's pitch for an instrument table entry (bytes 4 and 5).</summary>
    public static int Pitch(byte[] entry, int note) => Pitch(note, (sbyte)entry[4], entry[5]);

    /// <summary>
    /// Voice volumes: v = track volume · instrument volume / 128, then left = v · min(127,
    /// 2·(127 − pan)) / 128 and right = v · min(127, 2·pan) / 128 (all divisions round down).
    /// Centre panning keeps both sides almost at full volume; no value is ever negative.
    /// </summary>
    public static (int Left, int Right) Volume(int trackVolume, int instrumentVolume, int pan)
    {
        var v = trackVolume * instrumentVolume >> 7;
        var left = Math.Min(127, 2 * (127 - pan));
        var right = Math.Min(127, 2 * pan);
        return (v * left >> 7, v * right >> 7);
    }

    /// <summary>Ticks a note sounds before its key-off: duration · gate / 8, at least 1.</summary>
    public static int GateTicks(int duration, int gate) => Math.Max(1, duration * gate >> 3);

    /// <summary>
    /// Fade speed for APU_FADE: the music level falls from $FF00 by this much every 2 ms, so
    /// the fade takes <paramref name="seconds"/>; voice volumes are scaled by level / 256.
    /// </summary>
    public static int FadeSpeed(double seconds) =>
        (int)Math.Clamp(Math.Round(0xFF00 / (seconds * 500)), 1, 0xFFFF);

    /// <summary>A volume while the music fades (level = high byte of the fade level).</summary>
    public static int Faded(int volume, int level) => volume * level >> 8;

    /// <summary>
    /// Timer 0 steps (2 ms) the driver waits after setting EDL before echo writes start: 240 ms
    /// plus one step for any delay. The DSP takes a new EDL only when its echo position reaches
    /// the end of the old buffer (up to 15 × 16 ms; after power-on EDL can hold any value).
    /// </summary>
    public static int EchoWaitSteps(int delay) => delay == 0 ? 0 : 121;
}
