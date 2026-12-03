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

    public CommandDescriber Describer => new(folder.System, folder.Maps, map.Events);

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

    private readonly CompiledFont _font;
    private readonly uint[] _colors;

    private TextPreview(CompiledFont font, uint[] colors)
    {
        _font = font;
        _colors = colors;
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
                return new TextPreview(font, [.. window.Palette.Select(c => SnesColor.ToArgb(c) | 0xFF000000u)]);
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
    public byte[]? Encode(string text, List<string> errors) => TextEncoder.Encode(text, _font, "Message", errors);

    /// <summary>Width in pixels of one line of text (for choices).</summary>
    public int Width(string text) => text.Sum(c => c <= 0xFF ? _font.Advances[(byte)c] : 0);

    /// <summary>One bitmap per page of the window's text area.</summary>
    public List<WriteableBitmap> Render(byte[] message)
    {
        var bitmaps = new List<WriteableBitmap>();
        foreach (var page in VwfRenderer.RenderPages(message, _font))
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
            var bitmap = new WriteableBitmap(new PixelSize(PageWidth, PageHeight), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var frame = bitmap.Lock())
            {
                for (var y = 0; y < PageHeight; y++)
                {
                    Marshal.Copy(pixels, y * PageWidth, frame.Address + y * frame.RowBytes, PageWidth);
                }
            }
            bitmaps.Add(bitmap);
        }
        return bitmaps;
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
}

public sealed record CommandEntry(CommandKind Kind, string Label, string Description);

public sealed record CommandGroup(string Title, IReadOnlyList<CommandEntry> Entries);

/// <summary>The commands offered by the command picker and their defaults.</summary>
public static class CommandCatalog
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
            new(CommandKind.Wait, "Wait", "Pause for some frames"),
            new(CommandKind.Comment, "Comment", "A note for you; not part of the game"),
        ]),
        new("Game state",
        [
            new(CommandKind.Switch, "Control switch", "Turn a switch on, off or toggle it"),
            new(CommandKind.Variable, "Control variable", "Set or calculate a variable"),
            new(CommandKind.SelfSwitch, "Control self switch", "Switch A-D of this event"),
        ]),
        new("Map and characters",
        [
            new(CommandKind.Teleport, "Teleport", "Move the player to a map position"),
            new(CommandKind.Move, "Move route", "Let the player or an event walk"),
            new(CommandKind.WaitMoves, "Wait for all moves", "Until every move route is done"),
            new(CommandKind.EventPosition, "Set event position", "Place an event on another cell"),
            new(CommandKind.Erase, "Erase event", "Remove this event until the map is loaded again"),
            new(CommandKind.Fade, "Fade screen", "Fade to black or back in"),
        ]),
        new("Sound",
        [
            new(CommandKind.PlayMusic, "Play music", "Start a song, or stop the music"),
            new(CommandKind.FadeMusic, "Fade out music", "Let the music fade away"),
            new(CommandKind.PlaySound, "Play sound effect", "A short sound on one of the two effect voices"),
        ]),
    ];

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
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }
}

/// <summary>Copied events, pages and commands (deep copies), shared by all event dialogs.</summary>
public static class EventClipboard
{
    public static MapEvent? Event { get; set; }
    public static EventPage? Page { get; set; }
    public static EventCommand? Command { get; set; }
}
