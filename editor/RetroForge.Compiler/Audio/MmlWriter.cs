// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace RetroForge.Compiler.Audio;

/// <summary>
/// Writes a <see cref="Song"/> as RetroForge MML that <see cref="MmlParser"/> reads back to the
/// same commands: a default length per track, octave steps with &gt; and &lt;, lengths as note
/// values (ties for the rest), one line per bar.
/// </summary>
public static class MmlWriter
{
    private static readonly string[] NoteNames = ["c", "c+", "d", "d+", "e", "f", "f+", "g", "g+", "a", "a+", "b"];

    /// <summary>Note values in ticks and how MML writes them, largest first.</summary>
    private static readonly (int Ticks, string Text)[] Lengths =
    [
        (192, "1"), (144, "2."), (96, "2"), (72, "4."), (64, "3"), (48, "4"), (36, "8."), (32, "6"), (24, "8"),
        (18, "16."), (16, "12"), (12, "16"), (9, "32."), (8, "24"), (6, "32"), (4, "48"), (3, "64"), (2, "96"), (1, "192"),
    ];

    /// <param name="instrumentNames">Names to write instead of numbers (when they are known).</param>
    /// <param name="barTicks">Length of a bar for the line breaks (192 = 4/4).</param>
    public static string Write(Song song, IReadOnlyList<string>? instrumentNames = null, int barTicks = Song.TicksPerWhole)
    {
        var text = new StringBuilder();
        if (song.Title is { Length: > 0 } title)
        {
            text.Append("#title ").Append(title).Append('\n');
        }
        text.Append("#tempo ").Append(Number(song.Tempo)).Append('\n');
        var echo = song.Echo;
        if (echo.Delay != 0 || echo.Feedback != 0 || echo.VolumeLeft != 0 || echo.VolumeRight != 0)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"#echo delay={echo.Delay} feedback={echo.Feedback} left={echo.VolumeLeft} right={echo.VolumeRight}\n");
        }
        if (!echo.Fir.SequenceEqual(new SongEcho().Fir))
        {
            text.Append("#fir ").Append(string.Join(' ', echo.Fir.Select(c => c.ToString(CultureInfo.InvariantCulture)))).Append('\n');
        }
        foreach (var track in song.Tracks)
        {
            text.Append('\n');
            WriteTrack(text, track, instrumentNames, Math.Max(1, barTicks));
        }
        return text.ToString();
    }

    private static void WriteTrack(StringBuilder text, SongTrack track, IReadOnlyList<string>? instruments, int barTicks)
    {
        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"#{track.Number}");
        var defaultTicks = track.Commands
            .Select(c => c switch { NoteCommand n => n.Ticks, RestCommand r => r.Ticks, _ => 0 })
            .Where(t => Lengths.Any(l => l.Ticks == t))
            .GroupBy(t => t).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).Select(g => g.Key).FirstOrDefault();
        if (defaultTicks == 0)
        {
            defaultTicks = Song.TicksPerQuarter;
        }
        else
        {
            line.Append(" l").Append(Lengths.First(l => l.Ticks == defaultTicks).Text);
        }
        int? octave = null;
        long position = 0;
        void Token(string token)
        {
            line.Append(' ').Append(token);
        }
        void Flush()
        {
            text.Append(line).Append('\n');
            line.Clear().Append("  ");
        }
        for (var i = 0; i < track.Commands.Count; i++)
        {
            if (i == track.LoopPoint)
            {
                Token("/");
            }
            switch (track.Commands[i])
            {
                case NoteCommand note:
                {
                    var noteOctave = note.Key / 12 - 1;
                    if (octave != noteOctave)
                    {
                        Token(octave == noteOctave - 1 ? ">" : octave == noteOctave + 1 ? "<" : Inv($"o{noteOctave}"));
                        octave = noteOctave;
                    }
                    Token(NoteNames[note.Key % 12] + Length(note.Ticks, defaultTicks) + (note.Slur ? "&" : ""));
                    position += note.Ticks;
                    break;
                }
                case RestCommand rest:
                    Token("r" + Length(rest.Ticks, defaultTicks));
                    position += rest.Ticks;
                    break;
                case InstrumentCommand c:
                    Token(Instrument(c.Number, instruments));
                    break;
                case VolumeCommand c:
                    Token(Inv($"v{c.Volume}"));
                    break;
                case PanCommand c:
                    Token(Inv($"p{c.Pan}"));
                    break;
                case GateCommand c:
                    Token(Inv($"q{c.Eighths}"));
                    break;
                case TempoCommand c:
                    Token("t" + Number(c.Bpm));
                    break;
                case EchoCommand c:
                    Token(c.On ? "E1" : "E0");
                    break;
                case LoopStartCommand:
                    Token("[");
                    break;
                case LoopBreakCommand:
                    Token("|");
                    break;
                case LoopEndCommand:
                    Token(Inv($"]{((LoopStartCommand)track.Commands[FindLoopStart(track.Commands, i)]).Count}"));
                    break;
            }
            var bar = track.Commands[i] is NoteCommand or RestCommand && position % barTicks == 0 && i + 1 < track.Commands.Count;
            if (bar)
            {
                Flush();
            }
        }
        if (track.LoopPoint == track.Commands.Count)
        {
            Token("/");
        }
        if (line.ToString().Trim().Length > 0)
        {
            text.Append(line).Append('\n');
        }
    }

    private static int FindLoopStart(IReadOnlyList<SongCommand> commands, int end)
    {
        var depth = 0;
        for (var i = end - 1; i >= 0; i--)
        {
            if (commands[i] is LoopEndCommand)
            {
                depth++;
            }
            else if (commands[i] is LoopStartCommand && depth-- == 0)
            {
                return i;
            }
        }
        throw new InvalidOperationException("loop end without start");
    }

    /// <summary>"" for the default length, else a note value, or note values joined with ties.</summary>
    public static string Length(int ticks, int defaultTicks)
    {
        if (ticks == defaultTicks)
        {
            return string.Empty;
        }
        var parts = new List<string>();
        var left = ticks;
        while (left > 0)
        {
            var (size, value) = Lengths.First(l => l.Ticks <= left);
            parts.Add(parts.Count == 0 && size == defaultTicks ? string.Empty : value);
            left -= size;
        }
        return string.Join("^", parts);
    }

    private static string Instrument(int number, IReadOnlyList<string>? names)
    {
        if (names is null || number >= names.Count)
        {
            return Inv($"@{number}");
        }
        var name = names[number];
        var plain = name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
        return plain ? "@" + name : name.Contains('"', StringComparison.Ordinal) ? Inv($"@{number}") : $"@\"{name}\"";
    }

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
