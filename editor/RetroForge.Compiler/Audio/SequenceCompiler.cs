// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Audio;

/// <summary>
/// A song in the driver's sequence format, built for address 0: <see cref="Fixups"/> lists
/// the words that hold addresses, so <see cref="Relocate"/> can move it to its ARAM address.
/// </summary>
public sealed class CompiledSong
{
    public required byte[] Data { get; init; }

    /// <summary>Offsets of the address words (song-relative values).</summary>
    public required IReadOnlyList<int> Fixups { get; init; }

    public int Size => Data.Length;

    /// <summary>The song for ARAM address <paramref name="address"/>.</summary>
    public byte[] Relocate(int address)
    {
        var data = (byte[])Data.Clone();
        foreach (var offset in Fixups)
        {
            var value = (data[offset] | data[offset + 1] << 8) + address;
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
        }
        return data;
    }
}

/// <summary>
/// Turns a <see cref="Song"/> into the driver's compact sequence bytecode: a 27-byte header
/// (format version, tempo value, echo registers, six track addresses), then one byte stream
/// per track with the opcodes below.
/// </summary>
public static class SequenceCompiler
{
    public const byte FormatVersion = 1;
    public const int HeaderSize = 27;

    public const byte End = 0x00;
    public const byte MaxShortDuration = 0x7F;
    public const byte FirstNote = 0x80;
    public const byte Rest = 0xE0;
    public const byte LongDuration = 0xE1;
    public const byte SetInstrument = 0xE2;
    public const byte SetVolume = 0xE3;
    public const byte SetPan = 0xE4;
    public const byte SetGate = 0xE5;
    public const byte Slur = 0xE6;
    public const byte SetTempo = 0xE7;
    public const byte LoopStart = 0xE8;
    public const byte LoopEnd = 0xE9;
    public const byte LoopBreak = 0xEA;
    public const byte EchoOn = 0xEB;
    public const byte EchoOff = 0xEC;
    public const byte Jump = 0xED;

    /// <summary>The driver's tempo timer: timer 0 counts every 2 ms (divider 16 of 8 kHz).</summary>
    public const double TimerHz = 500;

    /// <summary>
    /// The 16-bit tempo value: the driver adds it to a 16-bit counter every 2 ms and plays a
    /// tick on each carry, so ticks per second = 500 · value / 65536.
    /// </summary>
    public static int TempoValue(double bpm) =>
        (int)Math.Clamp(Math.Round(bpm * Song.TicksPerQuarter / 60.0 / TimerHz * 65536), 1, 65535);

    public const int EffectHeaderSize = 7;

    /// <summary>
    /// A sound effect: priority, tempo value (word), then the addresses of track 1 and 2
    /// (0 = none), then the track streams.
    /// </summary>
    public static CompiledSong CompileEffect(Song effect)
    {
        var data = new List<byte>(64) { (byte)effect.Priority };
        var fixups = new List<int>();
        AddWord(data, TempoValue(effect.Tempo));
        data.AddRange(new byte[Song.MaxEffectTracks * 2]);
        foreach (var track in effect.Tracks)
        {
            var at = 3 + (track.Number - 1) * 2;
            data[at] = (byte)data.Count;
            data[at + 1] = (byte)(data.Count >> 8);
            fixups.Add(at);
            CompileTrack(track, data, fixups);
        }
        return new CompiledSong { Data = [.. data], Fixups = fixups };
    }

    /// <summary>
    /// All sound effects for the driver: count, one address per effect, then the effects.
    /// </summary>
    public static CompiledSong EffectTable(IReadOnlyList<CompiledSong> effects)
    {
        var data = new List<byte> { (byte)effects.Count };
        var fixups = new List<int>();
        data.AddRange(new byte[effects.Count * 2]);
        for (var i = 0; i < effects.Count; i++)
        {
            var start = data.Count;
            data[1 + i * 2] = (byte)start;
            data[2 + i * 2] = (byte)(start >> 8);
            fixups.Add(1 + i * 2);
            data.AddRange(effects[i].Data);
            foreach (var offset in effects[i].Fixups)       // the effect's addresses move with it
            {
                var value = (data[start + offset] | data[start + offset + 1] << 8) + start;
                data[start + offset] = (byte)value;
                data[start + offset + 1] = (byte)(value >> 8);
                fixups.Add(start + offset);
            }
        }
        return new CompiledSong { Data = [.. data], Fixups = fixups };
    }

    public static CompiledSong Compile(Song song)
    {
        var data = new List<byte>(256);
        var fixups = new List<int>();
        data.Add(FormatVersion);
        AddWord(data, TempoValue(song.Tempo));
        var echo = song.Echo;
        data.Add((byte)echo.Delay);
        data.Add((byte)(sbyte)echo.Feedback);
        data.Add((byte)(sbyte)echo.VolumeLeft);
        data.Add((byte)(sbyte)echo.VolumeRight);
        data.AddRange(echo.Fir.Select(c => (byte)(sbyte)c));
        var pointers = data.Count;
        data.AddRange(new byte[Song.MaxTracks * 2]);
        System.Diagnostics.Debug.Assert(data.Count == HeaderSize);

        foreach (var track in song.Tracks)
        {
            var start = data.Count;
            data[pointers + (track.Number - 1) * 2] = (byte)start;
            data[pointers + (track.Number - 1) * 2 + 1] = (byte)(start >> 8);
            fixups.Add(pointers + (track.Number - 1) * 2);
            CompileTrack(track, data, fixups);
        }
        return new CompiledSong { Data = [.. data], Fixups = fixups };
    }

    private static void CompileTrack(SongTrack track, List<byte> data, List<int> fixups)
    {
        var duration = -1;                                  // what the driver holds; -1 = unknown
        var loopPoint = -1;
        var breaks = new Stack<List<int>>();                // break address words per open loop
        var commands = track.Commands;
        for (var i = 0; i <= commands.Count; i++)
        {
            if (i == track.LoopPoint)
            {
                loopPoint = data.Count;
                duration = -1;                              // reached from the end of the track too
            }
            if (i == commands.Count)
            {
                break;
            }
            switch (commands[i])
            {
                case NoteCommand n:
                    Duration(n.Ticks);
                    if (n.Slur)
                    {
                        data.Add(Slur);
                    }
                    data.Add((byte)(FirstNote + n.Key - Song.LowestNote));
                    break;
                case RestCommand r:
                    Duration(r.Ticks);
                    data.Add(Rest);
                    break;
                case InstrumentCommand c:
                    data.AddRange([SetInstrument, (byte)c.Number]);
                    break;
                case VolumeCommand c:
                    data.AddRange([SetVolume, (byte)c.Volume]);
                    break;
                case PanCommand c:
                    data.AddRange([SetPan, (byte)c.Pan]);
                    break;
                case GateCommand c:
                    data.AddRange([SetGate, (byte)c.Eighths]);
                    break;
                case TempoCommand c:
                    data.Add(SetTempo);
                    AddWord(data, TempoValue(c.Bpm));
                    break;
                case EchoCommand c:
                    data.Add(c.On ? EchoOn : EchoOff);
                    break;
                case LoopStartCommand c:
                    data.AddRange([LoopStart, (byte)c.Count]);
                    breaks.Push([]);
                    duration = -1;                          // the loop end jumps back here
                    break;
                case LoopBreakCommand:
                    data.Add(LoopBreak);
                    breaks.Peek().Add(data.Count);
                    AddWord(data, 0);
                    break;
                case LoopEndCommand:
                    data.Add(LoopEnd);
                    foreach (var at in breaks.Pop())
                    {
                        data[at] = (byte)data.Count;
                        data[at + 1] = (byte)(data.Count >> 8);
                        fixups.Add(at);
                    }
                    duration = -1;                          // after the loop: from the end or from a break
                    break;
            }
        }
        if (loopPoint >= 0)
        {
            data.Add(Jump);
            fixups.Add(data.Count);
            AddWord(data, loopPoint);
        }
        else
        {
            data.Add(End);
        }

        void Duration(int ticks)
        {
            if (ticks == duration)
            {
                return;
            }
            if (ticks <= MaxShortDuration)
            {
                data.Add((byte)ticks);
            }
            else
            {
                data.Add(LongDuration);
                AddWord(data, ticks);
            }
            duration = ticks;
        }
    }

    private static void AddWord(List<byte> data, int value)
    {
        data.Add((byte)value);
        data.Add((byte)(value >> 8));
    }
}
