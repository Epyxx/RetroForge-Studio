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

    /// <summary>Speed of the page's own movement (random and route).</summary>
    public MoveSpeed Speed { get; set; } = MoveSpeed.Normal;

    /// <summary>
    /// How often random movement takes a step, 1 (rarely) to 8 (without a pause): the pause after
    /// a step is about 2^(9 - frequency) frames (3: about 64 frames).
    /// </summary>
    public int Frequency { get; set; } = DefaultFrequency;

    public const int MinFrequency = 1, MaxFrequency = 8, DefaultFrequency = 3;

    /// <summary>Steps repeated when <see cref="Movement"/> is Route.</summary>
    public List<MoveStep>? Route { get; set; }

    /// <summary>The charset is drawn half see-through over the map (ghosts, glows).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Translucent { get; set; }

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

/// <summary>
/// Movement speed in six steps like RPG Maker 2000: an eighth of the normal speed to four times
/// it. Normal is 2 pixels per frame (8 frames per cell); every speed ends a step on a cell.
/// </summary>
public enum MoveSpeed
{
    /// <summary>1/4 pixel per frame (64 frames per cell).</summary>
    Slowest = 1,
    /// <summary>1/2 pixel per frame (32 frames per cell).</summary>
    Slower = 2,
    /// <summary>1 pixel per frame (16 frames per cell).</summary>
    Slow = 3,
    /// <summary>2 pixels per frame (8 frames per cell).</summary>
    Normal = 4,
    /// <summary>4 pixels per frame (4 frames per cell).</summary>
    Fast = 5,
    /// <summary>8 pixels per frame (2 frames per cell).</summary>
    Fastest = 6,
}

/// <summary>Where a window opens on the screen.</summary>
public enum WindowPosition
{
    Bottom,
    Middle,
    Top,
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
[JsonDerivedType(typeof(ChangeGold), "gold")]
[JsonDerivedType(typeof(ChangeItems), "items")]
[JsonDerivedType(typeof(ChangeParty), "party")]
[JsonDerivedType(typeof(ChangeExp), "exp")]
[JsonDerivedType(typeof(ChangeLevel), "level")]
[JsonDerivedType(typeof(ChangeHp), "hp")]
[JsonDerivedType(typeof(ChangeMp), "mp")]
[JsonDerivedType(typeof(RecoverAll), "recover")]
[JsonDerivedType(typeof(ChangeEquipment), "equip")]
[JsonDerivedType(typeof(ChangeName), "name")]
[JsonDerivedType(typeof(ChangeState), "state")]
[JsonDerivedType(typeof(ChangeSkills), "skills")]
[JsonDerivedType(typeof(StartBattle), "battle")]
[JsonDerivedType(typeof(ChangeBattlerHp), "battlerHp")]
[JsonDerivedType(typeof(ChangeBattlerState), "battlerState")]
[JsonDerivedType(typeof(EndBattle), "endBattle")]
[JsonDerivedType(typeof(TintScreen), "tint")]
[JsonDerivedType(typeof(FlashScreen), "flash")]
[JsonDerivedType(typeof(ShakeScreen), "shake")]
[JsonDerivedType(typeof(SetMosaic), "mosaic")]
[JsonDerivedType(typeof(ScreenTransition), "transition")]
[JsonDerivedType(typeof(SetWeather), "weather")]
[JsonDerivedType(typeof(ShowHud), "hud")]
[JsonDerivedType(typeof(MenuAccess), "menuAccess")]
[JsonDerivedType(typeof(Shop), "shop")]
[JsonDerivedType(typeof(Inn), "inn")]
[JsonDerivedType(typeof(OpenSaveMenu), "saveMenu")]
[JsonDerivedType(typeof(SaveAccess), "saveAccess")]
[JsonDerivedType(typeof(GameOver), "gameOver")]
[JsonDerivedType(typeof(ReturnToTitle), "toTitle")]
[JsonDerivedType(typeof(ChangePlayerSpeed), "playerSpeed")]
[JsonDerivedType(typeof(Comment), "comment")]
public abstract class EventCommand;

/// <summary>Show a message; the editor wraps lines and adds pages.</summary>
public sealed class ShowText : EventCommand
{
    public string Text { get; set; } = string.Empty;
    public WindowPosition Position { get; set; } = WindowPosition.Bottom;

    /// <summary>A face beside the text (null: none); its lines are narrower.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageFace? Face { get; set; }
}

/// <summary>One face of a face set, left or right in the message window.</summary>
public sealed class MessageFace
{
    /// <summary>The face set: a PNG of 4 × 2 faces of 48 × 48 pixels, relative to the project folder.</summary>
    public string Set { get; set; } = string.Empty;

    /// <summary>0-7: row-major in the face set.</summary>
    public int Index { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Right { get; set; }

    public MessageFace Copy() => new() { Set = Set, Index = Index, Right = Right };
}

/// <summary>Face set geometry: PNGs of 4 × 2 faces of 48 × 48 pixels.</summary>
public static class FaceSet
{
    public const int Size = 48;
    public const int Columns = 4;
    public const int Rows = 2;
    public const int Count = Columns * Rows;
    public const int ImageWidth = Columns * Size;
    public const int ImageHeight = Rows * Size;
    /// <summary>The folder the editor offers face sets from.</summary>
    public const string Folder = "assets/faces";
}

/// <summary>Let the player pick one of 2-4 options; each runs its own commands.</summary>
public sealed class ShowChoices : EventCommand
{
    public const int MaxOptions = 4;
    public List<ChoiceOption> Options { get; set; } = [];
    /// <summary>Option chosen with B, or -1 if B does nothing.</summary>
    public int Cancel { get; set; } = -1;
    public WindowPosition Position { get; set; } = WindowPosition.Bottom;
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
    /// <summary>The party's gold (at most 32767 fits into a variable).</summary>
    Gold,
    /// <summary>How many of item <see cref="Operand.Value"/> the party carries.</summary>
    ItemCount,
    PartySize,
    /// <summary>Level of actor <see cref="Operand.Value"/>.</summary>
    ActorLevel,
    /// <summary>HP of actor <see cref="Operand.Value"/>.</summary>
    ActorHp,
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
    /// <summary>A shape that hides the screen before and shows it after the map change (null: the fade).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TeleportTransition? Transition { get; set; }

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
    /// <summary>Speed of the route's steps; null: the target's own speed.</summary>
    public MoveSpeed? Speed { get; set; }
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

// --- party and actors ---

public enum ChangeOperation
{
    Add,
    Remove,
}

/// <summary>Actor targets of the party commands.</summary>
public static class PartyTarget
{
    /// <summary>Every member of the party at the time the command runs.</summary>
    public const int WholeParty = 0;
}

/// <summary>Gives or takes gold (0-999,999).</summary>
public sealed class ChangeGold : EventCommand
{
    public ChangeOperation Operation { get; set; }

    /// <summary>A constant or a variable (negative values count as 0).</summary>
    public Operand Amount { get; set; } = new() { Value = 100 };
}

/// <summary>Gives or takes items (at most 99 of each are carried).</summary>
public sealed class ChangeItems : EventCommand
{
    /// <summary>Item id in the database.</summary>
    public int Item { get; set; } = 1;

    public ChangeOperation Operation { get; set; }

    public Operand Amount { get; set; } = new() { Value = 1 };
}

/// <summary>An actor joins the party (if it has room) or leaves it.</summary>
public sealed class ChangeParty : EventCommand
{
    public int Actor { get; set; } = 1;

    public ChangeOperation Operation { get; set; }
}

/// <summary>A change of an actor's (or the whole party's) EXP, level, HP or MP.</summary>
public abstract class ActorAmountCommand : EventCommand
{
    /// <summary>Actor id, or <see cref="PartyTarget.WholeParty"/>.</summary>
    public int Actor { get; set; } = PartyTarget.WholeParty;

    public ChangeOperation Operation { get; set; }

    public Operand Amount { get; set; } = new() { Value = 1 };
}

/// <summary>Changes EXP; the level follows (up to the maximum level).</summary>
public sealed class ChangeExp : ActorAmountCommand;

/// <summary>Changes the level; EXP is set to the total of the new level.</summary>
public sealed class ChangeLevel : ActorAmountCommand;

/// <summary>Restores or takes HP (an actor keeps at least 1 HP).</summary>
public sealed class ChangeHp : ActorAmountCommand;

/// <summary>Restores or takes MP.</summary>
public sealed class ChangeMp : ActorAmountCommand;

/// <summary>Restores all HP and MP and removes every state.</summary>
public sealed class RecoverAll : EventCommand
{
    /// <summary>Actor id, or <see cref="PartyTarget.WholeParty"/>.</summary>
    public int Actor { get; set; } = PartyTarget.WholeParty;
}

/// <summary>
/// Equips an item (or nothing) in one slot of an actor. The item comes out of the inventory if
/// it is there; the item taken off goes into the inventory. Items the actor cannot equip are
/// refused by the build.
/// </summary>
public sealed class ChangeEquipment : EventCommand
{
    public int Actor { get; set; } = 1;

    public EquipSlot Slot { get; set; }

    /// <summary>Item id, or 0 to take the slot's item off.</summary>
    public int Item { get; set; }
}

/// <summary>An actor (or every member) gets a state or loses it.</summary>
public sealed class ChangeState : EventCommand
{
    /// <summary>Actor id, or <see cref="PartyTarget.WholeParty"/>.</summary>
    public int Actor { get; set; } = PartyTarget.WholeParty;

    /// <summary>State id in the database.</summary>
    public int State { get; set; } = 1;

    /// <summary>Add: the state is given (if the actor does not have it); Remove: it is taken away.</summary>
    public ChangeOperation Operation { get; set; }
}

/// <summary>An actor learns a skill (at most 24 known skills) or forgets it.</summary>
public sealed class ChangeSkills : EventCommand
{
    public int Actor { get; set; } = 1;

    /// <summary>Skill id in the database.</summary>
    public int Skill { get; set; } = 1;

    /// <summary>Add: the actor learns it; Remove: it forgets it.</summary>
    public ChangeOperation Operation { get; set; }
}

/// <summary>
/// A battle against a troop (or one of the map's encounters). Without branches a defeat ends the
/// game; with branches the event goes on in the branch of the outcome.
/// </summary>
public sealed class StartBattle : EventCommand
{
    /// <summary>Troop id, or 0 for one of the map's encounter troops.</summary>
    public int Troop { get; set; } = 1;

    public bool CanEscape { get; set; } = true;

    /// <summary>Commands after a victory, an escape and a defeat (null: no branches).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<EventCommand>? Victory { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<EventCommand>? Escaped { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<EventCommand>? Defeated { get; set; }

    [JsonIgnore]
    public bool HasBranches => Victory is not null;
}

/// <summary>The side of a battler a troop event command changes.</summary>
public enum BattlerSide
{
    Party,
    Enemies,
}

/// <summary>A troop event: HP of a member (slot 1-4) or an enemy (troop slot 1-8), or all of a side (slot 0).</summary>
public sealed class ChangeBattlerHp : EventCommand
{
    public const int MaxAmount = 9999;

    public BattlerSide Side { get; set; } = BattlerSide.Enemies;

    public int Slot { get; set; }

    public ChangeOperation Operation { get; set; } = ChangeOperation.Remove;

    /// <summary>0-9999; taking HP can make a battler fall.</summary>
    public int Amount { get; set; } = 10;
}

/// <summary>A troop event: a battler (or all of a side, slot 0) gets or loses a state.</summary>
public sealed class ChangeBattlerState : EventCommand
{
    public BattlerSide Side { get; set; } = BattlerSide.Enemies;

    public int Slot { get; set; }

    public ChangeOperation Operation { get; set; }

    public int State { get; set; } = 1;
}

/// <summary>A troop event: the battle ends at once (like an escape, without rewards).</summary>
public sealed class EndBattle : EventCommand;

/// <summary>
/// Tints the map screen: every color of the map's palettes (tiles and characters, not the windows)
/// changes by red, green and blue (−31..31 each, the color's 0-31 range clamped), over 0-255
/// frames (0 = at once). The map's own tint is set when a map is entered.
/// </summary>
public sealed class TintScreen : EventCommand
{
    public const int MaxFrames = 255;

    public int Red { get; set; }

    public int Green { get; set; }

    public int Blue { get; set; }

    public int Frames { get; set; } = 30;

    /// <summary>The event waits until the tint is reached.</summary>
    public bool Wait { get; set; }
}

/// <summary>A flash of a color (0-31 each, added to the map's colors) that fades over 1-255 frames.</summary>
public sealed class FlashScreen : EventCommand
{
    public const int MaxFrames = 255;

    public int Red { get; set; } = 31;

    public int Green { get; set; } = 31;

    public int Blue { get; set; } = 31;

    public int Frames { get; set; } = 20;

    public bool Wait { get; set; }
}

/// <summary>
/// Shakes the map screen sideways: the picture moves by <see cref="Speed"/> pixels a frame
/// (1-9) up to twice <see cref="Strength"/> pixels (1-9) to each side, for 1-9999 frames.
/// </summary>
public sealed class ShakeScreen : EventCommand
{
    public const int MaxLevel = 9, MaxFrames = 9999;

    public int Strength { get; set; } = 4;

    public int Speed { get; set; } = 4;

    public int Frames { get; set; } = 30;

    public bool Wait { get; set; }
}

/// <summary>The shape a transition hides or shows the screen with.</summary>
public enum TransitionShape
{
    /// <summary>A circle that closes on (or opens from) its center.</summary>
    Iris,
    /// <summary>The edge moves from the right to the left.</summary>
    WipeLeft,
    /// <summary>The edge moves from the left to the right.</summary>
    WipeRight,
    /// <summary>The edge moves from the bottom up.</summary>
    WipeUp,
    /// <summary>The edge moves from the top down.</summary>
    WipeDown,
    /// <summary>Horizontal stripes of 16 lines close (or open) together.</summary>
    Blinds,
}

/// <summary>
/// Hides the screen (black) or shows it again with a shape over 1-255 frames; the event waits.
/// The iris closes on the player or on the middle of the screen. A hidden screen stays hidden
/// (also after menus and map changes) until it is shown again.
/// </summary>
public sealed class ScreenTransition : EventCommand
{
    public const int MaxFrames = 255;

    public TransitionShape Shape { get; set; }

    /// <summary>True: the picture appears; false: it disappears.</summary>
    public bool Show { get; set; }

    public int Frames { get; set; } = 30;

    /// <summary>The iris on the middle of the screen instead of the player.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OnScreenCenter { get; set; }
}

/// <summary>How a teleport changes the picture: a fade, or a shape that hides and shows it.</summary>
public sealed class TeleportTransition
{
    public TransitionShape Shape { get; set; }

    public int Frames { get; set; } = 20;
}

/// <summary>The map's layers as blocks of 1-16 pixels (size 0-15, 0 = sharp), reached over 0-255 frames.</summary>
public sealed class SetMosaic : EventCommand
{
    public const int MaxSize = 15, MaxFrames = 255;

    public int Size { get; set; } = 8;

    public int Frames { get; set; } = 20;

    public bool Wait { get; set; }
}

/// <summary>Weather until the next map change (that map's own weather then): particles over the map.</summary>
public sealed class SetWeather : EventCommand
{
    public WeatherKind Kind { get; set; } = WeatherKind.Rain;

    /// <summary>1-3: two, four or six particles per scanline.</summary>
    public int Strength { get; set; } = 2;
}

/// <summary>Shows or hides the HUD (Game tab); a save keeps whether it is shown.</summary>
public sealed class ShowHud : EventCommand
{
    public bool Visible { get; set; } = true;
}

/// <summary>Gives an actor another name.</summary>
public sealed class ChangeName : EventCommand
{
    public int Actor { get; set; } = 1;

    public string Name { get; set; } = string.Empty;
}

/// <summary>Allows or forbids opening the main menu with X (allowed at the start of a game).</summary>
public sealed class MenuAccess : EventCommand
{
    public bool Allowed { get; set; } = true;
}

/// <summary>What a shop does.</summary>
public enum ShopKind
{
    BuyAndSell,
    BuyOnly,
    SellOnly,
}

/// <summary>
/// Opens a shop screen: the goods can be bought (as many as gold and room allow), everything
/// carried that has a price can be sold for half of it.
/// </summary>
public sealed class Shop : EventCommand
{
    public const int MaxGoods = 32;

    public ShopKind Kind { get; set; } = ShopKind.BuyAndSell;

    /// <summary>Item ids in the order the shop lists them.</summary>
    public List<int> Goods { get; set; } = [];
}

/// <summary>
/// An inn: the inn's message with the price, the choice to stay; staying costs the price and
/// fully recovers the party behind a fade. With branches, commands can follow staying or not.
/// </summary>
public sealed class Inn : EventCommand
{
    public int Price { get; set; } = 10;

    /// <summary>Commands after staying; null: no branches.</summary>
    public List<EventCommand>? Stayed { get; set; }

    /// <summary>Commands after not staying (no or not enough gold); null: no branches.</summary>
    public List<EventCommand>? NotStayed { get; set; }
}

/// <summary>Opens the save screen (a save point); the event goes on when the player leaves it.</summary>
public sealed class OpenSaveMenu : EventCommand;

/// <summary>Allows or forbids saving from the main menu (allowed at the start of a game).</summary>
public sealed class SaveAccess : EventCommand
{
    public bool Allowed { get; set; } = true;
}

/// <summary>The game over screen, then the title screen.</summary>
public sealed class GameOver : EventCommand;

/// <summary>Back to the title screen (the game restarts; what was not saved is lost).</summary>
public sealed class ReturnToTitle : EventCommand;

/// <summary>The player's own speed from now on (saved with the game).</summary>
public sealed class ChangePlayerSpeed : EventCommand
{
    public MoveSpeed Speed { get; set; } = MoveSpeed.Normal;
}

/// <summary>The command lists inside commands (branches, loop bodies, options).</summary>
public static class CommandBlocks
{
    /// <summary>The commands and, depth first, all commands nested in them.</summary>
    public static IEnumerable<EventCommand> Flatten(IEnumerable<EventCommand> commands) =>
        commands.SelectMany(c => new[] { c }.Concat(Flatten(Of(c).SelectMany(b => b))));

    public static IEnumerable<List<EventCommand>> Of(EventCommand command) => command switch
    {
        IfCommand branch => branch.Else is { } otherwise ? [branch.Then, otherwise] : [branch.Then],
        LoopCommand loop => [loop.Body],
        ShowChoices choices => choices.Options.Select(o => o.Commands),
        Inn { Stayed: { } stayed, NotStayed: { } notStayed } => [stayed, notStayed],
        StartBattle { Victory: { } victory, Escaped: { } escaped, Defeated: { } defeated } => [victory, escaped, defeated],
        _ => [],
    };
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
[JsonDerivedType(typeof(GoldCondition), "gold")]
[JsonDerivedType(typeof(ItemCondition), "item")]
[JsonDerivedType(typeof(ActorCondition), "actor")]
[JsonDerivedType(typeof(StateCondition), "state")]
[JsonDerivedType(typeof(SkillCondition), "skill")]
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

/// <summary>The party has at least (or at most) an amount of gold.</summary>
public sealed class GoldCondition : EventCondition
{
    public bool AtLeast { get; set; } = true;

    public int Amount { get; set; }
}

/// <summary>The party carries (or does not carry) an item; equipped items do not count.</summary>
public sealed class ItemCondition : EventCondition
{
    public int Item { get; set; } = 1;

    public bool Held { get; set; } = true;
}

/// <summary>An actor is (or is not) in the party.</summary>
public sealed class ActorCondition : EventCondition
{
    public int Actor { get; set; } = 1;

    public bool InParty { get; set; } = true;
}

/// <summary>An actor has (or does not have) a state.</summary>
public sealed class StateCondition : EventCondition
{
    public int Actor { get; set; } = 1;

    public int State { get; set; } = 1;

    public bool Has { get; set; } = true;
}

/// <summary>An actor knows (or does not know) a skill.</summary>
public sealed class SkillCondition : EventCondition
{
    public int Actor { get; set; } = 1;

    public int Skill { get; set; } = 1;

    public bool Knows { get; set; } = true;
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
