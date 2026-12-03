// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

/// <summary>A problem in an MML file, with its position (1-based).</summary>
public sealed record MmlError(string File, int Line, int Column, string Message)
{
    public override string ToString() => Invariant($"{File}({Line},{Column}): {Message}");
}

public sealed class MmlResult
{
    public required Song Song { get; init; }

    public required IReadOnlyList<MmlError> Errors { get; init; }

    public bool Success => Errors.Count == 0;
}

/// <summary>
/// Reads RetroForge's MML dialect into a <see cref="Song"/>.
/// Octave, default length and transposition are read in order (they do not change between
/// loop passes); ties are added to the note before them. Errors name line and column and the
/// parser goes on, so one run reports every problem.
/// </summary>
public static class MmlParser
{
    public const int MaxLoopDepth = 4;
    public const double MinTempo = 10;
    public const double MaxTempo = 600;
    private const int MaxErrors = 50;

    /// <param name="instrumentNames">The project's instruments in order; null skips the instrument check.</param>
    /// <param name="effect">
    /// A sound effect: tracks #1 and #2 only, a #priority setting, no echo settings and no loop point.
    /// </param>
    public static MmlResult Parse(string text, string fileName, IReadOnlyList<string>? instrumentNames = null, bool effect = false)
    {
        var parser = new Parser(fileName, instrumentNames, effect);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length && parser.Errors.Count < MaxErrors; i++)
        {
            parser.ParseLine(lines[i], i + 1);
        }
        parser.Finish();
        return new MmlResult { Song = parser.Song, Errors = parser.Errors };
    }

    private sealed class TrackState(SongTrack track)
    {
        public SongTrack Track { get; } = track;
        public int Octave { get; set; } = 4;
        public int DefaultTicks { get; set; } = Song.TicksPerQuarter;
        public int Transpose { get; set; }
        public Stack<(int Index, int Line, int Column)> Loops { get; } = new();

        /// <summary>Index of the note or rest a tie may extend (nothing else came after it).</summary>
        public int? TieTarget { get; set; }

        /// <summary>Position of an '&amp;' that still waits for its note.</summary>
        public (int Line, int Column)? Slur { get; set; }

        public (int Line, int Column)? LoopPointAt { get; set; }
    }

    private sealed class Parser(string file, IReadOnlyList<string>? instruments, bool effect)
    {
        private readonly Dictionary<int, TrackState> _tracks = [];
        private TrackState? _current;
        private string _line = string.Empty;
        private int _lineNumber;
        private int _pos;

        public Song Song { get; } = new();

        public List<MmlError> Errors { get; } = [];

        private void Error(int column, string message)
        {
            if (Errors.Count < MaxErrors)
            {
                Errors.Add(new MmlError(file, _lineNumber, column, message));
            }
        }

        public void ParseLine(string line, int number)
        {
            _line = StripComment(line);
            _lineNumber = number;
            _pos = 0;
            SkipSpace();
            if (Peek() == '#')
            {
                var start = _pos;
                _pos++;
                if (char.IsAsciiDigit(Peek()))
                {
                    var trackNumber = ReadDigits();
                    var maxTracks = effect ? Song.MaxEffectTracks : Song.MaxTracks;
                    if (trackNumber < 1 || trackNumber > maxTracks)
                    {
                        Error(start + 1, effect
                            ? Invariant($"track #{trackNumber} does not exist: sound effects have tracks #1 and #2.")
                            : Invariant($"track #{trackNumber} does not exist: use #1 to #{Song.MaxTracks}."));
                        _current = null;
                        return;
                    }
                    if (!_tracks.TryGetValue(trackNumber, out var state))
                    {
                        state = new TrackState(new SongTrack(trackNumber));
                        _tracks[trackNumber] = state;
                    }
                    _current = state;
                }
                else
                {
                    Directive(start);
                    return;
                }
            }
            while (true)
            {
                SkipSpace();
                if (_pos >= _line.Length)
                {
                    return;
                }
                if (_current is null)
                {
                    Error(_pos + 1, Invariant($"music must follow a track header (#1 to #{Song.MaxTracks})."));
                    return;
                }
                Command(_current);
            }
        }

        private static string StripComment(string line)
        {
            var quoted = false;
            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] == '"')
                {
                    quoted = !quoted;
                }
                else if (line[i] == ';' && !quoted)
                {
                    return line[..i];
                }
            }
            return line;
        }

        // --- directives ---

        private void Directive(int start)
        {
            var name = ReadWord().ToLowerInvariant();
            SkipSpace();
            var argsColumn = _pos + 1;
            var args = _line[_pos..].Trim();
            switch (name)
            {
                case "title":
                    Song.Title = args.Trim('"');
                    break;
                case "tempo":
                    if (double.TryParse(args, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) && bpm is >= MinTempo and <= MaxTempo)
                    {
                        Song.Tempo = bpm;
                    }
                    else
                    {
                        Error(argsColumn, Invariant($"#tempo needs a tempo from {MinTempo} to {MaxTempo} quarter notes per minute."));
                    }
                    break;
                case "priority" when effect:
                    if (int.TryParse(args, NumberStyles.None, CultureInfo.InvariantCulture, out var priority) && priority is >= 0 and <= 255)
                    {
                        Song.Priority = priority;
                    }
                    else
                    {
                        Error(argsColumn, "#priority needs a number from 0 to 255.");
                    }
                    break;
                case "echo" or "fir" when effect:
                    Error(start + 1, $"#{name} is a song setting; a sound effect uses the echo of the song (E1 turns it on).");
                    break;
                case "echo":
                    EchoDirective(args, argsColumn);
                    break;
                case "fir":
                    var values = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var fir = values.Select(v => int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var c) && c is >= -128 and <= 127 ? c : (int?)null).ToList();
                    if (fir.Count != 8 || fir.Any(c => c is null))
                    {
                        Error(argsColumn, "#fir needs 8 filter values from -128 to 127.");
                    }
                    else
                    {
                        Song.Echo.Fir = [.. fir.Select(c => c!.Value)];
                    }
                    break;
                default:
                    var known = effect ? "#title, #tempo, #priority" : "#title, #tempo, #echo, #fir";
                    Error(start + 1, name.Length == 0
                        ? $"'#' starts a track ({(effect ? "#1 or #2" : "#1 to #6")}) or a setting ({known})."
                        : $"unknown setting #{name} (known: {known}).");
                    break;
            }
        }

        private void EchoDirective(string args, int column)
        {
            var echo = Song.Echo;
            echo.Line = _lineNumber;
            foreach (var part in args.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);
                if (pair.Length != 2 || !int.TryParse(pair[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                {
                    Error(column, $"#echo expects name=value pairs (delay, feedback, volume, left, right), not '{part}'.");
                    continue;
                }
                var (min, max) = pair[0].ToLowerInvariant() switch
                {
                    "delay" => (0, 15),
                    "feedback" or "volume" or "left" or "right" => (-128, 127),
                    _ => (1, 0),
                };
                if (min > max)
                {
                    Error(column, $"unknown echo setting '{pair[0]}' (known: delay, feedback, volume, left, right).");
                    continue;
                }
                if (value < min || value > max)
                {
                    Error(column, Invariant($"echo {pair[0]} {value} is outside {min} .. {max}."));
                    continue;
                }
                switch (pair[0].ToLowerInvariant())
                {
                    case "delay": echo.Delay = value; break;
                    case "feedback": echo.Feedback = value; break;
                    case "volume": echo.VolumeLeft = echo.VolumeRight = value; break;
                    case "left": echo.VolumeLeft = value; break;
                    default: echo.VolumeRight = value; break;
                }
            }
        }

        // --- music ---

        private void Command(TrackState state)
        {
            var column = _pos + 1;
            var c = _line[_pos++];
            switch (c)
            {
                case >= 'a' and <= 'g':
                    Note(state, c, column);
                    break;
                case 'r':
                    if (Length(state, column, required: false) is { } rest)
                    {
                        Add(state, new RestCommand(rest), column);
                        state.TieTarget = state.Track.Commands.Count - 1;
                        if (state.Slur is not null)
                        {
                            Error(column, "'&' must be followed by a note, not a rest.");
                            state.Slur = null;
                        }
                    }
                    break;
                case '^':
                    Tie(state, column);
                    break;
                case '&':
                    if (state.TieTarget is { } target && state.Track.Commands[target] is NoteCommand note)
                    {
                        state.Track.Commands[target] = note with { Slur = true };
                        state.Slur = (_lineNumber, column);
                    }
                    else
                    {
                        Error(column, "'&' must come right after a note.");
                    }
                    break;
                case 'o':
                    if (Number(column, "o", 0, 8) is { } octave)
                    {
                        state.Octave = octave;
                    }
                    break;
                case '>':
                    state.Octave++;
                    break;
                case '<':
                    state.Octave--;
                    break;
                case 'l':
                    if (Length(state, column, required: true) is { } length)
                    {
                        state.DefaultTicks = length;
                    }
                    break;
                case 'k':
                    if (Number(column, "k", -48, 48, signed: true) is { } transpose)
                    {
                        state.Transpose = transpose;
                    }
                    break;
                case 't':
                    Tempo(state, column);
                    break;
                case 'v':
                    if (Number(column, "v", 0, 127) is { } volume)
                    {
                        Add(state, new VolumeCommand(volume), column);
                    }
                    break;
                case 'p':
                    if (Number(column, "p", 0, 127) is { } pan)
                    {
                        Add(state, new PanCommand(pan), column);
                    }
                    break;
                case 'q':
                    if (Number(column, "q", 1, 8) is { } gate)
                    {
                        Add(state, new GateCommand(gate), column);
                    }
                    break;
                case '@':
                    Instrument(state, column);
                    break;
                case 'E':
                    if (Peek() is '0' or '1')
                    {
                        Add(state, new EchoCommand(_line[_pos++] == '1'), column);
                    }
                    else
                    {
                        Error(column, "'E' needs 1 (echo on) or 0 (echo off).");
                    }
                    break;
                case '[':
                    if (state.Loops.Count >= MaxLoopDepth)
                    {
                        Error(column, Invariant($"loops can be nested {MaxLoopDepth} deep at most."));
                    }
                    state.Loops.Push((state.Track.Commands.Count, _lineNumber, column));
                    Add(state, new LoopStartCommand(2), column);
                    break;
                case '|':
                    if (state.Loops.Count == 0)
                    {
                        Error(column, "'|' (leave on the last pass) only works inside a loop [ ... ].");
                    }
                    else
                    {
                        Add(state, new LoopBreakCommand(), column);
                    }
                    break;
                case ']':
                    LoopEnd(state, column);
                    break;
                case '/' when effect:
                    Error(column, "a sound effect cannot loop forever ('/'); use a loop [ ... ]n.");
                    break;
                case '/':
                    if (state.LoopPointAt is not null)
                    {
                        Error(column, Invariant($"track #{state.Track.Number} already has a loop point '/'."));
                    }
                    else if (state.Loops.Count > 0)
                    {
                        Error(column, "the loop point '/' cannot be inside a loop [ ... ].");
                    }
                    else
                    {
                        state.Track.LoopPoint = state.Track.Commands.Count;
                        state.LoopPointAt = (_lineNumber, column);
                        state.TieTarget = null;
                    }
                    break;
                default:
                    Error(column, $"unknown command '{c}'.");
                    break;
            }
        }

        private void Note(TrackState state, char letter, int column)
        {
            int[] semitones = [9, 11, 0, 2, 4, 5, 7];               // a b c d e f g
            var key = (state.Octave + 1) * 12 + semitones[letter - 'a'] + state.Transpose;
            while (Peek() is '+' or '#' or '-')
            {
                key += _line[_pos++] == '-' ? -1 : 1;
            }
            if (Length(state, column, required: false) is not { } ticks)
            {
                return;
            }
            if (key is < Song.LowestNote or > Song.HighestNote)
            {
                Error(column, Invariant($"the note is out of range ({NoteName(key)}; RetroForge songs go from C0 to B7)."));
                return;
            }
            Add(state, new NoteCommand(key, ticks), column);
            state.TieTarget = state.Track.Commands.Count - 1;
            state.Slur = null;
        }

        private static string NoteName(int key)
        {
            string[] names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
            return Invariant($"{names[((key % 12) + 12) % 12]}{(int)Math.Floor(key / 12.0) - 1}");
        }

        private void Tie(TrackState state, int column)
        {
            if (Length(state, column, required: false) is not { } ticks)
            {
                return;
            }
            if (state.TieTarget is not { } target || state.Slur is not null)
            {
                Error(column, "'^' (tie) must follow a note or a rest directly.");
                return;
            }
            state.Track.Commands[target] = state.Track.Commands[target] switch
            {
                NoteCommand n => n with { Ticks = n.Ticks + ticks },
                RestCommand r => r with { Ticks = r.Ticks + ticks },
                var other => other,
            };
        }

        private void Tempo(TrackState state, int column)
        {
            var start = _pos;
            while (char.IsAsciiDigit(Peek()) || Peek() == '.')
            {
                _pos++;
            }
            if (double.TryParse(_line[start.._pos], NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) && bpm is >= MinTempo and <= MaxTempo)
            {
                Add(state, new TempoCommand(bpm), column);
            }
            else
            {
                Error(column, Invariant($"'t' needs a tempo from {MinTempo} to {MaxTempo} quarter notes per minute."));
            }
        }

        private void Instrument(TrackState state, int column)
        {
            int? number = null;
            string? name = null;
            if (char.IsAsciiDigit(Peek()))
            {
                number = ReadDigits();
            }
            else if (Peek() == '"')
            {
                var end = _line.IndexOf('"', _pos + 1);
                if (end < 0)
                {
                    Error(column, "the instrument name has no closing '\"'.");
                    _pos = _line.Length;
                    return;
                }
                name = _line[(_pos + 1)..end];
                _pos = end + 1;
            }
            else
            {
                name = ReadWord();
                if (name.Length == 0)
                {
                    Error(column, "'@' needs an instrument number or name.");
                    return;
                }
            }
            if (instruments is not null)
            {
                if (name is not null)
                {
                    var index = -1;
                    for (var i = 0; i < instruments.Count && index < 0; i++)
                    {
                        index = string.Equals(instruments[i], name, StringComparison.OrdinalIgnoreCase) ? i : -1;
                    }
                    if (index < 0)
                    {
                        Error(column, instruments.Count == 0
                            ? $"unknown instrument '{name}': the project has no instruments yet."
                            : $"unknown instrument '{name}' (instruments: {string.Join(", ", instruments)}).");
                        return;
                    }
                    number = index;
                }
                else if (number >= instruments.Count)
                {
                    Error(column, Invariant($"instrument @{number} does not exist (the project has {instruments.Count})."));
                    return;
                }
            }
            if (number is null)
            {
                Error(column, $"instrument names need the project's instrument list ('{name}').");
                return;
            }
            Add(state, new InstrumentCommand(number.Value), column);
        }

        private void LoopEnd(TrackState state, int column)
        {
            var count = 2;
            if (char.IsAsciiDigit(Peek()))
            {
                count = ReadDigits();
                if (count is < 1 or > 255)
                {
                    Error(column, Invariant($"a loop plays 1 to 255 times, not {count}."));
                    count = Math.Clamp(count, 1, 255);
                }
            }
            if (state.Loops.Count == 0)
            {
                Error(column, "']' without '['.");
                return;
            }
            var (index, line, startColumn) = state.Loops.Pop();
            var commands = state.Track.Commands;
            commands[index] = new LoopStartCommand(count) { Line = line, Column = startColumn };
            Add(state, new LoopEndCommand(), column);
        }

        private void Add(TrackState state, SongCommand command, int column)
        {
            state.Track.Commands.Add(command with { Line = _lineNumber, Column = column });
            if (command is not (NoteCommand or RestCommand))
            {
                state.TieTarget = null;
            }
        }

        /// <summary>A length: divisor of the whole note or %ticks, then dots; the default length if none is given.</summary>
        private int? Length(TrackState state, int column, bool required)
        {
            int ticks;
            if (Peek() == '%')
            {
                _pos++;
                if (!char.IsAsciiDigit(Peek()))
                {
                    Error(column, "'%' needs a number of ticks.");
                    return null;
                }
                ticks = ReadDigits();
            }
            else if (char.IsAsciiDigit(Peek()))
            {
                var divisor = ReadDigits();
                if (divisor == 0 || Song.TicksPerWhole % divisor != 0)
                {
                    Error(column, Invariant($"length {divisor} does not divide a whole note ({Song.TicksPerWhole} ticks): use 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 192 or %ticks."));
                    return null;
                }
                ticks = Song.TicksPerWhole / divisor;
            }
            else if (required && Peek() != '.')
            {
                Error(column, "'l' needs a length.");
                return null;
            }
            else
            {
                ticks = state.DefaultTicks;
            }
            var add = ticks;
            while (Peek() == '.')
            {
                _pos++;
                if (add % 2 != 0)
                {
                    Error(column, Invariant($"a dot after {add} ticks would need half ticks."));
                    return null;
                }
                add /= 2;
                ticks += add;
            }
            if (ticks is < 1 or > 65535)
            {
                Error(column, Invariant($"a length of {ticks} ticks is not possible (1 to 65535)."));
                return null;
            }
            return ticks;
        }

        private int? Number(int column, string command, int min, int max, bool signed = false)
        {
            var negative = false;
            if (signed && Peek() is '+' or '-')
            {
                negative = _line[_pos++] == '-';
            }
            if (!char.IsAsciiDigit(Peek()))
            {
                Error(column, Invariant($"'{command}' needs a number from {min} to {max}."));
                return null;
            }
            var value = ReadDigits() * (negative ? -1 : 1);
            if (value < min || value > max)
            {
                Error(column, Invariant($"'{command}{value}' is outside {min} .. {max}."));
                return null;
            }
            return value;
        }

        private int ReadDigits()
        {
            long value = 0;
            while (char.IsAsciiDigit(Peek()))
            {
                value = Math.Min(value * 10 + (_line[_pos++] - '0'), int.MaxValue);
            }
            return (int)value;
        }

        private string ReadWord()
        {
            var start = _pos;
            while (_pos < _line.Length && (char.IsAsciiLetterOrDigit(_line[_pos]) || _line[_pos] is '_' or '-'))
            {
                _pos++;
            }
            return _line[start.._pos];
        }

        private char Peek() => _pos < _line.Length ? _line[_pos] : '\0';

        private void SkipSpace()
        {
            while (_pos < _line.Length && char.IsWhiteSpace(_line[_pos]))
            {
                _pos++;
            }
        }

        public void Finish()
        {
            foreach (var state in _tracks.Values.OrderBy(s => s.Track.Number))
            {
                foreach (var (_, line, column) in state.Loops)
                {
                    _lineNumber = line;
                    Error(column, "this loop '[' is not closed with ']'.");
                }
                if (state.Slur is { } slur)
                {
                    _lineNumber = slur.Line;
                    Error(slur.Column, "'&' at the end of the track has no note to slur into.");
                }
                if (state.LoopPointAt is { } at && state.Loops.Count == 0 &&
                    !state.Track.Commands.Skip(state.Track.LoopPoint!.Value).Any(c => c is NoteCommand or RestCommand))
                {
                    _lineNumber = at.Line;
                    Error(at.Column, Invariant($"track #{state.Track.Number} loops back to '/' but has no notes or rests after it."));
                }
                Song.Tracks.Add(state.Track);
            }
        }
    }
}
