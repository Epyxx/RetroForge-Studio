// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.Core.Editing;

public enum CommandRowKind
{
    /// <summary>The first line of a command.</summary>
    Command,
    /// <summary>Further lines of a command (message and comment lines).</summary>
    Continuation,
    /// <summary>Start of a branch: ":When [Yes]", ":Else".</summary>
    Branch,
    /// <summary>":End" or ":Repeat" of a block command.</summary>
    End,
    /// <summary>The empty line at the end of every list, where new commands are added.</summary>
    Insert,
}

/// <summary>
/// One line of the command list as the event editor shows it (RPG Maker style).
/// <see cref="Command"/> is what Edit, Delete and Move act on (for branch and end lines: the
/// block command they belong to), found at <see cref="Owner"/>[<see cref="OwnerIndex"/>].
/// A new command goes to <see cref="InsertList"/> at <see cref="InsertIndex"/>: before a
/// selected command, at the start of a selected branch, after a selected block end, or at the
/// end of the list for the empty line.
/// </summary>
public sealed record CommandRow(
    int Depth,
    string Text,
    CommandRowKind Kind,
    EventCommand? Command,
    List<EventCommand>? Owner,
    int OwnerIndex,
    List<EventCommand> InsertList,
    int InsertIndex);

/// <summary>Flattens a command tree into rows and edits it through rows.</summary>
public static class CommandList
{
    public const string CommandMark = "◆";

    public static List<CommandRow> Rows(List<EventCommand> commands, CommandDescriber describer)
    {
        var rows = new List<CommandRow>();
        Add(rows, commands, 0, describer);
        return rows;
    }

    /// <summary>Commands that have something to set in a dialog.</summary>
    public static bool HasParameters(EventCommand command) =>
        command is not (LoopCommand or BreakLoop or ExitEvent or WaitForMoves or EraseEvent or EndBattle);

    public static void Insert(CommandRow at, IEnumerable<EventCommand> commands) =>
        at.InsertList.InsertRange(at.InsertIndex, commands);

    public static bool Delete(CommandRow row)
    {
        if (row.Owner is null)
        {
            return false;
        }
        row.Owner.RemoveAt(row.OwnerIndex);
        return true;
    }

    public static void Replace(CommandRow row, EventCommand command)
    {
        if (row.Owner is not null)
        {
            row.Owner[row.OwnerIndex] = command;
        }
    }

    /// <summary>Swaps the row's command (with its block) with a neighbour in the same list.</summary>
    public static bool Move(CommandRow row, int delta)
    {
        if (row.Owner is not { } list)
        {
            return false;
        }
        var target = row.OwnerIndex + delta;
        if (target < 0 || target >= list.Count)
        {
            return false;
        }
        (list[row.OwnerIndex], list[target]) = (list[target], list[row.OwnerIndex]);
        return true;
    }

    private static void Add(List<CommandRow> rows, List<EventCommand> list, int depth, CommandDescriber describer)
    {
        for (var i = 0; i < list.Count; i++)
        {
            var command = list[i];
            var lines = describer.Lines(command);
            rows.Add(new CommandRow(depth, $"{CommandMark}{lines[0]}", CommandRowKind.Command, command, list, i, list, i));
            for (var k = 1; k < lines.Count; k++)
            {
                rows.Add(new CommandRow(depth, $" : {lines[k]}", CommandRowKind.Continuation, command, list, i, list, i));
            }
            switch (command)
            {
                case ShowChoices choices:
                    foreach (var option in choices.Options)
                    {
                        rows.Add(new CommandRow(depth, $":When [{option.Text}]", CommandRowKind.Branch, command, list, i, option.Commands, 0));
                        Add(rows, option.Commands, depth + 1, describer);
                    }
                    rows.Add(new CommandRow(depth, ":End", CommandRowKind.End, command, list, i, list, i + 1));
                    break;
                case IfCommand branch:
                    Add(rows, branch.Then, depth + 1, describer);
                    if (branch.Else is { } otherwise)
                    {
                        rows.Add(new CommandRow(depth, ":Else", CommandRowKind.Branch, command, list, i, otherwise, 0));
                        Add(rows, otherwise, depth + 1, describer);
                    }
                    rows.Add(new CommandRow(depth, ":End", CommandRowKind.End, command, list, i, list, i + 1));
                    break;
                case LoopCommand loop:
                    Add(rows, loop.Body, depth + 1, describer);
                    rows.Add(new CommandRow(depth, ":Repeat", CommandRowKind.End, command, list, i, list, i + 1));
                    break;
                case StartBattle { Victory: { } victory, Escaped: { } escaped, Defeated: { } defeated }:
                    foreach (var (label, block) in new[] { ("victory", victory), ("escape", escaped), ("defeat", defeated) })
                    {
                        rows.Add(new CommandRow(depth, $":When {label}", CommandRowKind.Branch, command, list, i, block, 0));
                        Add(rows, block, depth + 1, describer);
                    }
                    rows.Add(new CommandRow(depth, ":End", CommandRowKind.End, command, list, i, list, i + 1));
                    break;
                case Inn { Stayed: { } stayed, NotStayed: { } notStayed }:
                    rows.Add(new CommandRow(depth, ":When staying", CommandRowKind.Branch, command, list, i, stayed, 0));
                    Add(rows, stayed, depth + 1, describer);
                    rows.Add(new CommandRow(depth, ":When not staying", CommandRowKind.Branch, command, list, i, notStayed, 0));
                    Add(rows, notStayed, depth + 1, describer);
                    rows.Add(new CommandRow(depth, ":End", CommandRowKind.End, command, list, i, list, i + 1));
                    break;
            }
        }
        rows.Add(new CommandRow(depth, CommandMark, CommandRowKind.Insert, null, null, -1, list, list.Count));
    }
}

/// <summary>
/// Human-readable text for commands, conditions and operands, with switch, variable, map,
/// event, actor and item names.
/// </summary>
public sealed class CommandDescriber(SystemData system, IReadOnlyDictionary<string, GameMap> maps, IReadOnlyList<MapEvent> events,
    DatabaseData? database = null)
{
    private readonly DatabaseData _db = database ?? new DatabaseData();

    /// <summary>A line that stands for a page break in the message editor.</summary>
    public const string PageMarker = "[page]";

    private const int MaxStepsShown = 8;

    /// <summary>Message text for editing: page breaks (\f) become <see cref="PageMarker"/> lines.</summary>
    public static string ToEditorText(string text) =>
        string.Join("\n" + PageMarker + "\n", text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\f'));

    /// <summary>The inverse of <see cref="ToEditorText"/>.</summary>
    public static string FromEditorText(string text)
    {
        var pages = new List<List<string>> { new() };
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Trim() == PageMarker)
            {
                pages.Add([]);
            }
            else
            {
                pages[^1].Add(line);
            }
        }
        return string.Join('\f', pages.Select(p => string.Join('\n', p)));
    }

    public static string Step(MoveStep step) => step switch
    {
        MoveStep.Up => "Up",
        MoveStep.Down => "Down",
        MoveStep.Left => "Left",
        MoveStep.Right => "Right",
        MoveStep.TurnUp => "Turn up",
        MoveStep.TurnDown => "Turn down",
        MoveStep.TurnLeft => "Turn left",
        MoveStep.TurnRight => "Turn right",
        MoveStep.FacePlayer => "Face player",
        MoveStep.Wait => "Wait",
        _ => step.ToString(),
    };

    public static string Steps(IReadOnlyList<MoveStep> steps)
    {
        if (steps.Count == 0)
        {
            return "no steps";
        }
        var text = string.Join(", ", steps.Take(MaxStepsShown).Select(Step));
        return steps.Count > MaxStepsShown ? Invariant($"{text}, … ({steps.Count} steps)") : text;
    }

    public static string ComparisonSymbol(Comparison comparison) => comparison switch
    {
        Comparison.Equal => "=",
        Comparison.NotEqual => "≠",
        Comparison.Less => "<",
        Comparison.LessOrEqual => "≤",
        Comparison.Greater => ">",
        _ => "≥",
    };

    public static string OperationSymbol(VariableOperation operation) => operation switch
    {
        VariableOperation.Set => "=",
        VariableOperation.Add => "+=",
        VariableOperation.Subtract => "-=",
        VariableOperation.Multiply => "*=",
        VariableOperation.Divide => "/=",
        _ => "%=",
    };

    /// <summary>The command's lines; messages and comments can have several.</summary>
    public List<string> Lines(EventCommand command) => command switch
    {
        ShowText text => Prefixed(TextPrefix(text), ToEditorText(text.Text)),
        Comment comment => Prefixed("Comment: ", comment.Text),
        _ => [Describe(command)],
    };

    public string Describe(EventCommand command) => command switch
    {
        ShowText text => Lines(text)[0],
        Comment comment => Lines(comment)[0],
        ShowChoices choices => "Show choices: " + string.Join(" / ", choices.Options.Select(o => o.Text)) +
                               (choices.Cancel >= 0 && choices.Cancel < choices.Options.Count
                                   ? $" (B: {choices.Options[choices.Cancel].Text})"
                                   : string.Empty) +
                               (choices.Position == WindowPosition.Bottom ? string.Empty : $" ({PositionName(choices.Position)})"),
        IfCommand branch => "If " + Condition(branch.Condition),
        LoopCommand => "Loop",
        BreakLoop => "Break loop",
        ExitEvent => "Exit event",
        WaitCommand wait => Invariant($"Wait {wait.Frames} frames ({wait.Frames / 60.0:0.##} s)"),
        SetSwitch set => $"Switch [{Switch(set.Id)}] " + set.Value switch
        {
            SwitchValue.On => "= ON",
            SwitchValue.Off => "= OFF",
            _ => "toggle",
        },
        SetVariable set => $"Variable [{Variable(set.Id)}] {OperationSymbol(set.Operation)} {Operand(set.Operand)}",
        SetSelfSwitch self => $"Self switch {self.Name} = {(self.On ? "ON" : "OFF")}",
        Teleport teleport => Invariant($"Teleport: {MapName(teleport.Map)} ({teleport.X}, {teleport.Y})") +
                             (teleport.Facing is { } facing ? $", facing {Lower(facing)}" : string.Empty) +
                             (teleport.Transition is { } transition ? Invariant($", {ShapeName(transition.Shape)} ({transition.Frames} frames)") : string.Empty),
        MoveRoute move => $"Move route: {Target(move.Target)} – {Steps(move.Steps)}{RouteFlags(move)}",
        WaitForMoves => "Wait for all moves",
        SetEventPosition position => Invariant($"Event position: {Target(position.Target)} to ({position.X}, {position.Y})"),
        EraseEvent => "Erase event",
        FadeScreen fade => Invariant($"Fade {(fade.Out ? "out" : "in")} over {fade.Frames} frames"),
        PlayMusic music => music.Song is null ? "Stop the music" : $"Play music: {music.Song}",
        FadeOutMusic fadeMusic => Invariant($"Fade out the music over {fadeMusic.Seconds:0.##} s"),
        PlaySound sound => $"Play sound: {(sound.Sound.Length == 0 ? "(none)" : sound.Sound)}",
        ChangeGold gold => $"Change gold: {Sign(gold.Operation)}{Amount(gold.Amount)} {_db.Terms.Currency}",
        ChangeItems items => $"Change items: {Item(items.Item)} {Sign(items.Operation)}{Amount(items.Amount)}",
        ChangeParty party => $"Change party: {(party.Operation == ChangeOperation.Add ? "add" : "remove")} {Actor(party.Actor)}",
        ChangeExp change => $"Change EXP: {Target(change)} {Sign(change.Operation)}{Amount(change.Amount)}",
        ChangeLevel change => $"Change level: {Target(change)} {Sign(change.Operation)}{Amount(change.Amount)}",
        ChangeHp change => $"Change HP: {Target(change)} {Sign(change.Operation)}{Amount(change.Amount)}",
        ChangeMp change => $"Change MP: {Target(change)} {Sign(change.Operation)}{Amount(change.Amount)}",
        RecoverAll recover => $"Full recovery: {PartyMember(recover.Actor)}",
        ChangeEquipment equip => $"Change equipment: {Actor(equip.Actor)}, {_db.Terms[equip.Slot]} = " +
                                 (equip.Item == 0 ? "(nothing)" : Item(equip.Item)),
        ChangeName name => $"Change name: {Actor(name.Actor)} → \"{name.Name}\"",
        ChangeState state => $"Change state: {PartyMember(state.Actor)} {(state.Operation == ChangeOperation.Add ? "gets" : "loses")} {State(state.State)}",
        ChangeSkills skills => $"Change skills: {Actor(skills.Actor)} {(skills.Operation == ChangeOperation.Add ? "learns" : "forgets")} {Skill(skills.Skill)}",
        StartBattle battle => $"Start battle: {(battle.Troop == 0 ? "an encounter of the map" : Troop(battle.Troop))}" +
                              (battle.CanEscape ? "" : ", no escape") + (battle.HasBranches ? ", branches" : ", defeat ends the game"),
        ChangeBattlerHp hp => Invariant($"Change battler HP: {Battler(hp.Side, hp.Slot)} {Sign(hp.Operation)}{hp.Amount}"),
        ChangeBattlerState state => $"Change battler state: {Battler(state.Side, state.Slot)} {(state.Operation == ChangeOperation.Add ? "gets" : "loses")} {State(state.State)}",
        EndBattle => "End the battle",
        TintScreen tint => Invariant($"Tint screen: red {tint.Red:+0;-0;0}, green {tint.Green:+0;-0;0}, blue {tint.Blue:+0;-0;0}, {Frames(tint.Frames, tint.Wait)}"),
        FlashScreen flash => Invariant($"Flash screen: ({flash.Red}, {flash.Green}, {flash.Blue}), {Frames(flash.Frames, flash.Wait)}"),
        ShakeScreen shake => Invariant($"Shake screen: strength {shake.Strength}, speed {shake.Speed}, {Frames(shake.Frames, shake.Wait)}"),
        ScreenTransition transition => Invariant($"{(transition.Show ? "Show" : "Hide")} screen: {ShapeName(transition.Shape)}{(transition.Shape == TransitionShape.Iris && transition.OnScreenCenter ? " (screen middle)" : string.Empty)}, {transition.Frames} frames"),
        SetMosaic mosaic => Invariant($"Mosaic: {(mosaic.Size == 0 ? "off" : Invariant($"size {mosaic.Size}"))}, {Frames(mosaic.Frames, mosaic.Wait)}"),
        SetWeather weather => weather.Kind == WeatherKind.None ? "Weather: none" : Invariant($"Weather: {WeatherName(weather.Kind)}, strength {weather.Strength}"),
        MenuAccess access => access.Allowed ? "Allow the main menu" : "Forbid the main menu",
        ShowHud hud => hud.Visible ? "Show the HUD" : "Hide the HUD",
        Shop shop => Shop(shop),
        Inn inn => Invariant($"Inn: {inn.Price:N0} {_db.Terms.Currency}"),
        OpenSaveMenu => "Open the save screen",
        GameOver => "Game over",
        ReturnToTitle => "Return to the title screen",
        ChangePlayerSpeed speed => $"Change player speed: {SpeedName(speed.Speed)}",
        SaveAccess access => access.Allowed ? "Allow saving" : "Forbid saving",
        _ => command.GetType().Name,
    };

    private string Shop(Shop shop)
    {
        var kind = shop.Kind switch
        {
            ShopKind.BuyOnly => "buy only",
            ShopKind.SellOnly => "sell only",
            _ => "buy and sell",
        };
        if (shop.Kind == ShopKind.SellOnly)
        {
            return $"Shop ({kind})";
        }
        var goods = shop.Goods.Select(id => _db.Item(id)?.Name ?? (id < 0 ? "(removed item)" : Invariant($"item {id:D3} (missing)")));
        return $"Shop ({kind}): {(shop.Goods.Count == 0 ? "(no goods)" : string.Join(", ", goods))}";
    }

    public static string WeatherName(WeatherKind kind) => kind switch
    {
        WeatherKind.Rain => "rain",
        WeatherKind.Snow => "snow",
        WeatherKind.Leaves => "falling leaves",
        _ => "none",
    };

    public static string ShapeName(TransitionShape shape) => shape switch
    {
        TransitionShape.Iris => "iris",
        TransitionShape.WipeLeft => "wipe to the left",
        TransitionShape.WipeRight => "wipe to the right",
        TransitionShape.WipeUp => "wipe upwards",
        TransitionShape.WipeDown => "wipe downwards",
        _ => "blinds",
    };

    private static string Frames(int frames, bool wait) =>
        (frames == 0 ? "at once" : Invariant($"{frames} frames")) + (wait && frames > 0 ? " (wait)" : string.Empty);

    private static string Sign(ChangeOperation operation) => operation == ChangeOperation.Add ? "+" : "-";

    /// <summary>An amount: a number or a variable.</summary>
    public string Amount(Operand amount) => amount.Kind == OperandKind.Variable
        ? $"variable [{Variable(amount.Value)}]"
        : Invariant($"{amount.Value:N0}");

    private string Target(ActorAmountCommand change) => PartyMember(change.Actor);

    /// <summary>An actor, or "the whole party" for 0.</summary>
    public string PartyMember(int id) => id == PartyTarget.WholeParty ? "the whole party" : Actor(id);

    /// <summary>"001: Alex", or a note if the actor is missing.</summary>
    public string Actor(int id) => _db.Actor(id) is { } actor
        ? Invariant($"{id:D3}: {actor.Name}")
        : id < 0 ? "(removed actor)" : Invariant($"actor {id:D3} (missing)");

    /// <summary>"003: Potion", or a note if the item is missing.</summary>
    public string Item(int id) => _db.Item(id) is { } item
        ? Invariant($"{id:D3}: {item.Name}")
        : id < 0 ? "(removed item)" : Invariant($"item {id:D3} (missing)");

    /// <summary>"001: Two slimes", or a note if the troop is missing.</summary>
    public string Troop(int id) => _db.Troop(id) is { } troop
        ? Invariant($"{id:D3}: {troop.Name}")
        : id < 0 ? "(removed troop)" : Invariant($"troop {id:D3} (missing)");

    /// <summary>A battler of a troop event: a member or troop slot, or all of a side.</summary>
    public static string Battler(BattlerSide side, int slot) => (side, slot) switch
    {
        (BattlerSide.Party, 0) => "every member",
        (BattlerSide.Party, _) => Invariant($"member {slot}"),
        (_, 0) => "every enemy",
        _ => Invariant($"enemy {slot}"),
    };

    /// <summary>"002: Poison", or a note if the state is missing.</summary>
    public string State(int id) => _db.State(id) is { } state
        ? Invariant($"{id:D3}: {state.Name}")
        : id < 0 ? "(removed state)" : Invariant($"state {id:D3} (missing)");

    /// <summary>"001: Fire", or a note if the skill is missing.</summary>
    public string Skill(int id) => _db.Skill(id) is { } skill
        ? Invariant($"{id:D3}: {skill.Name}")
        : id < 0 ? "(removed skill)" : Invariant($"skill {id:D3} (missing)");

    public string Condition(EventCondition condition) => condition switch
    {
        SwitchCondition s => $"switch [{Switch(s.Id)}] is {(s.On ? "ON" : "OFF")}",
        VariableCondition v => $"variable [{Variable(v.Id)}] {ComparisonSymbol(v.Compare)} {Operand(v.Operand)}",
        SelfSwitchCondition s => $"self switch {s.Name} is {(s.On ? "ON" : "OFF")}",
        FacingCondition f => $"the player faces {Lower(f.Facing)}",
        GoldCondition g => Invariant($"gold {(g.AtLeast ? "≥" : "≤")} {g.Amount:N0}"),
        ItemCondition i => $"{Item(i.Item)} is {(i.Held ? "" : "not ")}carried",
        ActorCondition a => $"{Actor(a.Actor)} is {(a.InParty ? "" : "not ")}in the party",
        StateCondition st => $"{Actor(st.Actor)} {(st.Has ? "has" : "does not have")} {State(st.State)}",
        SkillCondition sk => $"{Actor(sk.Actor)} {(sk.Knows ? "knows" : "does not know")} {Skill(sk.Skill)}",
        _ => condition.GetType().Name,
    };

    public string Operand(Operand operand) => operand.Kind switch
    {
        OperandKind.Constant => Invariant($"{operand.Value}"),
        OperandKind.Variable => $"variable [{Variable(operand.Value)}]",
        OperandKind.Random => Invariant($"random {operand.Value}..{operand.Max}"),
        OperandKind.PlayerX => "player X",
        OperandKind.PlayerY => "player Y",
        OperandKind.PlayerFacing => "player facing",
        OperandKind.MapIndex => "map index",
        OperandKind.Gold => "gold",
        OperandKind.ItemCount => $"number of {Item(operand.Value)}",
        OperandKind.PartySize => "party size",
        OperandKind.ActorLevel => $"level of {Actor(operand.Value)}",
        OperandKind.ActorHp => $"HP of {Actor(operand.Value)}",
        _ => operand.Kind.ToString(),
    };

    public string Switch(int id) => NameLists.Label(system.Switches, id);

    public string Variable(int id) => NameLists.Label(system.Variables, id);

    public string Target(int target)
    {
        if (target == EventTarget.This)
        {
            return "this event";
        }
        if (target == EventTarget.Player)
        {
            return "player";
        }
        var e = events.FirstOrDefault(e => e.Id == target);
        return e is null ? Invariant($"event {target:D4} (missing)") : Invariant($"event {target:D4}: {e.Name}");
    }

    public string MapName(string key) =>
        maps.TryGetValue(key, out var map) ? $"{key} '{map.Name}'" : $"{key} (missing)";

    /// <summary>"Text: ", with the window position and the face if there are any.</summary>
    private static string TextPrefix(ShowText text)
    {
        var notes = new List<string>();
        if (text.Position != WindowPosition.Bottom)
        {
            notes.Add(PositionName(text.Position));
        }
        if (text.Face is { } face)
        {
            notes.Add(Invariant($"face {Path.GetFileNameWithoutExtension(face.Set)} {face.Index + 1}{(face.Right ? " right" : string.Empty)}"));
        }
        return notes.Count == 0 ? "Text: " : $"Text ({string.Join(", ", notes)}): ";
    }

    private static string PositionName(WindowPosition position) => position switch
    {
        WindowPosition.Middle => "middle",
        WindowPosition.Top => "top",
        _ => "bottom",
    };

    /// <summary>A speed as the event commands show it, e.g. "4: normal".</summary>
    public static string SpeedName(MoveSpeed speed) => FormattableString.Invariant($"{(int)speed}: ") + speed switch
    {
        MoveSpeed.Slowest => "slowest",
        MoveSpeed.Slower => "slower",
        MoveSpeed.Slow => "slow",
        MoveSpeed.Fast => "fast",
        MoveSpeed.Fastest => "fastest",
        _ => "normal",
    };

    private static string RouteFlags(MoveRoute move)
    {
        var flags = new List<string>();
        if (move.Repeat)
        {
            flags.Add("repeat");
        }
        if (move.Skippable)
        {
            flags.Add("skip blocked");
        }
        if (move.Wait)
        {
            flags.Add("wait");
        }
        if (move.Speed is { } speed)
        {
            flags.Add($"speed {SpeedName(speed)}");
        }
        return flags.Count == 0 ? string.Empty : $" ({string.Join(", ", flags)})";
    }

    private static List<string> Prefixed(string prefix, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        lines[0] = prefix + lines[0];
        return lines;
    }

    private static string Lower(Facing facing) => facing.ToString().ToLowerInvariant();
}
