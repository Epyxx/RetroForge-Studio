// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;

namespace RetroForge.Compiler.Audio;

public enum MidiEventKind
{
    NoteOff,
    NoteOn,
    PolyPressure,
    Controller,
    Program,
    ChannelPressure,
    PitchBend,
    SysEx,
    Tempo,
    TimeSignature,
    TrackName,
    Marker,
    EndOfTrack,
    OtherMeta,
}

/// <summary>One event with its absolute time in the file's ticks.</summary>
public sealed record MidiEvent(long Tick, int Track, int Order, MidiEventKind Kind, int Channel = 0, int A = 0, int B = 0, string? Text = null);

/// <summary>A Standard MIDI File (format 0 or 1), its events sorted by time.</summary>
public sealed class MidiFile
{
    public required int Format { get; init; }

    /// <summary>Ticks per quarter note.</summary>
    public required int Division { get; init; }

    public required int TrackCount { get; init; }

    /// <summary>All events of all tracks, ordered by tick (and file order within a tick).</summary>
    public required IReadOnlyList<MidiEvent> Events { get; init; }

    /// <exception cref="InvalidDataException">Not a MIDI file, or one this reader does not support.</exception>
    public static MidiFile Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14 || !Tag(data, 0, "MThd"))
        {
            throw new InvalidDataException("This is not a MIDI file (MThd header missing).");
        }
        var headerLength = (int)ReadUInt32(data, 4);
        var format = ReadUInt16(data, 8);
        var tracks = ReadUInt16(data, 10);
        var division = ReadUInt16(data, 12);
        if (format > 1)
        {
            throw new InvalidDataException($"MIDI format {format} (independent patterns) is not supported; save the file as format 0 or 1.");
        }
        if ((division & 0x8000) != 0 || division == 0)
        {
            throw new InvalidDataException("MIDI files with SMPTE time code are not supported; save the file with ticks per quarter note.");
        }
        var events = new List<MidiEvent>();
        var position = 8 + headerLength;
        var track = 0;
        var order = 0;
        while (position + 8 <= data.Length && track < tracks)
        {
            var length = (int)Math.Min(ReadUInt32(data, position + 4), (uint)(data.Length - position - 8));
            if (Tag(data, position, "MTrk"))
            {
                ReadTrack(data.Slice(position + 8, length), track++, events, ref order);
            }
            position += 8 + length;
        }
        events.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));
        return new MidiFile { Format = format, Division = division, TrackCount = track, Events = events };
    }

    private static void ReadTrack(ReadOnlySpan<byte> data, int track, List<MidiEvent> events, ref int order)
    {
        var pos = 0;
        long tick = 0;
        var status = 0;
        while (pos < data.Length)
        {
            tick += ReadVlq(data, ref pos);
            if (pos >= data.Length)
            {
                break;
            }
            var first = data[pos];
            if (first >= 0x80)
            {
                pos++;
                if (first < 0xF0)
                {
                    status = first;
                }
            }
            else if (status == 0)
            {
                throw new InvalidDataException($"Track {track + 1}: data byte without a status at offset {pos}.");
            }
            else
            {
                first = (byte)status;                       // running status
            }
            if (first == 0xFF)
            {
                status = 0;
                var type = data[pos++];
                var length = (int)ReadVlq(data, ref pos);
                var body = data.Slice(pos, Math.Min(length, data.Length - pos));
                pos += length;
                var kind = type switch
                {
                    0x51 => MidiEventKind.Tempo,
                    0x58 => MidiEventKind.TimeSignature,
                    0x03 => MidiEventKind.TrackName,
                    0x06 => MidiEventKind.Marker,
                    0x2F => MidiEventKind.EndOfTrack,
                    _ => MidiEventKind.OtherMeta,
                };
                var a = kind switch
                {
                    MidiEventKind.Tempo when body.Length >= 3 => body[0] << 16 | body[1] << 8 | body[2],
                    MidiEventKind.TimeSignature when body.Length >= 2 => body[0],
                    _ => type,
                };
                var b = kind == MidiEventKind.TimeSignature && body.Length >= 2 ? 1 << body[1] : 0;
                var text = kind is MidiEventKind.TrackName or MidiEventKind.Marker ? Encoding.Latin1.GetString(body) : null;
                events.Add(new MidiEvent(tick, track, order++, kind, A: a, B: b, Text: text));
                if (kind == MidiEventKind.EndOfTrack)
                {
                    return;
                }
                continue;
            }
            if (first is 0xF0 or 0xF7)
            {
                status = 0;
                var length = (int)ReadVlq(data, ref pos);
                pos += length;
                events.Add(new MidiEvent(tick, track, order++, MidiEventKind.SysEx));
                continue;
            }
            var channel = first & 0x0F;
            var command = first & 0xF0;
            int d1 = Byte(data, ref pos), d2 = command is 0xC0 or 0xD0 ? 0 : Byte(data, ref pos);
            var kindOf = command switch
            {
                0x80 => MidiEventKind.NoteOff,
                0x90 => d2 == 0 ? MidiEventKind.NoteOff : MidiEventKind.NoteOn,
                0xA0 => MidiEventKind.PolyPressure,
                0xB0 => MidiEventKind.Controller,
                0xC0 => MidiEventKind.Program,
                0xD0 => MidiEventKind.ChannelPressure,
                _ => MidiEventKind.PitchBend,
            };
            events.Add(new MidiEvent(tick, track, order++, kindOf, channel, d1, d2));
        }
    }

    private static int Byte(ReadOnlySpan<byte> data, ref int pos) => pos < data.Length ? data[pos++] & 0x7F : 0;

    private static long ReadVlq(ReadOnlySpan<byte> data, ref int pos)
    {
        long value = 0;
        for (var i = 0; i < 4 && pos < data.Length; i++)
        {
            var b = data[pos++];
            value = value << 7 | (uint)(b & 0x7F);
            if ((b & 0x80) == 0)
            {
                break;
            }
        }
        return value;
    }

    private static bool Tag(ReadOnlySpan<byte> data, int offset, string tag) =>
        offset + 4 <= data.Length && data[offset] == tag[0] && data[offset + 1] == tag[1] && data[offset + 2] == tag[2] && data[offset + 3] == tag[3];

    private static int ReadUInt16(ReadOnlySpan<byte> data, int offset) => data[offset] << 8 | data[offset + 1];

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        (uint)(data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3]);
}

/// <summary>General MIDI program names, for import reports.</summary>
public static class GeneralMidi
{
    public static readonly IReadOnlyList<string> Programs =
    [
        "Acoustic Grand Piano", "Bright Acoustic Piano", "Electric Grand Piano", "Honky-tonk Piano", "Electric Piano 1", "Electric Piano 2", "Harpsichord", "Clavinet",
        "Celesta", "Glockenspiel", "Music Box", "Vibraphone", "Marimba", "Xylophone", "Tubular Bells", "Dulcimer",
        "Drawbar Organ", "Percussive Organ", "Rock Organ", "Church Organ", "Reed Organ", "Accordion", "Harmonica", "Tango Accordion",
        "Acoustic Guitar (nylon)", "Acoustic Guitar (steel)", "Electric Guitar (jazz)", "Electric Guitar (clean)", "Electric Guitar (muted)", "Overdriven Guitar", "Distortion Guitar", "Guitar Harmonics",
        "Acoustic Bass", "Electric Bass (finger)", "Electric Bass (pick)", "Fretless Bass", "Slap Bass 1", "Slap Bass 2", "Synth Bass 1", "Synth Bass 2",
        "Violin", "Viola", "Cello", "Contrabass", "Tremolo Strings", "Pizzicato Strings", "Orchestral Harp", "Timpani",
        "String Ensemble 1", "String Ensemble 2", "Synth Strings 1", "Synth Strings 2", "Choir Aahs", "Voice Oohs", "Synth Voice", "Orchestra Hit",
        "Trumpet", "Trombone", "Tuba", "Muted Trumpet", "French Horn", "Brass Section", "Synth Brass 1", "Synth Brass 2",
        "Soprano Sax", "Alto Sax", "Tenor Sax", "Baritone Sax", "Oboe", "English Horn", "Bassoon", "Clarinet",
        "Piccolo", "Flute", "Recorder", "Pan Flute", "Blown Bottle", "Shakuhachi", "Whistle", "Ocarina",
        "Lead 1 (square)", "Lead 2 (sawtooth)", "Lead 3 (calliope)", "Lead 4 (chiff)", "Lead 5 (charang)", "Lead 6 (voice)", "Lead 7 (fifths)", "Lead 8 (bass + lead)",
        "Pad 1 (new age)", "Pad 2 (warm)", "Pad 3 (polysynth)", "Pad 4 (choir)", "Pad 5 (bowed)", "Pad 6 (metallic)", "Pad 7 (halo)", "Pad 8 (sweep)",
        "FX 1 (rain)", "FX 2 (soundtrack)", "FX 3 (crystal)", "FX 4 (atmosphere)", "FX 5 (brightness)", "FX 6 (goblins)", "FX 7 (echoes)", "FX 8 (sci-fi)",
        "Sitar", "Banjo", "Shamisen", "Koto", "Kalimba", "Bagpipe", "Fiddle", "Shanai",
        "Tinkle Bell", "Agogo", "Steel Drums", "Woodblock", "Taiko Drum", "Melodic Tom", "Synth Drum", "Reverse Cymbal",
        "Guitar Fret Noise", "Breath Noise", "Seashore", "Bird Tweet", "Telephone Ring", "Helicopter", "Applause", "Gunshot",
    ];
}
