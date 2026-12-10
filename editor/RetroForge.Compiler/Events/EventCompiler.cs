// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Text;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Events;

/// <summary>The events of one map as the engine reads them.</summary>
public sealed class CompiledMapEvents
{
    /// <summary>Header, event and page records, scripts (layout: <see cref="EventLayout"/>).</summary>
    public required byte[] Blob { get; init; }
    /// <summary>Charset images used by the pages, in the order of their page charset numbers.</summary>
    public required IReadOnlyList<string> Charsets { get; init; }
    public required int EventCount { get; init; }
    /// <summary>Some pages are translucent: OBJ palettes 4-7 are drawn half see-through.</summary>
    public bool Translucent { get; init; }
    /// <summary>The map may show weather (its own or an event's): OBJ palette 7 holds the particles' colors.</summary>
    public bool UsesWeather { get; init; }
    /// <summary>OBJ palette of the faces in the map's messages, 0 if there are none.</summary>
    public int FacePalette { get; init; }
}

/// <summary>
/// Compiles a map's events into bytecode and checks everything the engine
/// cannot: ids, positions, targets, text, limits. Every error names map, event, page and command.
/// </summary>
public static class EventCompiler
{
    public const int MaxEventsPerMap = 64;
    /// <summary>VM contexts 1-11 run parallel pages (context 0 is the interpreter).</summary>
    public const int MaxParallelEvents = 11;
    /// <summary>Dynamic OBJ slots for event graphics.</summary>
    public const int MaxCharacterEvents = 32;
    /// <summary>OBJ palettes 1-7 (palette 0 is the player).</summary>
    public const int MaxCharsetsPerMap = 7;
    /// <summary>OBJ palettes 1-3 are opaque, 4-7 translucent while a map has translucent pages.</summary>
    public const int OpaquePalettes = 3;
    public const int MaxBlobSize = 0x8000;

    public static CompiledMapEvents? Compile(ProjectFolder folder, string mapKey, GameMap map,
        IReadOnlyDictionary<string, int> mapIndices, CompiledFont font, int firstSelfSlot, ICollection<string> errors,
        MessageCodes? codes = null)
    {
        codes ??= MessageCodes.For(folder, font);
        var errorCount = errors.Count;
        var events = map.Events;
        if (events.Count > MaxEventsPerMap)
        {
            errors.Add($"Map '{mapKey}' has {events.Count} events; at most {MaxEventsPerMap} are supported per map.");
            return null;
        }
        var indexById = new Dictionary<int, int>();
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var where = $"Map '{mapKey}' event {e.Id} '{e.Name}'";
            if (e.Id < 1 || !indexById.TryAdd(e.Id, i))
            {
                errors.Add($"{where}: event ids must be unique and at least 1.");
            }
            if (!map.Contains(e.X, e.Y))
            {
                errors.Add($"{where}: position ({e.X}, {e.Y}) is outside the map ({map.Width}×{map.Height}).");
            }
            if (e.Pages.Count is < 1 or > MapEvent.MaxPages)
            {
                errors.Add($"{where}: an event needs 1-{MapEvent.MaxPages} pages, not {e.Pages.Count}.");
            }
        }
        var parallel = events.Count(e => e.Pages.Any(p => p.Trigger == EventTrigger.Parallel));
        if (parallel > MaxParallelEvents)
        {
            errors.Add($"Map '{mapKey}' has {parallel} events with a parallel page; at most {MaxParallelEvents} " +
                       "can run at the same time (one VM context each).");
        }
        if (errors.Count > errorCount)
        {
            return null;
        }

        var usesWeather = map.Weather is { IsNone: false } ||
            events.SelectMany(e => e.Pages).SelectMany(p => Flatten(p.Commands)).Any(c => c is SetWeather);
        var usesFaces = UsesFaces(map);
        var (charsets, paletteOf) = CharsetPalettes(map, usesWeather, $"Map '{mapKey}'", errors, usesFaces);
        var pageCount = events.Sum(e => e.Pages.Count);
        var firstPage = EventLayout.HeaderSize + events.Count * EventLayout.EventSize;
        var header = new byte[firstPage + pageCount * EventLayout.PageSize];
        var writer = new ScriptWriter(header.Length);
        Put16(header, 0, events.Count);

        var page = 0;
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var record = EventLayout.HeaderSize + i * EventLayout.EventSize;
            header[record + EventLayout.EventX] = (byte)e.X;
            header[record + EventLayout.EventY] = (byte)e.Y;
            header[record + EventLayout.EventPageCount] = (byte)e.Pages.Count;
            Put16(header, record + EventLayout.EventSelfSlot, firstSelfSlot + i);
            Put16(header, record + EventLayout.EventFirstPage, firstPage + page * EventLayout.PageSize);
            for (var p = 0; p < e.Pages.Count; p++, page++)
            {
                var context = new Context(folder, mapKey, map, mapIndices, font, codes, indexById, errors,
                    $"Map '{mapKey}' event {e.Id} '{e.Name}' page {p + 1}");
                WritePage(header, firstPage + page * EventLayout.PageSize, e.Pages[p], context, writer, paletteOf);
            }
        }

        var withGraphics = events.Count(e => e.Pages.Any(p => p.Charset is { Length: > 0 }));
        if (withGraphics > MaxCharacterEvents)
        {
            errors.Add($"Map '{mapKey}' has {withGraphics} events with a charset; at most {MaxCharacterEvents} " +
                       "can have graphics (one sprite slot each).");
        }
        if (errors.Count > errorCount)
        {
            return null;
        }
        var blob = header.Concat(writer.Bytes).ToArray();
        if (blob.Length > MaxBlobSize)
        {
            errors.Add($"Map '{mapKey}': the events need {blob.Length} bytes; at most {MaxBlobSize} fit into one ROM bank. " +
                       "Move some events to another map or shorten their texts.");
            return null;
        }
        return new CompiledMapEvents
        {
            Blob = blob, Charsets = charsets, EventCount = events.Count,
            Translucent = events.Any(e => e.Pages.Any(p => p.Translucent && p.Charset is { Length: > 0 })),
            UsesWeather = usesWeather,
            FacePalette = usesFaces ? FacePalette(map, usesWeather) : 0,
        };
    }

    /// <summary>Some message of the map's events has a face.</summary>
    public static bool UsesFaces(GameMap map) =>
        map.Events.SelectMany(e => e.Pages).SelectMany(p => Flatten(p.Commands)).Any(c => c is ShowText { Face: not null });

    /// <summary>
    /// The OBJ palette of a map's faces: 3 on maps with translucent pages (palettes 4-7 are
    /// see-through there), else the last one the weather leaves (7, or 6 with weather).
    /// </summary>
    public static int FacePalette(GameMap map, bool usesWeather) =>
        map.Events.Any(e => e.Pages.Any(p => p.Translucent && p.Charset is { Length: > 0 })) ? OpaquePalettes
        : usesWeather ? MaxCharsetsPerMap - 1 : MaxCharsetsPerMap;

    /// <summary>
    /// The map's charset list (local index + 1 = OBJ palette) and each (charset, translucent)
    /// pair's index. Without translucent pages the charsets come in the order of the pages, up to
    /// 7 (6 when the map can show weather: palette 7 holds the particles). With translucent pages
    /// the opaque charsets take palettes 1-3 (padded with repeats) and the translucent ones 4-7
    /// (4-6 with weather): a charset used both ways is listed twice.
    /// </summary>
    public static (List<string> Charsets, Dictionary<(string, bool), int> Index) CharsetPalettes(GameMap map, bool usesWeather,
        string where, ICollection<string> errors, bool usesFaces = false)
    {
        var pairs = map.Events.SelectMany(e => e.Pages).Where(p => p.Charset is { Length: > 0 })
            .Select(p => (Charset: p.Charset!, p.Translucent)).Distinct().ToList();
        var limit = usesWeather ? MaxCharsetsPerMap - 1 : MaxCharsetsPerMap;
        var weatherNote = usesWeather ? " (palette 7 holds the weather)" : string.Empty;
        var list = new List<string>();
        var index = new Dictionary<(string, bool), int>();
        var translucent = pairs.Where(p => p.Translucent).ToList();
        if (translucent.Count == 0)
        {
            foreach (var (charset, _) in pairs)
            {
                index[(charset, false)] = list.Count;
                list.Add(charset);
            }
            if (usesFaces)
            {
                limit--;
                weatherNote = usesWeather ? " (palette 6 holds the faces of its messages, 7 the weather)"
                    : " (palette 7 holds the faces of its messages)";
            }
            if (list.Count > limit)
            {
                errors.Add($"{where} uses {list.Count} different charsets for events; at most {limit} fit{weatherNote} " +
                           "(one sprite palette each, palette 0 belongs to the player). Reuse charsets or move events to another map.");
            }
            return (list, index);
        }
        var opaque = pairs.Where(p => !p.Translucent).ToList();
        var opaqueLimit = usesFaces ? OpaquePalettes - 1 : OpaquePalettes;
        if (opaque.Count > opaqueLimit)
        {
            errors.Add($"{where} has translucent pages, so at most {opaqueLimit} different charsets can be opaque " +
                       (usesFaces ? "(sprite palettes 1-2; 3 holds the faces of its messages)" : "(sprite palettes 1-3)") +
                       $", not {opaque.Count}.");
        }
        if (translucent.Count > limit - OpaquePalettes)
        {
            errors.Add($"{where} uses {translucent.Count} different translucent charsets; at most {limit - OpaquePalettes} fit{weatherNote} " +
                       "(sprite palettes 4-7 are the see-through ones).");
        }
        foreach (var (charset, _) in opaque)
        {
            index[(charset, false)] = list.Count;
            list.Add(charset);
        }
        while (list.Count < OpaquePalettes)
        {
            list.Add(list.Count > 0 ? list[0] : translucent[0].Charset);       // unused palettes
        }
        foreach (var (charset, _) in translucent)
        {
            index[(charset, true)] = list.Count;
            list.Add(charset);
        }
        return (list, index);
    }

    private static IEnumerable<EventCommand> Flatten(IEnumerable<EventCommand> commands) =>
        commands.SelectMany(c => new[] { c }.Concat(Flatten(CommandBlocks.Of(c).SelectMany(b => b))));

    private static void WritePage(byte[] header, int offset, EventPage page, Context context, ScriptWriter writer,
        Dictionary<(string, bool), int> paletteOf)
    {
        var c = page.Conditions;
        byte flags = 0;
        if (c.Switch is { } s1)
        {
            flags |= EventLayout.FlagSwitch;
            Put16(header, offset + EventLayout.PageSwitch, context.SwitchId(s1, "condition switch"));
        }
        if (c.Switch2 is { } s2)
        {
            flags |= EventLayout.FlagSwitch2;
            Put16(header, offset + EventLayout.PageSwitch2, context.SwitchId(s2, "condition switch 2"));
        }
        if (c.Variable is { } v)
        {
            flags |= EventLayout.FlagVariable;
            Put16(header, offset + EventLayout.PageVariable, context.VariableId(v, "condition variable"));
            Put16(header, offset + EventLayout.PageVariableMin, context.Value(c.VariableAtLeast, "condition minimum"));
        }
        if (c.SelfSwitch is { } self)
        {
            flags |= EventLayout.FlagSelfSwitch;
            header[offset + EventLayout.PageSelfSwitch] = context.SelfIndex(self, "condition self switch");
        }
        header[offset + EventLayout.PageFlags] = flags;

        if (page.Charset is { Length: > 0 } charset)
        {
            if (!File.Exists(context.Folder.Resolve(charset)))
            {
                context.Error($"charset image not found: {charset}");
            }
            header[offset + EventLayout.PageCharset] = (byte)(paletteOf[(charset, page.Translucent)] + 1);
        }
        header[offset + EventLayout.PageFacing] = (byte)page.Facing;
        header[offset + EventLayout.PageTrigger] = (byte)page.Trigger;
        header[offset + EventLayout.PagePriority] = (byte)page.Priority;
        header[offset + EventLayout.PageMovement] = (byte)page.Movement;
        if (!Enum.IsDefined(page.Speed))
        {
            context.Error($"speed {(int)page.Speed} does not exist (1-6)");
        }
        if (page.Frequency is < EventPage.MinFrequency or > EventPage.MaxFrequency)
        {
            context.Error($"frequency {page.Frequency} is not {EventPage.MinFrequency}-{EventPage.MaxFrequency}");
        }
        header[offset + EventLayout.PageSpeed] = (byte)(((int)page.Speed & 0x0F) | (Math.Clamp(page.Frequency, 1, 8) << 4));

        Put16(header, offset + EventLayout.PageScript, writer.Position);
        writer.Commands(page.Commands, context, "command");
        writer.Byte(Op.End);

        if (page.Movement == EventMovement.Route)
        {
            if (page.Route is not { Count: > 0 } route)
            {
                context.Error("movement is \"route\" but the route has no steps");
                Put16(header, offset + EventLayout.PageRoute, 0xFFFF);
            }
            else
            {
                Put16(header, offset + EventLayout.PageRoute, writer.Position);
                writer.Steps(route, Op.MoveRepeat | Op.MoveSkippable, context, "route");
            }
        }
        else
        {
            Put16(header, offset + EventLayout.PageRoute, 0xFFFF);
        }
    }

    private static void Put16(byte[] data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
    }

    /// <summary>Where we are (for error messages) and what we can refer to.</summary>
    private sealed record Context(ProjectFolder Folder, string MapKey, GameMap Map, IReadOnlyDictionary<string, int> MapIndices,
        CompiledFont Font, MessageCodes Codes, IReadOnlyDictionary<int, int> EventIndexById, ICollection<string> Errors, string Where)
    {
        private DatabaseData Db => Folder.Database;

        /// <summary>An actor id (or 0 for the whole party where <paramref name="allowParty"/>).</summary>
        public byte ActorId(int id, string what, bool allowParty = false)
        {
            if (allowParty && id == PartyTarget.WholeParty)
            {
                return Op.WholeParty;
            }
            if (Db.Actor(id) is null)
            {
                Error(id < 0
                    ? $"{what}: the actor was removed from the database"
                    : FormattableString.Invariant($"{what}: actor {id} does not exist (the database has {Db.Actors.Count})"));
                return 1;
            }
            return (byte)id;
        }

        public byte ItemId(int id, string what)
        {
            if (Db.Item(id) is null)
            {
                Error(id < 0
                    ? $"{what}: the item was removed from the database"
                    : FormattableString.Invariant($"{what}: item {id} does not exist (the database has {Db.Items.Count})"));
                return 1;
            }
            return (byte)id;
        }

        /// <summary>A state id (states beyond the 32 a battler can have do not exist for the engine).</summary>
        public byte StateId(int id, string what)
        {
            if (Db.State(id) is null || id > Battle.BattleData.MaxStates)
            {
                Error(id < 0
                    ? $"{what}: the state was removed from the database"
                    : FormattableString.Invariant($"{what}: state {id} does not exist (the database has {Math.Min(Db.States.Count, Battle.BattleData.MaxStates)})"));
                return 1;
            }
            return (byte)id;
        }

        public byte SkillId(int id, string what)
        {
            if (Db.Skill(id) is null)
            {
                Error(id < 0
                    ? $"{what}: the skill was removed from the database"
                    : FormattableString.Invariant($"{what}: skill {id} does not exist (the database has {Db.Skills.Count})"));
                return 1;
            }
            return (byte)id;
        }

        public void Error(string message) => Errors.Add($"{Where}: {message}.");

        public Context At(string path) => this with { Where = $"{Where}, {path}" };

        public int SwitchId(int id, string what)
        {
            if (id is < 1 or > SystemData.MaxSwitches)
            {
                Error($"{what}: switch {id} does not exist (1-{SystemData.MaxSwitches})");
            }
            return id;
        }

        public int VariableId(int id, string what)
        {
            if (id is < 1 or > SystemData.MaxVariables)
            {
                Error($"{what}: variable {id} does not exist (1-{SystemData.MaxVariables})");
            }
            return id;
        }

        public int Value(int value, string what)
        {
            if (value is < short.MinValue or > short.MaxValue)
            {
                Error($"{what}: {value} is outside -32768..32767 (variables are 16-bit)");
            }
            return value & 0xFFFF;
        }

        public byte SelfIndex(string name, string what)
        {
            var index = Array.IndexOf(SystemData.SelfSwitches, name);
            if (index < 0)
            {
                Error($"{what}: self switch \"{name}\" does not exist (A-D)");
                return 0;
            }
            return (byte)index;
        }

        public byte EventTarget(int target, string what, bool allowPlayer)
        {
            if (target == Core.Project.EventTarget.This)
            {
                return Op.TargetThis;
            }
            if (target == Core.Project.EventTarget.Player)
            {
                if (!allowPlayer)
                {
                    Error($"{what}: the player cannot be the target here");
                }
                return Op.TargetPlayer;
            }
            if (!EventIndexById.TryGetValue(target, out var index))
            {
                Error($"{what}: event {target} does not exist on map '{MapKey}'");
                return Op.TargetThis;
            }
            return (byte)index;
        }
    }

    /// <summary>Frames of the inn's fades and of the night between them.</summary>
    public const int InnFadeFrames = 30, InnNightFrames = 60;

    /// <summary>
    /// The inn as the commands it stands for: its message, the choice to stay; staying with
    /// enough gold pays, fades out, recovers the party and fades in.
    /// </summary>
    public static List<EventCommand> InnCommands(Inn inn, Terms terms)
    {
        var notStayed = inn.NotStayed ?? [];
        List<EventCommand> stayed =
        [
            .. inn.Price > 0 ? [new ChangeGold { Operation = ChangeOperation.Remove, Amount = new Operand { Value = inn.Price } }] : Array.Empty<EventCommand>(),
            new FadeScreen { Out = true, Frames = InnFadeFrames },
            new RecoverAll { Actor = PartyTarget.WholeParty },
            new WaitCommand { Frames = InnNightFrames },
            new FadeScreen { Out = false, Frames = InnFadeFrames },
            .. inn.Stayed ?? [],
        ];
        List<EventCommand> stay = inn.Price > 0
            ? [new IfCommand { Condition = new GoldCondition { Amount = inn.Price }, Then = stayed, Else = [new ShowText { Text = terms.InnNoMoney }, .. notStayed] }]
            : stayed;
        return
        [
            new ShowText { Text = terms.InnMessage(inn.Price) },
            new ShowChoices
            {
                Options = [new ChoiceOption { Text = terms.InnStay, Commands = stay }, new ChoiceOption { Text = terms.InnLeave, Commands = notStayed }],
                Cancel = 1,
            },
        ];
    }

    /// <summary>Script bytes with forward jumps patched when their labels are placed.</summary>
    private sealed class ScriptWriter(int baseOffset)
    {
        private readonly List<byte> _bytes = [];
        private readonly Stack<List<int>> _loopBreaks = new();

        public IEnumerable<byte> Bytes => _bytes;
        public int Position => baseOffset + _bytes.Count;

        public void Byte(int value) => _bytes.Add((byte)value);

        public void Word(int value)
        {
            _bytes.Add((byte)value);
            _bytes.Add((byte)(value >> 8));
        }

        /// <summary>Writes a placeholder target and returns where it is.</summary>
        public int Placeholder()
        {
            var at = _bytes.Count;
            Word(0);
            return at;
        }

        public void Patch(int placeholder, int target)
        {
            _bytes[placeholder] = (byte)target;
            _bytes[placeholder + 1] = (byte)(target >> 8);
        }

        public void Bytes0(byte[] data) => _bytes.AddRange(data);

        public void Commands(List<EventCommand> commands, Context context, string path)
        {
            for (var i = 0; i < commands.Count; i++)
            {
                Command(commands[i], context.At($"{path} {i + 1}"));
            }
        }

        private void Command(EventCommand command, Context context)
        {
            switch (command)
            {
                case Comment:
                    break;
                case ShowText text:
                {
                    var face = text.Face is { } f ? FaceCode(f, context) : -1;
                    var encoded = TextEncoder.Encode(text.Text, context.Font, context.Where + " (text)", context.Errors, context.Codes,
                        face < 0 ? TextLayout.LineWidth : TextLayout.FaceLineWidth);
                    Byte(Op.Text);
                    Byte(WindowPositionCode(text.Position, context) | (face < 0 ? 0 : Op.TextFace | (text.Face!.Right ? Op.TextFaceRight : 0)));
                    if (face >= 0)
                    {
                        Byte(face);
                    }
                    Bytes0(encoded ?? [TextEncoder.End]);
                    break;
                }
                case ShowChoices choices:
                    Choices(choices, context);
                    break;
                case IfCommand branch:
                {
                    Byte(Op.JumpIfNot);
                    Condition(branch.Condition, context);
                    var toElse = Placeholder();
                    Commands(branch.Then, context, "then");
                    if (branch.Else is { } elseCommands)
                    {
                        Byte(Op.Jump);
                        var toEnd = Placeholder();
                        Patch(toElse, Position);
                        Commands(elseCommands, context, "else");
                        Patch(toEnd, Position);
                    }
                    else
                    {
                        Patch(toElse, Position);
                    }
                    break;
                }
                case LoopCommand loop:
                {
                    var start = Position;
                    _loopBreaks.Push([]);
                    Commands(loop.Body, context, "loop");
                    Byte(Op.Jump);
                    Word(start);
                    foreach (var exit in _loopBreaks.Pop())
                    {
                        Patch(exit, Position);
                    }
                    break;
                }
                case BreakLoop:
                    if (_loopBreaks.Count == 0)
                    {
                        context.Error("\"break\" is only allowed inside a loop");
                        break;
                    }
                    Byte(Op.Jump);
                    _loopBreaks.Peek().Add(Placeholder());
                    break;
                case ExitEvent:
                    Byte(Op.End);
                    break;
                case WaitCommand wait:
                    if (wait.Frames is < 1 or > 0xFFFF)
                    {
                        context.Error($"wait: {wait.Frames} frames is outside 1-65535");
                    }
                    Byte(Op.Wait);
                    Word(wait.Frames);
                    break;
                case SetSwitch set:
                    Byte(Op.Switch);
                    Word(context.SwitchId(set.Id, "switch"));
                    Byte(set.Value switch { SwitchValue.Off => 0, SwitchValue.On => 1, _ => 2 });
                    break;
                case SetVariable set:
                    if (set.Operation is VariableOperation.Divide or VariableOperation.Modulo &&
                        set.Operand is { Kind: OperandKind.Constant, Value: 0 })
                    {
                        context.Error("division by zero");
                    }
                    Byte(Op.Variable);
                    Word(context.VariableId(set.Id, "variable"));
                    Byte((int)set.Operation);
                    Operand(set.Operand, context);
                    break;
                case SetSelfSwitch self:
                    Byte(Op.SelfSwitch);
                    Byte(context.SelfIndex(self.Name, "self switch"));
                    Byte(self.On ? 1 : 0);
                    break;
                case Teleport teleport:
                    Teleport(teleport, context);
                    break;
                case MoveRoute move:
                {
                    Byte(Op.Move);
                    Byte(context.EventTarget(move.Target, "move route", allowPlayer: true));
                    var flags = (move.Repeat ? Op.MoveRepeat : 0) | (move.Skippable ? Op.MoveSkippable : 0) |
                                (move.Wait ? Op.MoveWait : 0) | (SpeedCode(move.Speed, context) << Op.MoveSpeedShift);
                    if (move is { Repeat: true, Wait: true })
                    {
                        context.Error("a repeating move route cannot be waited for");
                    }
                    Steps(move.Steps, flags, context, "move route");
                    break;
                }
                case WaitForMoves:
                    Byte(Op.WaitMoves);
                    break;
                case SetEventPosition position:
                {
                    Byte(Op.EventPosition);
                    Byte(context.EventTarget(position.Target, "event position", allowPlayer: false));
                    if (!context.Map.Contains(position.X, position.Y))
                    {
                        context.Error($"event position ({position.X}, {position.Y}) is outside the map");
                    }
                    Word(position.X);
                    Word(position.Y);
                    break;
                }
                case EraseEvent:
                    Byte(Op.Erase);
                    break;
                case FadeScreen fade:
                    if (fade.Frames is < 1 or > 255)
                    {
                        context.Error($"fade: {fade.Frames} frames is outside 1-255");
                    }
                    Byte(Op.Fade);
                    Byte(fade.Out ? 1 : 0);
                    Byte(fade.Frames);
                    break;
                case PlayMusic music:
                {
                    var song = Assets.AssetCompiler.SongNumber(context.Folder, music.Song);
                    if (music.Song is not null && song < 0)
                    {
                        context.Error($"play music: the song '{music.Song}' does not exist");
                    }
                    Byte(Op.PlayMusic);
                    Byte(music.Song is null ? Op.StopMusic : Math.Max(0, song));
                    break;
                }
                case FadeOutMusic fadeMusic:
                    if (fadeMusic.Seconds is < FadeOutMusic.MinSeconds or > FadeOutMusic.MaxSeconds || double.IsNaN(fadeMusic.Seconds))
                    {
                        context.Error(FormattableString.Invariant($"fade out music: {fadeMusic.Seconds} s is outside {FadeOutMusic.MinSeconds}-{FadeOutMusic.MaxSeconds} s"));
                    }
                    Byte(Op.FadeMusic);
                    Word(Audio.DriverModel.FadeSpeed(Math.Clamp(fadeMusic.Seconds, FadeOutMusic.MinSeconds, FadeOutMusic.MaxSeconds)));
                    break;
                case PlaySound sound:
                {
                    var effect = Assets.AssetCompiler.EffectNumber(context.Folder, sound.Sound);
                    if (effect < 0)
                    {
                        context.Error($"play sound: the sound effect '{sound.Sound}' does not exist");
                    }
                    Byte(Op.PlaySound);
                    Byte(Math.Max(0, effect));
                    break;
                }
                case ChangeGold gold:
                    Byte(Op.Gold);
                    Byte((int)gold.Operation);
                    Amount(gold.Amount, DatabaseData.MaxGold, context, "change gold");
                    break;
                case ChangeItems items:
                    Byte(Op.Items);
                    Byte(context.ItemId(items.Item, "change items"));
                    Byte((int)items.Operation);
                    Amount(items.Amount, Item.MaxCount, context, "change items");
                    break;
                case ChangeParty party:
                    Byte(Op.Party);
                    Byte(context.ActorId(party.Actor, "change party"));
                    Byte((int)party.Operation);
                    break;
                case ActorAmountCommand change:
                {
                    var (op, max, what) = change switch
                    {
                        ChangeExp => (Op.Exp, ExpCurve.MaxTotal, "change EXP"),
                        ChangeLevel => (Op.Level, Actor.LevelLimit - 1, "change level"),
                        ChangeHp => (Op.Hp, ActorParameters.Limit(Parameter.MaxHp), "change HP"),
                        _ => (Op.Mp, ActorParameters.Limit(Parameter.MaxMp), "change MP"),
                    };
                    Byte(op);
                    Byte(context.ActorId(change.Actor, what, allowParty: true));
                    Byte((int)change.Operation);
                    Amount(change.Amount, max, context, what);
                    break;
                }
                case RecoverAll recover:
                    Byte(Op.Recover);
                    Byte(context.ActorId(recover.Actor, "full recovery", allowParty: true));
                    break;
                case ChangeEquipment equip:
                    Equipment(equip, context);
                    break;
                case ChangeState state:
                    Byte(Op.State);
                    Byte(context.ActorId(state.Actor, "change state", allowParty: true));
                    Byte((int)state.Operation);
                    Byte(context.StateId(state.State, "change state"));
                    break;
                case ChangeSkills skills:
                    Byte(Op.Skills);
                    Byte(context.ActorId(skills.Actor, "change skills"));
                    Byte((int)skills.Operation);
                    Byte(context.SkillId(skills.Skill, "change skills"));
                    break;
                case MenuAccess access:
                    Byte(Op.MenuAccess);
                    Byte(access.Allowed ? 1 : 0);
                    break;
                case ShowHud hud:
                    Byte(Op.Hud);
                    Byte(hud.Visible ? 1 : 0);
                    break;
                case Shop shop:
                    Shop(shop, context);
                    break;
                case Inn inn:
                    Inn(inn, context);
                    break;
                case StartBattle battle:
                    Battle(battle, context);
                    break;
                case TintScreen tint:
                    Byte(Op.Tint);
                    Color(tint.Red, tint.Green, tint.Blue, -ScreenTint.Max, ScreenTint.Max, "tint screen", context);
                    Byte(Frames(tint.Frames, 0, TintScreen.MaxFrames, "tint screen", context));
                    Byte(tint.Wait ? 1 : 0);
                    break;
                case FlashScreen flash:
                    Byte(Op.Flash);
                    Color(flash.Red, flash.Green, flash.Blue, 0, ScreenTint.Max, "flash screen", context);
                    Byte(Frames(flash.Frames, 1, FlashScreen.MaxFrames, "flash screen", context));
                    Byte(flash.Wait ? 1 : 0);
                    break;
                case ShakeScreen shake:
                    if (shake.Strength is < 1 or > ShakeScreen.MaxLevel || shake.Speed is < 1 or > ShakeScreen.MaxLevel)
                    {
                        context.Error(FormattableString.Invariant($"shake screen: strength {shake.Strength} and speed {shake.Speed} must be within 1-{ShakeScreen.MaxLevel}"));
                    }
                    Byte(Op.Shake);
                    Byte(Math.Clamp(shake.Strength, 1, ShakeScreen.MaxLevel));
                    Byte(Math.Clamp(shake.Speed, 1, ShakeScreen.MaxLevel));
                    Word(Frames(shake.Frames, 1, ShakeScreen.MaxFrames, "shake screen", context));
                    Byte(shake.Wait ? 1 : 0);
                    break;
                case ScreenTransition transition:
                    Transition(transition.Shape, transition.Show, transition.OnScreenCenter, transition.Frames, context);
                    break;
                case SetWeather weather:
                    if (!Enum.IsDefined(weather.Kind))
                    {
                        context.Error(FormattableString.Invariant($"weather: kind {(int)weather.Kind} does not exist"));
                    }
                    if (weather.Kind != WeatherKind.None && weather.Strength is < 1 or > MapWeather.MaxStrength)
                    {
                        context.Error(FormattableString.Invariant($"weather: strength {weather.Strength} is outside 1-{MapWeather.MaxStrength}"));
                    }
                    Byte(Op.Weather);
                    Byte((int)weather.Kind);
                    Byte(weather.Kind == WeatherKind.None ? 0 : Math.Clamp(weather.Strength, 1, MapWeather.MaxStrength));
                    break;
                case SetMosaic mosaic:
                    if (mosaic.Size is < 0 or > SetMosaic.MaxSize)
                    {
                        context.Error(FormattableString.Invariant($"mosaic: size {mosaic.Size} is outside 0-{SetMosaic.MaxSize}"));
                    }
                    Byte(Op.Mosaic);
                    Byte(Math.Clamp(mosaic.Size, 0, SetMosaic.MaxSize));
                    Byte(Frames(mosaic.Frames, 0, SetMosaic.MaxFrames, "mosaic", context));
                    Byte(mosaic.Wait ? 1 : 0);
                    break;
                case OpenSaveMenu:
                    Byte(Op.SaveMenu);
                    break;
                case GameOver:
                    Byte(Op.GameOver);
                    break;
                case ReturnToTitle:
                    Byte(Op.ToTitle);
                    break;
                case ChangePlayerSpeed speed:
                    Byte(Op.PlayerSpeed);
                    Byte(SpeedCode(speed.Speed, context));
                    break;
                case SaveAccess access:
                    Byte(Op.SaveAccess);
                    Byte(access.Allowed ? 1 : 0);
                    break;
                case ChangeName name:
                    Byte(Op.Name);
                    Byte(context.ActorId(name.Actor, "change name"));
                    Bytes0(NameText(name.Name, context));
                    Word(Menus.MenuCompiler.StripIndex(context.Folder, name.Name));
                    break;
                default:
                    context.Error($"unknown command {command.GetType().Name}");
                    break;
            }
        }

        private void Shop(Shop shop, Context context)
        {
            var goods = shop.Kind == ShopKind.SellOnly ? [] : shop.Goods;
            if (shop.Kind != ShopKind.SellOnly && goods.Count == 0)
            {
                context.Error("shop: there are no goods to buy");
            }
            if (goods.Count > Core.Project.Shop.MaxGoods)
            {
                context.Error(FormattableString.Invariant($"shop: {goods.Count} goods are more than {Core.Project.Shop.MaxGoods}"));
                goods = goods[..Core.Project.Shop.MaxGoods];
            }
            var twice = goods.Where(id => context.Folder.Database.Item(id) is not null).GroupBy(id => id).Where(g => g.Count() > 1)
                .Select(g => context.Folder.Database.Item(g.Key)!.Name).ToList();
            if (twice.Count > 0)
            {
                context.Error($"shop: {string.Join(", ", twice)} {(twice.Count == 1 ? "is" : "are")} listed more than once");
            }
            Byte(Op.Shop);
            Byte((int)shop.Kind);
            Byte(goods.Count);
            foreach (var id in goods)
            {
                Byte(context.ItemId(id, "shop"));
            }
        }

        private void Inn(Inn inn, Context context)
        {
            var price = Math.Clamp(inn.Price, 0, DatabaseData.MaxGold);
            if (price != inn.Price)
            {
                context.Error(FormattableString.Invariant($"inn: the price {inn.Price} is outside 0-{DatabaseData.MaxGold:N0}"));
            }
            var commands = InnCommands(new Inn { Price = price, Stayed = inn.Stayed, NotStayed = inn.NotStayed }, context.Folder.Database.Terms);
            Commands(commands, context, "inn");
        }

        /// <summary>The screen hides or shows with a shape (the context waits).</summary>
        private void Transition(TransitionShape shape, bool show, bool center, int frames, Context context)
        {
            if (!Enum.IsDefined(shape))
            {
                context.Error($"transition: shape {(int)shape} does not exist");
            }
            Byte(Op.Transition);
            Byte((int)shape);
            Byte((show ? Op.TransitionShow : 0) | (center ? Op.TransitionCenter : 0));
            Byte(Frames(frames, 1, ScreenTransition.MaxFrames, "transition", context));
        }

        /// <summary>Three color amounts within min-max as signed bytes.</summary>
        private void Color(int red, int green, int blue, int min, int max, string what, Context context)
        {
            if (new[] { red, green, blue }.Any(v => v < min || v > max))
            {
                context.Error(FormattableString.Invariant($"{what}: red {red}, green {green} and blue {blue} must be within {min}..{max}"));
            }
            Byte(Math.Clamp(red, min, max));
            Byte(Math.Clamp(green, min, max));
            Byte(Math.Clamp(blue, min, max));
        }

        private static int Frames(int frames, int min, int max, string what, Context context)
        {
            if (frames < min || frames > max)
            {
                context.Error(FormattableString.Invariant($"{what}: {frames} frames is outside {min}-{max}"));
            }
            return Math.Clamp(frames, min, max);
        }

        /// <summary>The battle and, with branches, the targets of its outcomes (victory, defeat, escape).</summary>
        private void Battle(StartBattle battle, Context context)
        {
            if (battle.Troop != 0 && context.Folder.Database.Troop(battle.Troop) is null)
            {
                context.Error(FormattableString.Invariant($"start battle: troop {battle.Troop} does not exist"));
            }
            else if (battle.Troop == 0 && context.Map.Battle.Troops.Count == 0)
            {
                context.Error($"start battle: map '{context.MapKey}' has no encounter troops");
            }
            Byte(Op.Battle);
            Byte(Math.Clamp(battle.Troop, 0, 255));
            Byte((battle.CanEscape ? Op.BattleEscape : 0) | (battle.HasBranches ? Op.BattleBranches : 0));
            if (!battle.HasBranches)
            {
                return;
            }
            var targets = new[] { Placeholder(), Placeholder(), Placeholder() };
            var ends = new List<int>();
            var blocks = new[] { (battle.Victory!, "victory"), (battle.Defeated ?? [], "defeat"), (battle.Escaped ?? [], "escape") };
            for (var i = 0; i < blocks.Length; i++)
            {
                Patch(targets[i], Position);
                Commands(blocks[i].Item1, context, blocks[i].Item2);
                if (i < blocks.Length - 1)
                {
                    Byte(Op.Jump);
                    ends.Add(Placeholder());
                }
            }
            foreach (var end in ends)
            {
                Patch(end, Position);
            }
        }

        private void Choices(ShowChoices choices, Context context)
        {
            var count = choices.Options.Count;
            if (count is < 2 or > ShowChoices.MaxOptions)
            {
                context.Error($"choices need 2-{ShowChoices.MaxOptions} options, not {count}");
                return;
            }
            if (choices.Cancel < -1 || choices.Cancel >= count)
            {
                context.Error($"cancel option {choices.Cancel + 1} does not exist");
            }
            Byte(Op.Choices);
            Byte(count);
            Byte(choices.Cancel < 0 ? Op.NoCancel : choices.Cancel);
            Byte(WindowPositionCode(choices.Position, context));
            var targets = Enumerable.Range(0, count).Select(_ => Placeholder()).ToList();
            for (var i = 0; i < count; i++)
            {
                Bytes0(OptionText(choices.Options[i].Text, context.At($"option {i + 1}")));
            }
            var ends = new List<int>();
            for (var i = 0; i < count; i++)
            {
                Patch(targets[i], Position);
                Commands(choices.Options[i].Commands, context, $"option {i + 1}");
                if (i < count - 1)
                {
                    Byte(Op.Jump);
                    ends.Add(Placeholder());
                }
            }
            foreach (var end in ends)
            {
                Patch(end, Position);
            }
        }

        /// <summary>A choice is one line next to the cursor (12 pixels).</summary>
        private static byte[] OptionText(string text, Context context)
        {
            const int CursorWidth = 12;
            var bytes = Encoding.Latin1.GetBytes(text);
            var width = 0;
            foreach (var (b, c) in bytes.Zip(text))
            {
                if (c > 0xFF || c < 0x20 || !context.Font.Has(b))
                {
                    context.Error($"the font has no glyph for '{c}'");
                    return [0];
                }
                width += context.Font.Advances[b];
            }
            if (width > TextLayout.LineWidth - CursorWidth)
            {
                context.Error($"\"{text}\" is {width} pixels wide; a choice can be at most {TextLayout.LineWidth - CursorWidth}");
            }
            return [.. bytes, 0];
        }

        /// <summary>
        /// A party amount: a constant from 0 to <paramref name="max"/> (24 bits) or a variable.
        /// </summary>
        private void Amount(Operand amount, int max, Context context, string what)
        {
            switch (amount.Kind)
            {
                case OperandKind.Constant:
                    if (amount.Value < 0 || amount.Value > max)
                    {
                        context.Error(FormattableString.Invariant($"{what}: {amount.Value} is outside 0-{max:N0}"));
                    }
                    var value = Math.Clamp(amount.Value, 0, max);
                    Byte(AmountCode.Constant);
                    Byte(value);
                    Byte(value >> 8);
                    Byte(value >> 16);
                    break;
                case OperandKind.Variable:
                    Byte(AmountCode.Variable);
                    Word(context.VariableId(amount.Value, what));
                    break;
                default:
                    context.Error($"{what}: the amount must be a number or a variable");
                    Byte(AmountCode.Constant);
                    Byte(0);
                    Word(0);
                    break;
            }
        }

        private void Equipment(ChangeEquipment equip, Context context)
        {
            Byte(Op.Equip);
            var actor = context.ActorId(equip.Actor, "change equipment");
            Byte(actor);
            if (!Enum.IsDefined(equip.Slot))
            {
                context.Error($"change equipment: slot {(int)equip.Slot} does not exist");
            }
            Byte((int)equip.Slot);
            if (equip.Item == 0)
            {
                Byte(0);
                return;
            }
            var itemId = context.ItemId(equip.Item, "change equipment");
            var item = context.Folder.Database.Item(itemId);
            var actorName = context.Folder.Database.Actor(actor)?.Name;
            if (item is not null && item.Slot != equip.Slot)
            {
                context.Error($"change equipment: {item.Name} does not fit the {context.Folder.Database.Terms[equip.Slot]} slot");
            }
            else if (item is not null && actorName is not null && item.EquippableBy?.Contains(equip.Actor) != true)
            {
                context.Error($"change equipment: {actorName} cannot equip {item.Name}");
            }
            Byte(itemId);
        }

        /// <summary>An actor name: 1-16 characters the font has, $00-terminated.</summary>
        private static byte[] NameText(string name, Context context)
        {
            if (name.Length is < 1 or > DatabaseValidator.MaxNameLength)
            {
                context.Error($"change name: a name needs 1-{DatabaseValidator.MaxNameLength} characters");
            }
            foreach (var c in name)
            {
                if (c is < ' ' or > (char)0xFF || !context.Font.Has((byte)c))
                {
                    context.Error($"change name: the font has no glyph for '{c}'");
                    return [0];
                }
            }
            return [.. Encoding.Latin1.GetBytes(name), 0];
        }

        private void Teleport(Teleport teleport, Context context)
        {
            if (teleport.Transition is { } transition)
            {
                Transition(transition.Shape, show: false, center: false, transition.Frames, context);
            }
            Byte(Op.Teleport);
            if (!context.MapIndices.TryGetValue(teleport.Map, out var index) ||
                !context.Folder.Maps.TryGetValue(teleport.Map, out var target))
            {
                context.Error($"teleport to map '{teleport.Map}', which does not exist");
                index = 0;
                target = null;
            }
            else if (!target.Contains(teleport.X, teleport.Y))
            {
                context.Error($"teleport to ({teleport.X}, {teleport.Y}) is outside map '{teleport.Map}' ({target.Width}×{target.Height})");
            }
            Word(index);
            Word(teleport.X);
            Word(teleport.Y);
            Byte(teleport.Facing is { } facing ? (int)facing : Op.KeepFacing);
            if (teleport.Transition is { } shown)
            {
                Transition(shown.Shape, show: true, center: false, shown.Frames, context);
            }
        }

        /// <summary>The ROM number of a message's face (checked), or -1 after an error.</summary>
        private static int FaceCode(MessageFace face, Context context)
        {
            if (face.Set is not { Length: > 0 })
            {
                context.Error("the face has no face set");
                return -1;
            }
            if (face.Index is < 0 or >= FaceSet.Count)
            {
                context.Error($"face {face.Index + 1} of {face.Set} does not exist (a face set has {FaceSet.Count})");
                return -1;
            }
            var number = context.Codes.FaceNumber(face);
            if (number is < 0 or > 255)
            {
                context.Error(number < 0 ? $"face {face.Index + 1} of {face.Set} is not in the project's face list"
                    : $"the project's messages use more than 256 different faces");
                return -1;
            }
            return number;
        }

        private static int WindowPositionCode(WindowPosition position, Context context)
        {
            if (!Enum.IsDefined(position))
            {
                context.Error($"window position {(int)position} does not exist");
                return 0;
            }
            return (int)position;
        }

        /// <summary>A speed as 1-6, or 0 for null (the target's own speed).</summary>
        private static int SpeedCode(MoveSpeed? speed, Context context)
        {
            if (speed is not { } value)
            {
                return 0;
            }
            if (!Enum.IsDefined(value))
            {
                context.Error($"speed {(int)value} does not exist (1-6)");
                return 0;
            }
            return (int)value;
        }

        public void Steps(List<MoveStep> steps, int flags, Context context, string what)
        {
            if (steps.Count is < 1 or > 255)
            {
                context.Error($"{what}: needs 1-255 steps, not {steps.Count}");
            }
            Byte(flags);
            Byte(Math.Min(steps.Count, 255));
            foreach (var step in steps.Take(255))
            {
                Byte((int)step);
            }
        }

        private void Condition(EventCondition condition, Context context)
        {
            switch (condition)
            {
                case SwitchCondition s:
                    Byte(s.On ? Cond.SwitchOn : Cond.SwitchOff);
                    Word(context.SwitchId(s.Id, "condition"));
                    break;
                case VariableCondition v:
                    Byte(Cond.Variable);
                    Word(context.VariableId(v.Id, "condition"));
                    Byte((int)v.Compare);
                    Operand(v.Operand, context);
                    break;
                case SelfSwitchCondition self:
                    Byte(self.On ? Cond.SelfOn : Cond.SelfOff);
                    Byte(context.SelfIndex(self.Name, "condition"));
                    break;
                case FacingCondition f:
                    Byte(Cond.Facing);
                    Byte((int)f.Facing);
                    break;
                case GoldCondition gold:
                {
                    if (gold.Amount is < 0 or > DatabaseData.MaxGold)
                    {
                        context.Error(FormattableString.Invariant($"condition: {gold.Amount} gold is outside 0-{DatabaseData.MaxGold:N0}"));
                    }
                    var amount = Math.Clamp(gold.Amount, 0, DatabaseData.MaxGold);
                    Byte(gold.AtLeast ? Cond.GoldAtLeast : Cond.GoldAtMost);
                    Byte(amount);
                    Byte(amount >> 8);
                    Byte(amount >> 16);
                    break;
                }
                case ItemCondition item:
                    Byte(item.Held ? Cond.ItemHeld : Cond.ItemNotHeld);
                    Byte(context.ItemId(item.Item, "condition"));
                    break;
                case ActorCondition actor:
                    Byte(actor.InParty ? Cond.InParty : Cond.NotInParty);
                    Byte(context.ActorId(actor.Actor, "condition"));
                    break;
                case StateCondition state:
                    Byte(state.Has ? Cond.HasState : Cond.NotState);
                    Byte(context.ActorId(state.Actor, "condition"));
                    Byte(context.StateId(state.State, "condition"));
                    break;
                case SkillCondition skill:
                    Byte(skill.Knows ? Cond.KnowsSkill : Cond.NotSkill);
                    Byte(context.ActorId(skill.Actor, "condition"));
                    Byte(context.SkillId(skill.Skill, "condition"));
                    break;
                default:
                    context.Error($"unknown condition {condition.GetType().Name}");
                    Byte(Cond.SwitchOn);
                    Word(1);
                    break;
            }
        }

        private void Operand(Operand operand, Context context)
        {
            switch (operand.Kind)
            {
                case OperandKind.Constant:
                    Byte(OperandCode.Constant);
                    Word(context.Value(operand.Value, "value"));
                    break;
                case OperandKind.Variable:
                    Byte(OperandCode.Variable);
                    Word(context.VariableId(operand.Value, "operand"));
                    break;
                case OperandKind.Random:
                    if (operand.Value > operand.Max)
                    {
                        context.Error($"random number from {operand.Value} to {operand.Max}: the minimum is larger than the maximum");
                    }
                    Byte(OperandCode.Random);
                    Word(context.Value(operand.Value, "random minimum"));
                    Word(context.Value(operand.Max, "random maximum"));
                    break;
                case OperandKind.PlayerX:
                    Byte(OperandCode.PlayerX);
                    break;
                case OperandKind.PlayerY:
                    Byte(OperandCode.PlayerY);
                    break;
                case OperandKind.PlayerFacing:
                    Byte(OperandCode.PlayerFacing);
                    break;
                case OperandKind.MapIndex:
                    Byte(OperandCode.MapIndex);
                    break;
                case OperandKind.Gold:
                    Byte(OperandCode.Gold);
                    break;
                case OperandKind.ItemCount:
                    Byte(OperandCode.ItemCount);
                    Word(context.ItemId(operand.Value, "operand"));
                    break;
                case OperandKind.PartySize:
                    Byte(OperandCode.PartySize);
                    break;
                case OperandKind.ActorLevel:
                    Byte(OperandCode.ActorLevel);
                    Word(context.ActorId(operand.Value, "operand"));
                    break;
                case OperandKind.ActorHp:
                    Byte(OperandCode.ActorHp);
                    Word(context.ActorId(operand.Value, "operand"));
                    break;
                default:
                    context.Error($"unknown operand kind {operand.Kind}");
                    break;
            }
        }
    }
}
