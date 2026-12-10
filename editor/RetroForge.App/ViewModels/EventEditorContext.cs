// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using RetroForge.App.Rendering;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.App.ViewModels;

/// <summary>An entry of a combo box: a value and its label.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>The labels of speeds, frequencies and window positions in the editor.</summary>
public static class SettingChoices
{
    public static IReadOnlyList<Choice<MoveSpeed>> Speeds { get; } =
    [
        new(MoveSpeed.Slowest, "1: Slowest (1/4 pixel per frame)"),
        new(MoveSpeed.Slower, "2: Slower (1/2 pixel per frame)"),
        new(MoveSpeed.Slow, "3: Slow (1 pixel per frame)"),
        new(MoveSpeed.Normal, "4: Normal (2 pixels per frame)"),
        new(MoveSpeed.Fast, "5: Fast (4 pixels per frame)"),
        new(MoveSpeed.Fastest, "6: Fastest (8 pixels per frame)"),
    ];

    /// <summary>Speeds for a move route: its target's own speed or one of the six.</summary>
    public static IReadOnlyList<Choice<MoveSpeed?>> RouteSpeeds { get; } =
        [new(null, "The target's own speed"), .. Speeds.Select(s => new Choice<MoveSpeed?>(s.Value, s.Label))];

    public static IReadOnlyList<Choice<int>> Frequencies { get; } =
    [
        new(1, "1: Rarely (a step about every 256 frames)"),
        new(2, "2: A step about every 128 frames"),
        new(3, "3: A step about every 64 frames"),
        new(4, "4: A step about every 32 frames"),
        new(5, "5: A step about every 16 frames"),
        new(6, "6: A step about every 8 frames"),
        new(7, "7: A step about every 4 frames"),
        new(8, "8: Always (no pause)"),
    ];

    public static IReadOnlyList<Choice<WindowPosition>> Positions { get; } =
    [
        new(WindowPosition.Bottom, "Bottom"),
        new(WindowPosition.Middle, "Middle"),
        new(WindowPosition.Top, "Top"),
    ];

}

/// <summary>
/// What the event dialog and the command dialogs need to know about the project: names,
/// maps, events of the current map, charsets and the message font.
/// </summary>
public sealed class EventEditorContext(ProjectFolder folder, string mapKey, GameMap map, CharsetCache charsets, Action<string> log)
{
    private TextPreview? _text;
    private bool _textLoaded;

    public ProjectFolder Folder => folder;
    public string MapKey => mapKey;
    public GameMap Map => map;
    public CharsetCache Charsets => charsets;
    public Action<string> Log => log;
    public SystemData System => folder.System;

    /// <summary>Id of the event being edited (excluded from the target lists).</summary>
    public int CurrentEventId { get; set; }

    /// <summary>The troop whose battle events are edited (only their commands are offered), or null for a map's events.</summary>
    public Troop? Troop { get; init; }

    /// <summary>A troop's battlers: the whole party, members 1-4, all enemies, each of the troop's enemies.</summary>
    public List<Choice<BattlerRef>> Battlers(BattlerRef include)
    {
        var choices = new List<Choice<BattlerRef>> { new(new(BattlerSide.Party, 0), "The whole party") };
        choices.AddRange(Enumerable.Range(1, DatabaseData.MaxPartySize).Select(slot =>
            new Choice<BattlerRef>(new(BattlerSide.Party, slot), $"Member {slot} (in party order)")));
        choices.Add(new(new(BattlerSide.Enemies, 0), "All enemies"));
        var members = Troop?.Members ?? [];
        for (var i = 0; i < members.Count; i++)
        {
            var name = folder.Database.Enemy(members[i].Enemy)?.Name ?? "?";
            if (members.Count(m => m.Enemy == members[i].Enemy) > 1)
            {
                name += " " + (char)('A' + members.Take(i).Count(m => m.Enemy == members[i].Enemy));
            }
            choices.Add(new(new(BattlerSide.Enemies, i + 1), $"Enemy {i + 1}: {name}"));
        }
        if (!choices.Any(c => c.Value == include))
        {
            choices.Add(new(include, CommandDescriber.Battler(include.Side, include.Slot) + " (missing)"));
        }
        return choices;
    }

    /// <summary>"One of the map's encounter troops" and the database's troops.</summary>
    public List<Choice<int>> Troops(int include)
    {
        var db = folder.Database;
        var choices = new List<Choice<int>> { new(0, "One of the map's encounter troops (map properties)") };
        choices.AddRange(db.Troops.Select((t, i) => new Choice<int>(i + 1, $"{i + 1:D3}: {t.Name}")));
        if (include > db.Troops.Count)
        {
            choices.Add(new(include, $"{include:D3}: (missing)"));
        }
        return choices;
    }

    public CommandDescriber Describer => new(folder.System, folder.Maps, map.Events, folder.Database);

    /// <summary>Message font and window colors for previews, or null if they cannot be loaded.</summary>
    public TextPreview? Text
    {
        get
        {
            if (!_textLoaded)
            {
                _textLoaded = true;
                _text = TextPreview.Load(folder, log);
            }
            return _text;
        }
    }

    public List<Choice<int>> Switches(int include) =>
        Names(folder.System.Switches, SystemData.MaxSwitches, include);

    public List<Choice<int>> Variables(int include) =>
        Names(folder.System.Variables, SystemData.MaxVariables, include);

    /// <summary>The database's items ("003: Potion"), plus <paramref name="include"/> if it is missing.</summary>
    public List<Choice<int>> Items(int include)
    {
        var describer = Describer;
        var ids = Enumerable.Range(1, folder.Database.Items.Count).ToList();
        if (include != 0 && !ids.Contains(include) && ids.Count > 0)
        {
            ids.Add(include);
        }
        return [.. ids.Select(id => new Choice<int>(id, describer.Item(id)))];
    }

    public List<Choice<int>> States(int include)
    {
        var describer = Describer;
        var ids = Enumerable.Range(1, folder.Database.States.Count).ToList();
        if (include > 0 && !ids.Contains(include) && ids.Count > 0)
        {
            ids.Add(include);
        }
        return [.. ids.Select(id => new Choice<int>(id, describer.State(id)))];
    }

    public List<Choice<int>> Skills(int include)
    {
        var describer = Describer;
        var ids = Enumerable.Range(1, folder.Database.Skills.Count).ToList();
        if (include > 0 && !ids.Contains(include) && ids.Count > 0)
        {
            ids.Add(include);
        }
        return [.. ids.Select(id => new Choice<int>(id, describer.Skill(id)))];
    }

    /// <summary>The database's actors, optionally "The whole party" first.</summary>
    public List<Choice<int>> Actors(int include, bool wholeParty)
    {
        var describer = Describer;
        var ids = Enumerable.Range(1, folder.Database.Actors.Count).ToList();
        if (include > 0 && !ids.Contains(include) && ids.Count > 0)
        {
            ids.Add(include);
        }
        List<Choice<int>> choices = [.. ids.Select(id => new Choice<int>(id, describer.Actor(id)))];
        if (wholeParty)
        {
            choices.Insert(0, new Choice<int>(PartyTarget.WholeParty, "The whole party"));
        }
        return choices;
    }

    /// <summary>"This event", optionally "Player", and the other events of the map.</summary>
    public List<Choice<int>> Targets(bool allowPlayer)
    {
        var describer = Describer;
        var targets = new List<Choice<int>> { new(EventTarget.This, "This event") };
        if (allowPlayer)
        {
            targets.Add(new Choice<int>(EventTarget.Player, "Player"));
        }
        targets.AddRange(map.Events
            .Where(e => e.Id != CurrentEventId)
            .OrderBy(e => e.Id)
            .Select(e => new Choice<int>(e.Id, describer.Target(e.Id))));
        return targets;
    }

    public List<Choice<string>> Maps() =>
        [.. folder.Maps.Select(m => new Choice<string>(m.Key, $"{m.Key} · {m.Value.Name} ({m.Value.Width}×{m.Value.Height})"))];

    /// <summary>"(none)" and all 48×128 images under assets/.</summary>
    public List<Choice<string?>> CharsetChoices(string? include)
    {
        var paths = folder.FindImages(CharsetConverter.ImageWidth, CharsetConverter.ImageHeight);
        if (include is not null && !paths.Contains(include))
        {
            paths.Add(include);
        }
        return [new Choice<string?>(null, "(none – invisible)"), .. paths.Select(p => new Choice<string?>(p, p))];
    }

    private static List<Choice<int>> Names(List<string> names, int max, int include) =>
        [.. Enumerable.Range(1, NameLists.ShownCount(names, max, include)).Select(id => new Choice<int>(id, NameLists.Label(names, id)))];
}

/// <summary>Renders messages exactly like the engine (VwfRenderer) in the window colors.</summary>
public sealed class TextPreview
{
    private const int Margin = 4;

    private readonly ProjectFolder _folder;
    private readonly CompiledFont _font;
    private readonly uint[] _colors;
    private readonly ushort _background;
    private readonly Dictionary<string, RgbaImage?> _faceSets = new(StringComparer.Ordinal);

    private TextPreview(ProjectFolder folder, CompiledFont font, WindowSkin window)
    {
        _folder = folder;
        _font = font;
        _colors = [.. window.Palette.Select(c => SnesColor.ToArgb(c) | 0xFF000000u)];
        _background = window.Palette[3];
    }

    public static int PageWidth => TextLayout.Columns * 8 + 2 * Margin;
    public static int PageHeight => TextLayout.TileRows * 8 + 2 * Margin;

    public static TextPreview? Load(ProjectFolder folder, Action<string> log)
    {
        var errors = new List<string>();
        try
        {
            var font = CompiledFont.Convert(Png.Load(folder.Resolve(folder.Project.Text.Font)), errors);
            var window = WindowSkin.Convert(Png.Load(folder.Resolve(folder.Project.Text.Window)), errors);
            if (font is not null && window is not null)
            {
                return new TextPreview(folder, font, window);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            errors.Add(ex.Message);
        }
        foreach (var error in errors)
        {
            log($"warning: message preview: {error}");
        }
        return null;
    }

    /// <summary>Encoded message, or null with the problems in <paramref name="errors"/>.</summary>
    public byte[]? Encode(string text, List<string> errors, bool face = false) =>
        TextEncoder.Encode(text, _font, "Message", errors, MessageCodes.For(_folder, _font),
            face ? TextLayout.FaceLineWidth : TextLayout.LineWidth);

    /// <summary>
    /// A face as the game shows it (on the window's background, 48 × 48 ARGB), or null with the
    /// problem in <paramref name="errors"/>.
    /// </summary>
    public uint[]? Face(string set, int index, List<string> errors)
    {
        if (!_faceSets.TryGetValue(set, out var image))
        {
            try
            {
                image = Png.Load(_folder.Resolve(set));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                errors.Add($"{set}: {ex.Message}");
            }
            _faceSets[set] = image;
        }
        if (image is null || FaceConverter.Pixels(image, index, _background, set, errors) is not var (pixels, palette))
        {
            return null;
        }
        return [.. pixels.Select(p => SnesColor.ToArgb(palette[p]) | 0xFF000000u)];
    }

    /// <summary>The 8 faces of a face set as small bitmaps (null where a face cannot be shown).</summary>
    public List<WriteableBitmap?> FaceThumbnails(string set)
    {
        var errors = new List<string>();
        return [.. Enumerable.Range(0, FaceSet.Count).Select(i => Face(set, i, errors) is { } argb ? Bitmap(argb, FaceSet.Size, FaceSet.Size) : null)];
    }

    /// <summary>Whether the font has a glyph for a character.</summary>
    public bool Has(char c) => c <= 0xFF && _font.Has((byte)c);

    /// <summary>
    /// The message with its values as at the start of a new game: variables 0, actor names
    /// from the database, the start gold.
    /// </summary>
    public byte[] WithStartValues(byte[] message)
    {
        var db = _folder.Database;
        string Name(int id) => (id == 0 ? db.StartParty.FirstOrDefault() : id) is var actor && db.Actor(actor) is { } a ? a.Name : string.Empty;
        return MessageCodes.Expand(message, _ => "0", Name, () => db.StartGold.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Width in pixels of one line of text (for choices).</summary>
    public int Width(string text) => text.Sum(c => c <= 0xFF ? _font.Advances[(byte)c] : 0);

    /// <summary>One bitmap per page of the window's text area, with the face (48 × 48 ARGB) beside the text.</summary>
    public List<WriteableBitmap> Render(byte[] message, uint[]? face = null, bool right = false)
    {
        var bitmaps = new List<WriteableBitmap>();
        var penStart = face is not null && !right ? TextLayout.FacePenStart : TextLayout.PenStart;
        foreach (var page in VwfRenderer.RenderPages(WithStartValues(message), _font, penStart))
        {
            var pixels = new int[PageWidth * PageHeight];
            Array.Fill(pixels, unchecked((int)_colors[3]));
            for (var y = 0; y < TextLayout.TileRows * 8; y++)
            {
                for (var x = 0; x < TextLayout.Columns * 8; x++)
                {
                    var offset = ((y >> 3) * TextLayout.Columns + (x >> 3)) * TextLayout.TileBytes + (y & 7) * 2;
                    var bit = 7 - (x & 7);
                    var color = ((page[offset] >> bit) & 1) | (((page[offset + 1] >> bit) & 1) << 1);
                    pixels[(y + Margin) * PageWidth + x + Margin] = unchecked((int)_colors[color]);
                }
            }
            if (face is not null)
            {
                var (left, top) = (TextLayout.FaceColumn(right) * 8 + Margin, TextLayout.FaceRow * 8 + Margin);
                for (var y = 0; y < FaceSet.Size; y++)
                {
                    for (var x = 0; x < FaceSet.Size; x++)
                    {
                        pixels[(top + y) * PageWidth + left + x] = unchecked((int)face[y * FaceSet.Size + x]);
                    }
                }
            }
            bitmaps.Add(Bitmap([.. pixels.Select(p => unchecked((uint)p))], PageWidth, PageHeight));
        }
        return bitmaps;
    }

    private static WriteableBitmap Bitmap(uint[] argb, int width, int height)
    {
        var pixels = argb.Select(p => unchecked((int)p)).ToArray();
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var frame = bitmap.Lock())
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(pixels, y * width, frame.Address + y * frame.RowBytes, width);
            }
        }
        return bitmap;
    }

    /// <summary>The project's face sets: PNGs in assets/faces, relative to the project folder.</summary>
    public IEnumerable<string> FaceSets()
    {
        var directory = _folder.Resolve(FaceSet.Folder);
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.png", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(_folder.Root, f).Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal)
            : [];
    }
}

public enum CommandKind
{
    Text,
    Choices,
    If,
    Loop,
    Break,
    Exit,
    Wait,
    Comment,
    Switch,
    Variable,
    SelfSwitch,
    Teleport,
    Move,
    WaitMoves,
    EventPosition,
    Erase,
    Fade,
    PlayMusic,
    FadeMusic,
    PlaySound,
    Gold,
    Items,
    Party,
    Exp,
    Level,
    Hp,
    Mp,
    Recover,
    Equip,
    Name,
    MenuAccess,
    Shop,
    Inn,
    SaveMenu,
    SaveAccess,
    GameOver,
    ToTitle,
    PlayerSpeed,
    State,
    Skills,
    Battle,
    BattlerHp,
    BattlerState,
    EndBattle,
    Tint,
    Flash,
    Shake,
    Mosaic,
    Transition,
    Weather,
    Hud,
}

/// <summary>A battler of a troop event command: a side and its slot (0 = all of the side).</summary>
public sealed record BattlerRef(BattlerSide Side, int Slot);

public sealed record CommandEntry(CommandKind Kind, string Label, string Description);

public sealed record CommandGroup(string Title, IReadOnlyList<CommandEntry> Entries);

/// <summary>The commands offered by the command picker and their defaults.</summary>
public static partial class CommandCatalog
{
    public static IReadOnlyList<CommandGroup> Groups { get; } =
    [
        new("Messages",
        [
            new(CommandKind.Text, "Show text", "A message in the text window"),
            new(CommandKind.Choices, "Show choices", "2-4 options, each with its own commands"),
        ]),
        new("Flow",
        [
            new(CommandKind.If, "Conditional branch", "Run commands only if a condition holds"),
            new(CommandKind.Loop, "Loop", "Repeat commands until \"Break loop\""),
            new(CommandKind.Break, "Break loop", "Leave the innermost loop"),
            new(CommandKind.Exit, "Exit event", "Stop this event's commands"),
            new(CommandKind.GameOver, "Game over", "The game over screen, then the title"),
            new(CommandKind.ToTitle, "Return to title", "Back to the title screen"),
            new(CommandKind.Wait, "Wait", "Pause for some frames"),
            new(CommandKind.Comment, "Comment", "A note for you; not part of the game"),
        ]),
        new("Game state",
        [
            new(CommandKind.Switch, "Control switch", "Turn a switch on, off or toggle it"),
            new(CommandKind.Variable, "Control variable", "Set or calculate a variable"),
            new(CommandKind.SelfSwitch, "Control self switch", "Switch A-D of this event"),
            new(CommandKind.MenuAccess, "Menu access", "Allow or forbid opening the main menu"),
            new(CommandKind.SaveMenu, "Open save screen", "Let the player save (a save point)"),
            new(CommandKind.SaveAccess, "Save access", "Allow or forbid saving from the main menu"),
            new(CommandKind.Hud, "Show / hide HUD", "Show or hide the HUD (gold, HP, MP) on the map"),
        ]),
        new("Map and characters",
        [
            new(CommandKind.Teleport, "Teleport", "Move the player to a map position"),
            new(CommandKind.Move, "Move route", "Let the player or an event walk"),
            new(CommandKind.PlayerSpeed, "Change player speed", "How fast the player walks from now on"),
            new(CommandKind.WaitMoves, "Wait for all moves", "Until every move route is done"),
            new(CommandKind.EventPosition, "Set event position", "Place an event on another cell"),
            new(CommandKind.Erase, "Erase event", "Remove this event until the map is loaded again"),
            new(CommandKind.Fade, "Fade screen", "Fade to black or back in"),
        ]),
        new("Screen effects",
        [
            new(CommandKind.Tint, "Tint screen", "Change the map's colors: red, green, blue"),
            new(CommandKind.Flash, "Flash screen", "A flash of a color that fades"),
            new(CommandKind.Shake, "Shake screen", "The picture shakes sideways"),
            new(CommandKind.Mosaic, "Mosaic", "The map as blocks of pixels"),
            new(CommandKind.Transition, "Hide / show screen", "The screen goes black or comes back with a shape (iris, wipe, blinds)"),
            new(CommandKind.Weather, "Set weather", "Rain, snow or falling leaves until the next map change"),
        ]),
        new("Sound",
        [
            new(CommandKind.PlayMusic, "Play music", "Start a song, or stop the music"),
            new(CommandKind.FadeMusic, "Fade out music", "Let the music fade away"),
            new(CommandKind.PlaySound, "Play sound effect", "A short sound on one of the two effect voices"),
        ]),
        new("Party",
        [
            new(CommandKind.Party, "Change party", "An actor joins or leaves the party"),
            new(CommandKind.Gold, "Change gold", "Give or take gold"),
            new(CommandKind.Items, "Change items", "Give or take items"),
            new(CommandKind.Equip, "Change equipment", "Equip an item or take one off"),
            new(CommandKind.Name, "Change name", "Give an actor another name"),
            new(CommandKind.Shop, "Shop", "Buy and sell items"),
            new(CommandKind.Inn, "Inn", "Pay to rest and recover the party"),
        ]),
        new("Actors",
        [
            new(CommandKind.Exp, "Change EXP", "The level follows"),
            new(CommandKind.Level, "Change level", "EXP follow the level"),
            new(CommandKind.Hp, "Change HP", "Restore or take HP"),
            new(CommandKind.Mp, "Change MP", "Restore or take MP"),
            new(CommandKind.Recover, "Full recovery", "All HP and MP back, no states"),
            new(CommandKind.State, "Change state", "Give or take away a state"),
            new(CommandKind.Skills, "Change skills", "An actor learns or forgets a skill"),
        ]),
        new("Battle",
        [
            new(CommandKind.Battle, "Start battle", "Fight a troop; branches for victory, escape and defeat"),
        ]),
    ];

    /// <summary>The commands a battle event page can run.</summary>
    public static IReadOnlyList<CommandGroup> BattleGroups { get; } =
    [
        new("Messages",
        [
            new(CommandKind.Text, "Show text", "A message in the battle window (until A is pressed)"),
            new(CommandKind.Comment, "Comment", "A note for you; not part of the game"),
        ]),
        new("Game state",
        [
            new(CommandKind.Switch, "Control switch", "Turn a switch on, off or toggle it"),
            new(CommandKind.Variable, "Control variable", "Set, add or subtract (a number, a variable, a random number)"),
        ]),
        new("Battle",
        [
            new(CommandKind.BattlerHp, "Change battler HP", "Restore or take HP of members or enemies"),
            new(CommandKind.BattlerState, "Change battler state", "Members or enemies get or lose a state"),
            new(CommandKind.EndBattle, "End battle", "The battle ends at once (no rewards)"),
        ]),
    ];

    /// <summary>The groups the picker offers in this context.</summary>
    public static IReadOnlyList<CommandGroup> GroupsFor(EventEditorContext context) => context.Troop is null ? Groups : BattleGroups;

    public static EventCommand Create(CommandKind kind, EventEditorContext context)
    {
        var self = context.Map.Events.FirstOrDefault(e => e.Id == context.CurrentEventId);
        return kind switch
        {
            CommandKind.Text => new ShowText(),
            CommandKind.Choices => new ShowChoices
            {
                Options = [new ChoiceOption { Text = "Yes" }, new ChoiceOption { Text = "No" }],
                Cancel = 1,
            },
            CommandKind.If => new IfCommand(),
            CommandKind.Loop => new LoopCommand(),
            CommandKind.Break => new BreakLoop(),
            CommandKind.Exit => new ExitEvent(),
            CommandKind.Wait => new WaitCommand(),
            CommandKind.Comment => new Comment(),
            CommandKind.Switch => new SetSwitch(),
            CommandKind.Variable => new SetVariable(),
            CommandKind.SelfSwitch => new SetSelfSwitch(),
            CommandKind.Teleport => new Teleport { Map = context.MapKey },
            CommandKind.Move => new MoveRoute(),
            CommandKind.WaitMoves => new WaitForMoves(),
            CommandKind.EventPosition => new SetEventPosition { X = self?.X ?? 0, Y = self?.Y ?? 0 },
            CommandKind.Erase => new EraseEvent(),
            CommandKind.Fade => new FadeScreen(),
            CommandKind.PlayMusic => new PlayMusic { Song = context.Folder.Songs.Keys.FirstOrDefault() },
            CommandKind.FadeMusic => new FadeOutMusic(),
            CommandKind.PlaySound => new PlaySound { Sound = context.Folder.SoundEffects.Keys.FirstOrDefault() ?? string.Empty },
            CommandKind.Gold => new ChangeGold(),
            CommandKind.Items => new ChangeItems(),
            CommandKind.Party => new ChangeParty(),
            CommandKind.Exp => new ChangeExp { Amount = new Operand { Value = 100 } },
            CommandKind.Level => new ChangeLevel(),
            CommandKind.Hp => new ChangeHp { Amount = new Operand { Value = 50 } },
            CommandKind.Mp => new ChangeMp { Amount = new Operand { Value = 10 } },
            CommandKind.Recover => new RecoverAll(),
            CommandKind.Equip => FirstEquipment(context),
            CommandKind.MenuAccess => new MenuAccess { Allowed = false },
            CommandKind.Shop => new Shop { Goods = context.Folder.Database.Items.Count > 0 ? [1] : [] },
            CommandKind.Inn => new Inn(),
            CommandKind.SaveMenu => new OpenSaveMenu(),
            CommandKind.SaveAccess => new SaveAccess { Allowed = false },
            CommandKind.GameOver => new GameOver(),
            CommandKind.ToTitle => new ReturnToTitle(),
            CommandKind.PlayerSpeed => new ChangePlayerSpeed { Speed = MoveSpeed.Fast },
            CommandKind.State => new ChangeState(),
            CommandKind.Skills => new ChangeSkills(),
            CommandKind.Name => new ChangeName { Name = context.Folder.Database.Actor(1)?.Name ?? string.Empty },
            CommandKind.Battle => new StartBattle { Troop = context.Folder.Database.Troops.Count > 0 ? 1 : 0 },
            CommandKind.BattlerHp => new ChangeBattlerHp(),
            CommandKind.BattlerState => new ChangeBattlerState { Operation = ChangeOperation.Add },
            CommandKind.EndBattle => new EndBattle(),
            CommandKind.Tint => new TintScreen { Red = -8, Green = -8, Blue = 4 },
            CommandKind.Flash => new FlashScreen(),
            CommandKind.Shake => new ShakeScreen(),
            CommandKind.Mosaic => new SetMosaic(),
            CommandKind.Transition => new ScreenTransition(),
            CommandKind.Weather => new SetWeather(),
            CommandKind.Hud => new ShowHud { Visible = false },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }
}

public static partial class CommandCatalog
{
    /// <summary>Actor 1's weapon slot with the first weapon it can equip, if any.</summary>
    private static ChangeEquipment FirstEquipment(EventEditorContext context)
    {
        var items = context.Folder.Database.Items;
        var weapon = items.FindIndex(i => i.Slot == EquipSlot.Weapon && i.EquippableBy?.Contains(1) == true);
        return new ChangeEquipment { Actor = 1, Slot = EquipSlot.Weapon, Item = weapon + 1 };
    }
}

/// <summary>Copied events, pages and commands (deep copies), shared by all event dialogs.</summary>
public static class EventClipboard
{
    public static MapEvent? Event { get; set; }
    public static EventPage? Page { get; set; }
    public static EventCommand? Command { get; set; }
}
