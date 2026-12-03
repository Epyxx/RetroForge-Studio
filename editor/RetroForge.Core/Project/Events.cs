// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace RetroForge.Core.Project;

/// <summary>
/// An event on a map: a position and pages. The engine runs the last
/// page whose conditions are met. Stored in the map JSON.
/// </summary>
public sealed class MapEvent
{
    public const int MaxPages = 8;

    /// <summary>Unique on its map (1, 2, ...); move routes and the editor refer to events by id.</summary>
    public int Id { get; set; } = 1;
    public string Name { get; set; } = "Event";
    public int X { get; set; }
    public int Y { get; set; }
    public List<EventPage> Pages { get; set; } = [new()];
}

public enum EventTrigger
{
    /// <summary>The player faces the event and presses A.</summary>
    Action,
    /// <summary>The player walks against or onto the event.</summary>
    Touch,
    /// <summary>Runs alone while the page is active; the player waits.</summary>
    Autorun,
    /// <summary>Runs alongside the game while the page is active.</summary>
    Parallel,
}

public enum EventPriority
{
    /// <summary>Drawn below the player, can be walked over.</summary>
    Below,
    /// <summary>Blocks like a character.</summary>
    Same,
    /// <summary>Drawn above the player, can be walked under.</summary>
    Above,
}

public enum EventMovement
{
    Fixed,
    Random,
    /// <summary>Repeats <see cref="EventPage.Route"/>.</summary>
    Route,
}

public sealed class EventPage
{
    public EventConditions Conditions { get; set; } = new();

    /// <summary>Charset image (48×128) relative to the project folder; null = invisible.</summary>
    public string? Charset { get; set; }
    public Facing Facing { get; set; } = Facing.Down;
    public EventTrigger Trigger { get; set; } = EventTrigger.Action;
    public EventPriority Priority { get; set; } = EventPriority.Same;
    public EventMovement Movement { get; set; } = EventMovement.Fixed;

    /// <summary>Steps repeated when <see cref="Movement"/> is Route.</summary>
    public List<MoveStep>? Route { get; set; }

    public List<EventCommand> Commands { get; set; } = [];
}

/// <summary>All set conditions must hold for the page to be active.</summary>
public sealed class EventConditions
{
    /// <summary>Switch id that must be on.</summary>
    public int? Switch { get; set; }
    public int? Switch2 { get; set; }
    /// <summary>Variable id that must be at least <see cref="VariableAtLeast"/>.</summary>
    public int? Variable { get; set; }
    public int VariableAtLeast { get; set; }
    /// <summary>Self switch "A"-"D" that must be on.</summary>
    public string? SelfSwitch { get; set; }
}

public enum MoveStep
{
    Up,
    Down,
    Left,
    Right,
    TurnUp,
    TurnDown,
    TurnLeft,
    TurnRight,
    FacePlayer,
    /// <summary>Stand still for 8 frames.</summary>
    Wait,
}

// --- commands ---------------------------------------------------------------------------

/// <summary>One entry of an event page's command list. The JSON property "op" selects the type.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(ShowText), "text")]
[JsonDerivedType(typeof(ShowChoices), "choices")]
[JsonDerivedType(typeof(IfCommand), "if")]
[JsonDerivedType(typeof(LoopCommand), "loop")]
[JsonDerivedType(typeof(BreakLoop), "break")]
[JsonDerivedType(typeof(ExitEvent), "exit")]
[JsonDerivedType(typeof(WaitCommand), "wait")]
[JsonDerivedType(typeof(SetSwitch), "switch")]
[JsonDerivedType(typeof(SetVariable), "variable")]
[JsonDerivedType(typeof(SetSelfSwitch), "selfSwitch")]
[JsonDerivedType(typeof(Teleport), "teleport")]
[JsonDerivedType(typeof(MoveRoute), "move")]
[JsonDerivedType(typeof(WaitForMoves), "waitMoves")]
[JsonDerivedType(typeof(SetEventPosition), "eventPosition")]
[JsonDerivedType(typeof(EraseEvent), "erase")]
[JsonDerivedType(typeof(FadeScreen), "fade")]
[JsonDerivedType(typeof(PlayMusic), "music")]
[JsonDerivedType(typeof(FadeOutMusic), "fadeMusic")]
[JsonDerivedType(typeof(PlaySound), "sound")]
[JsonDerivedType(typeof(Comment), "comment")]
public abstract class EventCommand;

/// <summary>Show a message; the editor wraps lines and adds pages.</summary>
public sealed class ShowText : EventCommand
{
    public string Text { get; set; } = string.Empty;
}

/// <summary>Let the player pick one of 2-4 options; each runs its own commands.</summary>
public sealed class ShowChoices : EventCommand
{
    public const int MaxOptions = 4;
    public List<ChoiceOption> Options { get; set; } = [];
    /// <summary>Option chosen with B, or -1 if B does nothing.</summary>
    public int Cancel { get; set; } = -1;
}

public sealed class ChoiceOption
{
    public string Text { get; set; } = string.Empty;
    public List<EventCommand> Commands { get; set; } = [];
}

public sealed class IfCommand : EventCommand
{
    public EventCondition Condition { get; set; } = new SwitchCondition();
    public List<EventCommand> Then { get; set; } = [];
    /// <summary>Null: no else branch.</summary>
    public List<EventCommand>? Else { get; set; }
}

/// <summary>Repeats its body until a <see cref="BreakLoop"/>.</summary>
public sealed class LoopCommand : EventCommand
{
    public List<EventCommand> Body { get; set; } = [];
}

public sealed class BreakLoop : EventCommand;

/// <summary>Ends the event's commands.</summary>
public sealed class ExitEvent : EventCommand;

public sealed class WaitCommand : EventCommand
{
    public int Frames { get; set; } = 60;
}

public enum SwitchValue
{
    On,
    Off,
    Toggle,
}

public sealed class SetSwitch : EventCommand
{
    public int Id { get; set; } = 1;
    public SwitchValue Value { get; set; } = SwitchValue.On;
}

public enum VariableOperation
{
    Set,
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
}

public sealed class SetVariable : EventCommand
{
    public int Id { get; set; } = 1;
    public VariableOperation Operation { get; set; } = VariableOperation.Set;
    public Operand Operand { get; set; } = new();
}

public enum OperandKind
{
    Constant,
    Variable,
    /// <summary>Random number from <see cref="Operand.Value"/> to <see cref="Operand.Max"/>.</summary>
    Random,
    PlayerX,
    PlayerY,
    PlayerFacing,
    MapIndex,
}

/// <summary>A value: a constant, a variable (Value = id), a random number or a game value.</summary>
public sealed class Operand
{
    public OperandKind Kind { get; set; } = OperandKind.Constant;
    public int Value { get; set; }
    public int Max { get; set; }
}

public sealed class SetSelfSwitch : EventCommand
{
    public string Name { get; set; } = "A";
    public bool On { get; set; } = true;
}

public sealed class Teleport : EventCommand
{
    /// <summary>Map key, e.g. "map002".</summary>
    public string Map { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }
    /// <summary>Null: keep the player's facing.</summary>
    public Facing? Facing { get; set; }
}

/// <summary>Targets of move routes and position changes.</summary>
public static class EventTarget
{
    public const int This = 0;
    public const int Player = -1;
}

public sealed class MoveRoute : EventCommand
{
    /// <summary><see cref="EventTarget.This"/>, <see cref="EventTarget.Player"/> or an event id.</summary>
    public int Target { get; set; } = EventTarget.This;
    public List<MoveStep> Steps { get; set; } = [];
    public bool Repeat { get; set; }
    /// <summary>Skip a blocked step instead of waiting.</summary>
    public bool Skippable { get; set; }
    /// <summary>The event waits until the route is done.</summary>
    public bool Wait { get; set; } = true;
}

public sealed class WaitForMoves : EventCommand;

public sealed class SetEventPosition : EventCommand
{
    /// <summary><see cref="EventTarget.This"/> or an event id.</summary>
    public int Target { get; set; } = EventTarget.This;
    public int X { get; set; }
    public int Y { get; set; }
}

/// <summary>Removes this event until the map is loaded again.</summary>
public sealed class EraseEvent : EventCommand;

public sealed class FadeScreen : EventCommand
{
    /// <summary>True: fade to black; false: fade back in.</summary>
    public bool Out { get; set; } = true;
    public int Frames { get; set; } = 16;
}

/// <summary>Plays a song from its start (unless it already plays); no song stops the music.</summary>
public sealed class PlayMusic : EventCommand
{
    /// <summary>Song key (data/songs/&lt;key&gt;.mml), or null to stop the music.</summary>
    public string? Song { get; set; }
}

/// <summary>Fades the music out; it stops at the end.</summary>
public sealed class FadeOutMusic : EventCommand
{
    public const double MinSeconds = 0.1;
    public const double MaxSeconds = 30;

    public double Seconds { get; set; } = 2;
}

/// <summary>Plays a sound effect on one of the two effect voices.</summary>
public sealed class PlaySound : EventCommand
{
    /// <summary>Sound effect key (data/sfx/&lt;key&gt;.mml).</summary>
    public string Sound { get; set; } = string.Empty;
}

/// <summary>A note in the command list; not compiled.</summary>
public sealed class Comment : EventCommand
{
    public string Text { get; set; } = string.Empty;
}

// --- conditions ----------------------------------------------------------------------------

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SwitchCondition), "switch")]
[JsonDerivedType(typeof(VariableCondition), "variable")]
[JsonDerivedType(typeof(SelfSwitchCondition), "selfSwitch")]
[JsonDerivedType(typeof(FacingCondition), "facing")]
public abstract class EventCondition;

public sealed class SwitchCondition : EventCondition
{
    public int Id { get; set; } = 1;
    public bool On { get; set; } = true;
}

public enum Comparison
{
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
}

public sealed class VariableCondition : EventCondition
{
    public int Id { get; set; } = 1;
    public Comparison Compare { get; set; } = Comparison.Equal;
    public Operand Operand { get; set; } = new();
}

public sealed class SelfSwitchCondition : EventCondition
{
    public string Name { get; set; } = "A";
    public bool On { get; set; } = true;
}

public sealed class FacingCondition : EventCondition
{
    public Facing Facing { get; set; } = Facing.Down;
}

// --- system data ------------------------------------------------------------------------------

/// <summary>Names of switches and variables (data/system.json); ids are positions + 1.</summary>
public sealed class SystemData
{
    public const int MaxSwitches = 512;
    public const int MaxVariables = 256;
    public static readonly string[] SelfSwitches = ["A", "B", "C", "D"];

    public List<string> Switches { get; set; } = [];
    public List<string> Variables { get; set; } = [];
}

/// <summary>JSON settings shared by all project data files.</summary>
public static class ProjectJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowOutOfOrderMetadataProperties = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true) },
    };

    /// <summary>Deep copy through JSON (events are plain data).</summary>
    public static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
}
