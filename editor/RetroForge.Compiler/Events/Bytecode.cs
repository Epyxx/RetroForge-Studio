// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace RetroForge.Compiler.Events;

/// <summary>
/// Event bytecode. Opcodes are even, so the engine dispatches with
/// <c>JMP (table,X)</c> on the opcode byte. All multi-byte values are little endian. Jump
/// targets are byte offsets from the start of the map's event blob.
/// </summary>
public static class Op
{
    /// <summary>End of the commands (also "exit").</summary>
    public const byte End = 0x00;
    /// <summary>position8 (<see cref="Core.Project.WindowPosition"/>), message bytes (TextEncoder), terminated by $00.</summary>
    public const byte Text = 0x02;
    /// <summary>count8, cancel8 ($FF = B does nothing), position8, count × target16, count × option text ($00-terminated).</summary>
    public const byte Choices = 0x04;
    /// <summary>target16.</summary>
    public const byte Jump = 0x06;
    /// <summary>condition, target16: jump if the condition is false.</summary>
    public const byte JumpIfNot = 0x08;
    /// <summary>frames16.</summary>
    public const byte Wait = 0x0A;
    /// <summary>id16, value8 (0 off, 1 on, 2 toggle).</summary>
    public const byte Switch = 0x0C;
    /// <summary>id16, operation8 (set, add, sub, mul, div, mod), operand.</summary>
    public const byte Variable = 0x0E;
    /// <summary>index8 (A-D = 0-3), value8.</summary>
    public const byte SelfSwitch = 0x10;
    /// <summary>map16, x16, y16, facing8 ($FF = keep).</summary>
    public const byte Teleport = 0x12;
    /// <summary>target8, flags8 (bits 4-6: speed, 0 = the target's own), count8, steps8 × count.</summary>
    public const byte Move = 0x14;
    public const byte WaitMoves = 0x16;
    /// <summary>target8, x16, y16.</summary>
    public const byte EventPosition = 0x18;
    public const byte Erase = 0x1A;
    /// <summary>out8 (1 = to black), frames8.</summary>
    public const byte Fade = 0x1C;
    /// <summary>song8 (<see cref="StopMusic"/> = stop the music).</summary>
    public const byte PlayMusic = 0x1E;
    /// <summary>speed16 (driver fade speed, see DriverModel.FadeSpeed).</summary>
    public const byte FadeMusic = 0x20;
    /// <summary>effect8.</summary>
    public const byte PlaySound = 0x22;
    /// <summary>operation8 (0 add, 1 remove), amount.</summary>
    public const byte Gold = 0x24;
    /// <summary>item8, operation8, amount.</summary>
    public const byte Items = 0x26;
    /// <summary>actor8, operation8.</summary>
    public const byte Party = 0x28;
    /// <summary>actor8 (0 = whole party), operation8, amount.</summary>
    public const byte Exp = 0x2A;
    /// <summary>actor8, operation8, amount.</summary>
    public const byte Level = 0x2C;
    /// <summary>actor8, operation8, amount.</summary>
    public const byte Hp = 0x2E;
    /// <summary>actor8, operation8, amount.</summary>
    public const byte Mp = 0x30;
    /// <summary>actor8 (0 = whole party).</summary>
    public const byte Recover = 0x32;
    /// <summary>actor8, slot8, item8 (0 = take off).</summary>
    public const byte Equip = 0x34;
    /// <summary>actor8, name (Latin-1, $00-terminated), strip16 (its menu strip).</summary>
    public const byte Name = 0x36;
    /// <summary>allowed8 (1 = the main menu opens with X).</summary>
    public const byte MenuAccess = 0x38;
    /// <summary>kind8 (0 buy and sell, 1 buy only, 2 sell only), count8, count × item8: the shop screen.</summary>
    public const byte Shop = 0x3A;
    /// <summary>The save screen.</summary>
    public const byte SaveMenu = 0x3C;
    /// <summary>allowed8 (1 = the main menu's save command is available).</summary>
    public const byte SaveAccess = 0x3E;
    /// <summary>The game over screen, then the title (a restart).</summary>
    public const byte GameOver = 0x40;
    /// <summary>The title screen (a restart).</summary>
    public const byte ToTitle = 0x42;
    /// <summary>speed8 (<see cref="Core.Project.MoveSpeed"/>): the player's own speed.</summary>
    public const byte PlayerSpeed = 0x44;
    /// <summary>actor8 (0 = whole party), operation8 (0 add, 1 remove), state8.</summary>
    public const byte State = 0x46;
    /// <summary>actor8, operation8 (0 learn, 1 forget), skill8.</summary>
    public const byte Skills = 0x48;
    /// <summary>
    /// troop8 (0 = one of the map's encounter troops), flags8 (<see cref="BattleEscape"/>,
    /// <see cref="BattleBranches"/>), with branches the targets after a victory, a defeat and an
    /// escape (words): the main loop runs the battle while the context waits.
    /// </summary>
    public const byte Battle = 0x4A;
    /// <summary>red8 green8 blue8 (signed), frames8, wait8: the map screen's tint.</summary>
    public const byte Tint = 0x4C;
    /// <summary>red8 green8 blue8, frames8, wait8: a flash that fades.</summary>
    public const byte Flash = 0x4E;
    /// <summary>strength8, speed8, frames16, wait8: the screen shakes sideways.</summary>
    public const byte Shake = 0x50;
    /// <summary>size8, frames8, wait8: the mosaic of BG1 and BG2.</summary>
    public const byte Mosaic = 0x52;
    /// <summary>shape8, flags8 (<see cref="TransitionShow"/>, <see cref="TransitionCenter"/>), frames8: the screen hides or shows; the context waits.</summary>
    public const byte Transition = 0x54;
    /// <summary>kind8, strength8: the weather until the next map change.</summary>
    public const byte Weather = 0x56;
    /// <summary>visible8 (1 = the HUD shows, 0 = hidden).</summary>
    public const byte Hud = 0x58;
    public const byte TransitionShow = 0x01;
    public const byte TransitionCenter = 0x02;
    public const byte BattleEscape = 0x01;
    public const byte BattleBranches = 0x02;

    public const byte TargetPlayer = 0xFF;
    public const byte TargetThis = 0xFE;
    public const byte MoveRepeat = 0x01;
    public const byte MoveSkippable = 0x02;
    public const byte MoveWait = 0x04;
    /// <summary>Bits 4-6 of a move route's flags: its speed (0 = the target's own).</summary>
    public const int MoveSpeedShift = 4;
    public const byte KeepFacing = 0xFF;
    public const byte NoCancel = 0xFF;

    /// <summary>Text position byte: a face number follows (bit 6: on the right).</summary>
    public const byte TextFace = 0x80;
    public const byte TextFaceRight = 0x40;
    public const byte StopMusic = 0xFF;
    public const byte WholeParty = 0;
}

/// <summary>
/// Amounts of the party commands: kind8 (<see cref="Constant"/>: value24, unsigned;
/// <see cref="Variable"/>: id16, negative values count as 0).
/// </summary>
public static class AmountCode
{
    public const byte Constant = 0;
    public const byte Variable = 1;
}

/// <summary>Condition types after <see cref="Op.JumpIfNot"/>.</summary>
public static class Cond
{
    /// <summary>id16.</summary>
    public const byte SwitchOn = 0;
    public const byte SwitchOff = 1;
    /// <summary>id16, compare8 (eq, ne, lt, le, gt, ge; signed), operand.</summary>
    public const byte Variable = 2;
    /// <summary>index8.</summary>
    public const byte SelfOn = 3;
    public const byte SelfOff = 4;
    /// <summary>facing8.</summary>
    public const byte Facing = 5;
    /// <summary>value24: gold ≥ value.</summary>
    public const byte GoldAtLeast = 6;
    /// <summary>value24: gold ≤ value.</summary>
    public const byte GoldAtMost = 7;
    /// <summary>item8: carried at least once.</summary>
    public const byte ItemHeld = 8;
    public const byte ItemNotHeld = 9;
    /// <summary>actor8.</summary>
    public const byte InParty = 10;
    public const byte NotInParty = 11;
    /// <summary>actor8, state8.</summary>
    public const byte HasState = 12;
    public const byte NotState = 13;
    /// <summary>actor8, skill8.</summary>
    public const byte KnowsSkill = 14;
    public const byte NotSkill = 15;
}

/// <summary>Operand kinds: kind8, then value16 (constant), id16 (variable), min16 max16 (random) or nothing.</summary>
public static class OperandCode
{
    public const byte Constant = 0;
    public const byte Variable = 1;
    public const byte Random = 2;
    public const byte PlayerX = 3;
    public const byte PlayerY = 4;
    public const byte PlayerFacing = 5;
    public const byte MapIndex = 6;
    public const byte Gold = 7;
    /// <summary>id16 (item).</summary>
    public const byte ItemCount = 8;
    public const byte PartySize = 9;
    /// <summary>id16 (actor).</summary>
    public const byte ActorLevel = 10;
    /// <summary>id16 (actor).</summary>
    public const byte ActorHp = 11;
}

/// <summary>
/// Layout of a map's event blob: header, event records, page records, then the scripts.
/// The engine reads it in place (not compressed).
/// </summary>
public static class EventLayout
{
    public const int HeaderSize = 2;             // word: event count
    public const int EventSize = 8;
    public const int EventX = 0;                 // byte
    public const int EventY = 1;                 // byte
    public const int EventPageCount = 2;         // byte
    public const int EventSelfSlot = 4;          // word: global self switch slot (4 bits each)
    public const int EventFirstPage = 6;         // word: blob offset of the first page record
    public const int PageSize = 20;
    public const int PageFlags = 0;              // byte: bit 0 switch, 1 switch 2, 2 variable, 3 self switch
    public const int PageSelfSwitch = 1;         // byte: 0-3
    public const int PageSwitch = 2;             // word
    public const int PageSwitch2 = 4;            // word
    public const int PageVariable = 6;           // word
    public const int PageVariableMin = 8;        // word, signed
    public const int PageCharset = 10;           // byte: 0 = none, n = charset n - 1 of the map
    public const int PageFacing = 11;            // byte
    public const int PageTrigger = 12;           // byte: action, touch, autorun, parallel
    public const int PagePriority = 13;          // byte: below, same, above
    public const int PageMovement = 14;          // byte: fixed, random, route
    public const int PageSpeed = 15;             // byte: speed (bits 0-3), frequency of random movement (bits 4-7)
    public const int PageScript = 16;            // word: blob offset of the commands
    public const int PageRoute = 18;             // word: blob offset of flags8, count8, steps (or $FFFF)
    public const byte FlagSwitch = 1;
    public const byte FlagSwitch2 = 2;
    public const byte FlagVariable = 4;
    public const byte FlagSelfSwitch = 8;
}

/// <summary>Turns a compiled event blob back into readable text (tests, debugging).</summary>
public static class EventDisassembler
{
    private static readonly string[] Operations = ["set", "add", "sub", "mul", "div", "mod"];
    private static readonly string[] Compares = ["==", "!=", "<", "<=", ">", ">="];
    private static readonly string[] Facings = ["down", "left", "right", "up"];
    private static readonly string[] Slots = ["weapon", "shield", "helmet", "armor", "accessory"];

    public static string Disassemble(byte[] blob)
    {
        var sb = new StringBuilder();
        var count = Word(blob, 0);
        var scriptStarts = new SortedSet<int>();
        for (var e = 0; e < count; e++)
        {
            var record = EventLayout.HeaderSize + e * EventLayout.EventSize;
            var pages = blob[record + EventLayout.EventPageCount];
            sb.Append(Inv($"event {e} at ({blob[record]},{blob[record + 1]}) self slot {Word(blob, record + EventLayout.EventSelfSlot)}\n"));
            for (var p = 0; p < pages; p++)
            {
                var page = Word(blob, record + EventLayout.EventFirstPage) + p * EventLayout.PageSize;
                var script = Word(blob, page + EventLayout.PageScript);
                scriptStarts.Add(script);
                sb.Append(Inv($"  page {p}: flags {blob[page]} trigger {blob[page + EventLayout.PageTrigger]} ")
                    + Inv($"priority {blob[page + EventLayout.PagePriority]} charset {blob[page + EventLayout.PageCharset]} script @{script:X4}\n"));
            }
        }
        foreach (var start in scriptStarts)
        {
            sb.Append(Inv($"script @{start:X4}\n"));
            var pc = start;
            while (true)
            {
                var line = Instruction(blob, ref pc, out var end);
                sb.Append("  ").Append(line).Append('\n');
                if (end)
                {
                    break;
                }
            }
        }
        return sb.ToString();
    }

    /// <summary>One instruction at <paramref name="pc"/>; <paramref name="end"/> is true after End.</summary>
    public static string Instruction(byte[] blob, ref int pc, out bool end)
    {
        var at = pc;
        var op = blob[pc++];
        end = false;
        string text;
        switch (op)
        {
            case Op.End:
                end = true;
                text = "end";
                break;
            case Op.Text:
            {
                var code = blob[pc++];
                var position = Position((byte)(code & 0x3F));
                var face = (code & Op.TextFace) == 0 ? string.Empty
                    : Inv($"face {blob[pc++]} {((code & Op.TextFaceRight) != 0 ? "right" : "left")} ");
                text = $"text {position}{face}\"{ReadString(blob, ref pc)}\"";
                break;
            }
            case Op.Choices:
            {
                var n = blob[pc++];
                var cancel = blob[pc++];
                var position = Position(blob[pc++]);
                var targets = new List<int>();
                for (var i = 0; i < n; i++)
                {
                    targets.Add(Read16(blob, ref pc));
                }
                var options = new List<string>();
                for (var i = 0; i < n; i++)
                {
                    options.Add(ReadString(blob, ref pc));
                }
                text = $"choices {position}cancel {(cancel == Op.NoCancel ? "none" : cancel.ToString(CultureInfo.InvariantCulture))} " +
                       string.Join(", ", options.Select((o, i) => Inv($"\"{o}\"->@{targets[i]:X4}")));
                break;
            }
            case Op.Jump:
                text = Inv($"jump @{Read16(blob, ref pc):X4}");
                break;
            case Op.JumpIfNot:
            {
                var condition = Condition(blob, ref pc);
                text = Inv($"jump if not ({condition}) @{Read16(blob, ref pc):X4}");
                break;
            }
            case Op.Wait:
                text = Inv($"wait {Read16(blob, ref pc)}");
                break;
            case Op.Switch:
            {
                var id = Read16(blob, ref pc);
                text = Inv($"switch {id} {(blob[pc++] switch { 0 => "off", 1 => "on", _ => "toggle" })}");
                break;
            }
            case Op.Variable:
            {
                var id = Read16(blob, ref pc);
                var operation = Operations[blob[pc++]];
                text = Inv($"variable {id} {operation} {Operand(blob, ref pc)}");
                break;
            }
            case Op.SelfSwitch:
            {
                var index = blob[pc++];
                text = $"self {(char)('A' + index)} {(blob[pc++] != 0 ? "on" : "off")}";
                break;
            }
            case Op.Teleport:
            {
                var map = Read16(blob, ref pc);
                var x = Read16(blob, ref pc);
                var y = Read16(blob, ref pc);
                var facing = blob[pc++];
                text = Inv($"teleport map {map} ({x},{y}) {(facing == Op.KeepFacing ? "keep" : Facings[facing])}");
                break;
            }
            case Op.Move:
            {
                var target = blob[pc++];
                text = $"move {Target(target)} {Steps(blob, ref pc)}";
                break;
            }
            case Op.WaitMoves:
                text = "wait moves";
                break;
            case Op.EventPosition:
            {
                var target = blob[pc++];
                var x = Read16(blob, ref pc);
                text = Inv($"position {Target(target)} ({x},{Read16(blob, ref pc)})");
                break;
            }
            case Op.Erase:
                text = "erase";
                break;
            case Op.Fade:
            {
                var fadeOut = blob[pc++] != 0;
                text = Inv($"fade {(fadeOut ? "out" : "in")} {blob[pc++]}");
                break;
            }
            case Op.PlayMusic:
            {
                var song = blob[pc++];
                text = song == Op.StopMusic ? "music stop" : Inv($"music {song}");
                break;
            }
            case Op.FadeMusic:
                text = Inv($"fade music {blob[pc] | blob[pc + 1] << 8}");
                pc += 2;
                break;
            case Op.PlaySound:
                text = Inv($"sound {blob[pc++]}");
                break;
            case Op.Gold:
            {
                var operation = blob[pc++] == 0 ? "+" : "-";
                text = $"gold {operation}{Amount(blob, ref pc)}";
                break;
            }
            case Op.Items:
            {
                var item = blob[pc++];
                var operation = blob[pc++] == 0 ? "+" : "-";
                text = Inv($"items {item} {operation}{Amount(blob, ref pc)}");
                break;
            }
            case Op.Party:
            {
                var actor = blob[pc++];
                text = Inv($"party {(blob[pc++] == 0 ? "add" : "remove")} {actor}");
                break;
            }
            case Op.Exp or Op.Level or Op.Hp or Op.Mp:
            {
                var actor = Actor(blob[pc++]);
                var operation = blob[pc++] == 0 ? "+" : "-";
                var what = op switch { Op.Exp => "exp", Op.Level => "level", Op.Hp => "hp", _ => "mp" };
                text = $"{what} {actor} {operation}{Amount(blob, ref pc)}";
                break;
            }
            case Op.Recover:
                text = $"recover {Actor(blob[pc++])}";
                break;
            case Op.Equip:
            {
                var actor = blob[pc++];
                var slot = Slots[blob[pc++]];
                text = Inv($"equip {actor} {slot} {blob[pc++]}");
                break;
            }
            case Op.Name:
            {
                var actor = blob[pc++];
                var name = ReadString(blob, ref pc);
                text = Inv($"name {actor} \"{name}\" strip {Read16(blob, ref pc)}");
                break;
            }
            case Op.MenuAccess:
                text = blob[pc++] != 0 ? "menu allowed" : "menu forbidden";
                break;
            case Op.Hud:
                text = blob[pc++] != 0 ? "hud show" : "hud hide";
                break;
            case Op.State:
            {
                var actor = Actor(blob[pc++]);
                var operation = blob[pc++] == 0 ? "add" : "remove";
                text = Inv($"state {actor} {operation} {blob[pc++]}");
                break;
            }
            case Op.Skills:
            {
                var actor = blob[pc++];
                var operation = blob[pc++] == 0 ? "learn" : "forget";
                text = Inv($"skills {actor} {operation} {blob[pc++]}");
                break;
            }
            case Op.Battle:
            {
                var troop = blob[pc++];
                var flags = blob[pc++];
                text = (troop == 0 ? "battle encounter" : Inv($"battle {troop}")) + ((flags & Op.BattleEscape) != 0 ? " escape" : string.Empty);
                if ((flags & Op.BattleBranches) != 0)
                {
                    var victory = Read16(blob, ref pc);
                    var defeat = Read16(blob, ref pc);
                    text += Inv($" victory {victory:X4} defeat {defeat:X4} escaped {Read16(blob, ref pc):X4}");
                }
                break;
            }
            case Op.Tint or Op.Flash:
            {
                var (r, g, b) = ((sbyte)blob[pc++], (sbyte)blob[pc++], (sbyte)blob[pc++]);
                text = Inv($"{(op == Op.Tint ? "tint" : "flash")} ({r},{g},{b}) {blob[pc++]}") + (blob[pc++] != 0 ? " wait" : string.Empty);
                break;
            }
            case Op.Shake:
            {
                var (strength, speed) = (blob[pc++], blob[pc++]);
                text = Inv($"shake {strength} {speed} {Read16(blob, ref pc)}") + (blob[pc++] != 0 ? " wait" : string.Empty);
                break;
            }
            case Op.Mosaic:
            {
                var size = blob[pc++];
                text = Inv($"mosaic {size} {blob[pc++]}") + (blob[pc++] != 0 ? " wait" : string.Empty);
                break;
            }
            case Op.Transition:
            {
                var shape = (Core.Project.TransitionShape)blob[pc++];
                var flags = blob[pc++];
                text = Inv($"{((flags & Op.TransitionShow) != 0 ? "show" : "hide")} {shape.ToString().ToLowerInvariant()}{((flags & Op.TransitionCenter) != 0 ? " center" : string.Empty)} {blob[pc++]}");
                break;
            }
            case Op.Weather:
            {
                var kind = (Core.Project.WeatherKind)blob[pc++];
                text = Inv($"weather {kind.ToString().ToLowerInvariant()} {blob[pc++]}");
                break;
            }
            case Op.SaveMenu:
                text = "save screen";
                break;
            case Op.GameOver:
                text = "game over";
                break;
            case Op.ToTitle:
                text = "return to title";
                break;
            case Op.PlayerSpeed:
                text = Inv($"player speed {blob[pc++]}");
                break;
            case Op.SaveAccess:
                text = blob[pc++] != 0 ? "saving allowed" : "saving forbidden";
                break;
            case Op.Shop:
            {
                var kind = blob[pc++] switch { 1 => "buy only", 2 => "sell only", _ => "buy and sell" };
                var count = blob[pc++];
                var goods = new List<string>();
                for (var i = 0; i < count; i++)
                {
                    goods.Add(Inv($"{blob[pc++]}"));
                }
                text = $"shop {kind} [{string.Join(" ", goods)}]";
                break;
            }
            default:
                throw new InvalidDataException($"Unknown opcode ${op:X2} at {at:X4}.");
        }
        return Inv($"{at:X4}: ") + text;
    }

    /// <summary>flags8, count8, steps — the body of a move route.</summary>
    public static string Steps(byte[] blob, ref int pc)
    {
        var flags = blob[pc++];
        var count = blob[pc++];
        var steps = new List<string>();
        for (var i = 0; i < count; i++)
        {
            steps.Add(((Core.Project.MoveStep)blob[pc++]).ToString().ToLowerInvariant());
        }
        var options = new List<string>();
        if ((flags & Op.MoveRepeat) != 0) options.Add("repeat");
        if ((flags & Op.MoveSkippable) != 0) options.Add("skip");
        if ((flags & Op.MoveWait) != 0) options.Add("wait");
        if (flags >> Op.MoveSpeedShift is > 0 and var speed) options.Add(Inv($"speed {speed}"));
        return $"[{string.Join(" ", steps)}]{(options.Count > 0 ? " " + string.Join(" ", options) : string.Empty)}";
    }

    /// <summary>A window position for the listing: nothing for the bottom (the default).</summary>
    private static string Position(byte position) => position switch
    {
        0 => string.Empty,
        1 => "middle ",
        2 => "top ",
        _ => Inv($"position {position} "),
    };

    private static string Target(byte target) => target switch
    {
        Op.TargetPlayer => "player",
        Op.TargetThis => "this",
        _ => Inv($"event {target}"),
    };

    private static string Condition(byte[] blob, ref int pc)
    {
        var type = blob[pc++];
        switch (type)
        {
            case Cond.SwitchOn:
                return Inv($"switch {Read16(blob, ref pc)} on");
            case Cond.SwitchOff:
                return Inv($"switch {Read16(blob, ref pc)} off");
            case Cond.Variable:
            {
                var id = Read16(blob, ref pc);
                var compare = Compares[blob[pc++]];
                return Inv($"variable {id} {compare} {Operand(blob, ref pc)}");
            }
            case Cond.SelfOn:
                return $"self {(char)('A' + blob[pc++])} on";
            case Cond.SelfOff:
                return $"self {(char)('A' + blob[pc++])} off";
            case Cond.Facing:
                return $"facing {Facings[blob[pc++]]}";
            case Cond.GoldAtLeast:
                return Inv($"gold >= {Read24(blob, ref pc)}");
            case Cond.GoldAtMost:
                return Inv($"gold <= {Read24(blob, ref pc)}");
            case Cond.ItemHeld:
                return Inv($"item {blob[pc++]} held");
            case Cond.ItemNotHeld:
                return Inv($"item {blob[pc++]} not held");
            case Cond.InParty:
                return Inv($"actor {blob[pc++]} in party");
            case Cond.NotInParty:
                return Inv($"actor {blob[pc++]} not in party");
            case Cond.HasState:
            case Cond.NotState:
            {
                var actor = blob[pc++];
                return Inv($"actor {actor} {(type == Cond.HasState ? "has" : "has no")} state {blob[pc++]}");
            }
            case Cond.KnowsSkill:
            case Cond.NotSkill:
            {
                var actor = blob[pc++];
                return Inv($"actor {actor} {(type == Cond.KnowsSkill ? "knows" : "does not know")} skill {blob[pc++]}");
            }
            default:
                throw new InvalidDataException($"Unknown condition {type}.");
        }
    }

    private static string Operand(byte[] blob, ref int pc)
    {
        var kind = blob[pc++];
        return kind switch
        {
            OperandCode.Constant => ((short)Read16(blob, ref pc)).ToString(CultureInfo.InvariantCulture),
            OperandCode.Variable => Inv($"var[{Read16(blob, ref pc)}]"),
            OperandCode.Random => Inv($"random({(short)Read16(blob, ref pc)}..{(short)Read16(blob, ref pc)})"),
            OperandCode.PlayerX => "player.x",
            OperandCode.PlayerY => "player.y",
            OperandCode.PlayerFacing => "player.facing",
            OperandCode.MapIndex => "map",
            OperandCode.Gold => "gold",
            OperandCode.ItemCount => Inv($"items[{Read16(blob, ref pc)}]"),
            OperandCode.PartySize => "party.size",
            OperandCode.ActorLevel => Inv($"actor[{Read16(blob, ref pc)}].level"),
            OperandCode.ActorHp => Inv($"actor[{Read16(blob, ref pc)}].hp"),
            _ => throw new InvalidDataException($"Unknown operand kind {kind}."),
        };
    }

    private static string Amount(byte[] blob, ref int pc)
    {
        var kind = blob[pc++];
        return kind switch
        {
            AmountCode.Constant => Read24(blob, ref pc).ToString(CultureInfo.InvariantCulture),
            AmountCode.Variable => Inv($"var[{Read16(blob, ref pc)}]"),
            _ => throw new InvalidDataException($"Unknown amount kind {kind}."),
        };
    }

    private static string Actor(byte actor) => actor == Op.WholeParty ? "party" : Inv($"{actor}");

    private static int Read24(byte[] blob, ref int pc)
    {
        var value = blob[pc] | blob[pc + 1] << 8 | blob[pc + 2] << 16;
        pc += 3;
        return value;
    }

    private static string ReadString(byte[] blob, ref int pc)
    {
        var start = pc;
        while (blob[pc] != 0)
        {
            pc++;
        }
        var bytes = blob[start..pc];
        pc++;
        return Encoding.Latin1.GetString(bytes).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\f", "\\f", StringComparison.Ordinal);
    }

    private static int Word(byte[] blob, int offset) => blob[offset] | blob[offset + 1] << 8;

    private static int Read16(byte[] blob, ref int pc)
    {
        var value = Word(blob, pc);
        pc += 2;
        return value;
    }

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
