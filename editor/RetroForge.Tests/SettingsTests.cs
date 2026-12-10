// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Saves;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>
/// Screen and movement settings: the message, choice and title windows' positions, the main
/// menu's commands, 1-8 save files, movement speeds (player, page, route, Change player speed) and
/// the frequency of random movement.
/// </summary>
public sealed class SettingsTests
{
    private const string Hero = "assets/graphics/hero.png";

    private static ProjectFolder Starter()
    {
        var folder = ProjectFolder.Load(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"));
        foreach (var key in folder.Maps.Keys.Where(k => k != "map001").ToList())
        {
            folder.Maps.Remove(key);
        }
        folder.Maps["map001"].Events = [];
        folder.System = new SystemData();
        return folder;
    }

    private static (CompiledMapEvents? Events, List<string> Errors) CompileEvents(params MapEvent[] events)
    {
        var folder = Starter();
        var map = folder.Maps["map001"];
        map.Events = [.. events];
        var errors = new List<string>();
        var font = CompiledFont.Convert(Png.Load(Path.Combine(TestPaths.Root, "templates", "starter", "assets", "fonts", "font.png")), new List<string>())!;
        var indices = folder.Maps.Keys.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i);
        return (EventCompiler.Compile(folder, "map001", map, indices, font, 0, errors), errors);
    }

    private static MapEvent Event(int id, EventPage page) => new() { Id = id, Name = $"E{id}", X = 3, Y = 4, Pages = [page] };

    private static Toolchain RequireMesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        return toolchain;
    }

    // --- bytecode and checks ---

    [Fact]
    public void Positions_and_speeds_are_in_the_bytecode()
    {
        var (events, errors) = CompileEvents(Event(1, new EventPage
        {
            Commands =
            [
                new ShowText { Text = "Hi", Position = WindowPosition.Top },
                new ShowText { Text = "Ho" },
                new ShowChoices { Position = WindowPosition.Middle, Options = [new ChoiceOption { Text = "A" }, new ChoiceOption { Text = "B" }] },
                new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Right], Speed = MoveSpeed.Fast },
                new MoveRoute { Target = EventTarget.This, Steps = [MoveStep.Left], Wait = false },
                new ChangePlayerSpeed { Speed = MoveSpeed.Slowest },
            ],
        }));
        Assert.True(events is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(events.Blob);
        Assert.Contains("text top \"Hi\"", listing);
        Assert.Contains(": text \"Ho\"", listing);
        Assert.Contains("choices middle cancel none \"A\"", listing);
        Assert.Contains("move player [right] wait speed 5", listing);
        Assert.Contains("move this [left]\n", listing);
        Assert.Contains("player speed 1", listing);
    }

    [Fact]
    public void Pages_carry_their_speed_and_frequency()
    {
        var (events, errors) = CompileEvents(
            Event(1, new EventPage { Charset = Hero, Movement = EventMovement.Random, Speed = MoveSpeed.Slower, Frequency = 7 }),
            Event(2, new EventPage { Charset = Hero }));
        Assert.True(events is not null, string.Join("\n", errors));
        var blob = events.Blob;
        int Page(int e) => blob[EventLayout.HeaderSize + e * EventLayout.EventSize + EventLayout.EventFirstPage] |
                           blob[EventLayout.HeaderSize + e * EventLayout.EventSize + EventLayout.EventFirstPage + 1] << 8;
        Assert.Equal(2 | 7 << 4, blob[Page(0) + EventLayout.PageSpeed]);
        Assert.Equal(4 | 3 << 4, blob[Page(1) + EventLayout.PageSpeed]);               // the defaults: normal, 3
    }

    [Fact]
    public void Wrong_speeds_frequencies_and_positions_are_errors()
    {
        var (_, errors) = CompileEvents(Event(1, new EventPage
        {
            Speed = (MoveSpeed)9,
            Frequency = 0,
            Commands =
            [
                new ShowText { Text = "Hi", Position = (WindowPosition)5 },
                new MoveRoute { Steps = [MoveStep.Up], Speed = (MoveSpeed)7 },
                new ChangePlayerSpeed { Speed = 0 },
            ],
        }));
        Assert.Contains(errors, e => e.Contains("speed 9 does not exist (1-6)", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("frequency 0 is not 1-8", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("window position 5 does not exist", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("speed 7 does not exist (1-6)", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("speed 0 does not exist (1-6)", StringComparison.Ordinal));
    }

    [Fact]
    public void Menu_settings_are_checked()
    {
        var errors = new List<string>();
        MenuLayouts.ValidateCommands([], errors);
        MenuLayouts.ValidateCommands([MainMenuCommand.Items, MainMenuCommand.Save, MainMenuCommand.Items, (MainMenuCommand)8], errors);
        Assert.Equal(
        [
            "Game settings, main menu: the main menu needs at least one command.",
            "Game settings, main menu: command 8 does not exist.",
            "Game settings, main menu: the command \"Items\" is in the list more than once.",
        ], errors);

        var folder = MenuTests.MenuProject("settings-files");
        folder.Project.Cartridge.SramSizeKb = 2;
        folder.Project.Cartridge.Battery = true;
        folder.Maps["map001"].Events.Add(Event(9, new EventPage { Commands = [new OpenSaveMenu()] }));
        folder.Project.Menu.SaveFiles = 9;
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains("Game settings, save files: 9 is not 1-8.", errors);
        folder.Project.Menu.SaveFiles = 1;
        errors.Clear();
        var layout = AssetCompiler.Compile(folder, errors)?.Save ?? SaveLayout.For(folder);
        Assert.Equal(1, layout.Files);
        Assert.Equal(2 * layout.CopySize, layout.SramBytes);
        folder.Project.Menu.SaveFiles = 8;
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.StartsWith(FormattableString.Invariant($"Saving needs {8 * 2 * layout.CopySize:N0} bytes of SRAM (8 files × 2 copies"), StringComparison.Ordinal));
    }

    [Fact]
    public void Window_rows_follow_the_positions()
    {
        Assert.Equal([17, 9, 2], new[] { WindowPosition.Bottom, WindowPosition.Middle, WindowPosition.Top }.Select(TextLayout.WindowRow));
        Assert.Equal([20, 12, 4], new[] { WindowPosition.Bottom, WindowPosition.Middle, WindowPosition.Top }.Select(MenuLayouts.TitleCommandRow));
        Assert.Equal([1, 2, 4, 8, 16, 32], Enum.GetValues<MoveSpeed>().Select(CompiledAssets.QuarterPixels));
    }

    // --- movement and message windows in Mesen ---

    /// <summary>Pixel offsets inside a step at speed <paramref name="quarters"/> (quarter pixels per frame), the cell's own frames left out.</summary>
    private static List<int> StepOffsets(int quarters) =>
        [.. Enumerable.Range(1, 64 / quarters - 1).Select(n => 16 - (64 - n * quarters + 3) / 4).Where(o => o > 0)];

    /// <summary>The steps in a trace of positions: per step its speed (or -1) and the frame it started and arrived.</summary>
    private static List<(int Speed, int Start, int End)> Steps(IReadOnlyList<(int X, int Y)> positions)
    {
        var steps = new List<(int, int, int)>();
        var i = 0;
        while (i < positions.Count)
        {
            var (x, y) = positions[i];
            if (x % 16 == 0 && y % 16 == 0)
            {
                i++;
                continue;
            }
            var start = i;
            var from = positions[i - 1];
            while (i < positions.Count && (positions[i].X % 16 != 0 || positions[i].Y % 16 != 0))
            {
                i++;
            }
            if (i == positions.Count)
            {
                break;                                  // still walking at the end of the trace
            }
            var offsets = positions.Skip(start).Take(i - start).Select(p => Math.Abs(p.X - from.X) + Math.Abs(p.Y - from.Y)).ToList();
            var arrived = Math.Abs(positions[i].X - from.X) + Math.Abs(positions[i].Y - from.Y) == 16;
            var speed = arrived ? new[] { 1, 2, 4, 8, 16, 32 }.FirstOrDefault(q => StepOffsets(q).SequenceEqual(offsets), -1) : -1;
            steps.Add((speed, start, i));
        }
        return steps;
    }

    private static MapEvent Npc(int id, int x, int y, EventPage page)
    {
        page.Charset ??= Hero;
        return new MapEvent { Id = id, Name = $"N{id}", X = x, Y = y, Pages = [page] };
    }

    /// <summary>
    /// In Mesen 2: messages and a choice at the top, in the middle and at the bottom; the player
    /// walks one step at each of the six speeds, then one at a move route's speed and one at its own
    /// again; an event follows a route at the route's speed, then at its page's speed; six events
    /// walk their page routes at the six speeds; random movement with frequency 8 hardly pauses,
    /// with frequency 1 it pauses at least 128 frames. Every step moves exactly like the speed says.
    /// </summary>
    [Fact]
    public void Speeds_frequencies_and_window_positions_work_in_mesen()
    {
        var toolchain = RequireMesen();
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory("settings-moves"), "Moves", "Moves.rfproj"), "Moves"));
        folder.Project.TitleScreen.Skip = true;
        folder.Project.Hud = new HudSettings();             // only message windows on BG3
        folder.Project.Start = new StartSettings { Map = "map001", X = 10, Y = 20, Facing = Facing.Right };
        var map = folder.Maps["map001"];
        for (var y = 12; y <= 30; y++)                  // an open field
        {
            for (var x = 2; x < map.Width - 2; x++)
            {
                map.Set(0, x, y, 1);
                map.Set(1, x, y, 0);
            }
        }
        var director = new List<EventCommand>
        {
            new WaitCommand { Frames = 10 },
            new ShowText { Text = "At the top.", Position = WindowPosition.Top },
            new ShowChoices { Position = WindowPosition.Middle, Options = [new ChoiceOption { Text = "Yes" }, new ChoiceOption { Text = "No" }] },
            new ShowText { Text = "At the bottom." },
        };
        foreach (var speed in Enum.GetValues<MoveSpeed>())
        {
            director.Add(new ChangePlayerSpeed { Speed = speed });
            director.Add(new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Right] });
        }
        director.Add(new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Left], Speed = MoveSpeed.Slow });
        director.Add(new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Left] });
        director.Add(new MoveRoute { Target = 2, Steps = [MoveStep.Right], Speed = MoveSpeed.Fast });
        director.Add(new MoveRoute { Target = 2, Steps = [MoveStep.Left] });
        director.Add(new SetSelfSwitch { Name = "A", On = true });
        map.Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Director", X = 5, Y = 14,
                Pages =
                [
                    new EventPage { Trigger = EventTrigger.Autorun, Commands = director },
                    new EventPage { Conditions = new EventConditions { SelfSwitch = "A" } },
                ],
            },
            Npc(2, 10, 24, new EventPage { Speed = MoveSpeed.Slow }),
            .. Enum.GetValues<MoveSpeed>().Select((speed, k) =>
                Npc(3 + k, 30, 13 + 2 * k, new EventPage { Movement = EventMovement.Route, Route = [MoveStep.Right, MoveStep.Left], Speed = speed })),
            Npc(9, 60, 24, new EventPage { Movement = EventMovement.Random, Frequency = 8, Priority = EventPriority.Below }),
            Npc(10, 80, 24, new EventPage { Movement = EventMovement.Random, Frequency = 1, Priority = EventPriority.Below }),
        ];
        folder.Save();
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));

        const int Frames = 2400;
        var run = EngineBuildTests.RunScript(toolchain, result, "trace_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ frames = {Frames}, events = {{ {string.Join(", ", Enumerable.Range(1, 9))} }} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        var frames = run.Output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("F ", StringComparison.Ordinal))
            .Select(l => l[2..].Split(' ').Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();
        Assert.Equal(Frames, frames.Count);
        List<(int, int)> Track(int column) => [.. frames.Select(f => (f[column], f[column + 1]))];

        // the windows: top (with the arrow), middle (a choice, no arrow), bottom (with the arrow)
        var windows = new List<int>();
        foreach (var row in frames.Select(f => f[1]).Where(r => r != 0))
        {
            if (windows.Count == 0 || windows[^1] != row)
            {
                windows.Add(row);
            }
        }
        Assert.Equal([TextLayout.WindowRow(WindowPosition.Top), TextLayout.WindowRow(WindowPosition.Middle), TextLayout.WindowRow(WindowPosition.Bottom)], windows);
        Assert.Equal([2, 17], frames.Where(f => f[2] == 1).Select(f => f[1]).Distinct());

        // the player: speeds 1/4 .. 8 px, the route's speed (1 px), its own again (8 px)
        Assert.Equal([1, 2, 4, 8, 16, 32, 4, 32], Steps(Track(3)).Select(s => s.Speed));
        // the runner: the route's speed (4 px), then its page's (1 px)
        Assert.Equal([16, 4], Steps(Track(5)).Select(s => s.Speed));
        // the pacers: their pages' speeds
        for (var k = 0; k < 6; k++)
        {
            var steps = Steps(Track(7 + 2 * k));
            Assert.True(steps.Count >= 2, FormattableString.Invariant($"pacer {k + 1}: {steps.Count} steps"));
            Assert.All(steps, s => Assert.Equal(1 << k, s.Speed));
        }
        // random movement: frequency 8 walks almost without a pause, frequency 1 pauses 128 frames or more
        var busy = Steps(Track(19));
        Assert.All(busy, s => Assert.Equal(8, s.Speed));
        Assert.True(busy.Count >= 150, FormattableString.Invariant($"frequency 8: {busy.Count} steps"));
        var lazy = Steps(Track(21));
        Assert.All(lazy, s => Assert.Equal(8, s.Speed));
        Assert.True(lazy.Count >= 3, FormattableString.Invariant($"frequency 1: {lazy.Count} steps"));
        var pauses = lazy.Zip(lazy.Skip(1), (a, b) => b.Start - a.End).ToList();
        Assert.All(pauses, p => Assert.InRange(p, 128, Frames));
    }

    // --- menus in Mesen ---

    private static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));

    private static string Step(string keys, MenuCanvas? canvas = null, int settle = 24, bool state = false) =>
        FormattableString.Invariant($"{{ keys = \"{keys}\", settle = {settle}") +
        (canvas is null ? "" : FormattableString.Invariant($", tiles = {Fnv(canvas.Tiles)}, map = {Fnv(canvas.MapBytes())}")) +
        (state ? ", state = true" : "") + " }, ";

    /// <summary>
    /// In Mesen 2, a game whose title window is at the top, with five save files and a main menu
    /// of Save, Items and Quit: every screen equals the C# references, the save screen scrolls to
    /// file 5 and back, a save in file 5 loads, and Quit returns to the title.
    /// </summary>
    [Fact]
    public void Custom_menus_work_in_mesen()
    {
        var toolchain = RequireMesen();
        var folder = TitleTests.TitleProject("settings-menus");
        folder.Project.TitleScreen.CommandPosition = WindowPosition.Top;
        folder.Project.Menu.SaveFiles = 5;
        folder.Project.Menu.Commands = [MainMenuCommand.Save, MainMenuCommand.Items, MainMenuCommand.Quit];
        folder.Save();
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        var layout = assets.Save!;
        Assert.Equal(5, layout.Files);

        var state = GameState.NewGame(folder.Database, assets.Menu);
        var leader = state.Actor(state.Party[0]);
        var saved = new SaveSummary(folder.Database.Actors[state.Party[0] - 1].Name, leader.Level, assets.StartMap.Index, 0);
        TitleScreens Title(bool hasSave)
        {
            var title = new TitleScreens(assets.Menu, assets.Window);
            title.Open(hasSave);
            return title;
        }
        SaveScreens Files(bool loading)
        {
            var files = new SaveScreens(assets.Menu, assets.Window, loading: loading, files: 5) { Canvas = { OnTop = loading } };
            if (loading)
            {
                files.Files[4] = saved;
            }
            files.Open();
            return files;
        }
        const int Restart = 150;
        var steps = new StringBuilder();
        steps.Append(Step("", Title(hasSave: false).Canvas));                      // the window at the top
        var saving = Files(loading: false);
        steps.Append(Step("a", saving.Canvas, 60));                                // New game: the save screen, 3 of 5 files
        for (var i = 0; i < 4; i++)
        {
            saving.Down();
        }
        steps.Append(Step("dddd", saving.Canvas));                                 // scrolled to file 5
        saving.Save(saved);
        steps.Append(Step("a", saving.Canvas));                                    // saved in file 5
        steps.Append(Step("b", Title(hasSave: true).Canvas, Restart));             // the title with Continue
        var loading = Files(loading: true);
        steps.Append(Step("a", loading.Canvas));                                   // the load screen from file 1
        loading.Up();
        steps.Append(Step("u", loading.Canvas));                                   // up wraps to file 5
        steps.Append(Step("a", null, 60, state: true));                            // loaded
        var menus = new MenuScreens(assets.Menu, assets.Window, state, canSave: true);
        state.Gold += 777;
        menus.Open();
        steps.Append(Step("x", menus.Canvas, 40));                                 // Save, Items, Quit
        menus.CommandDown();
        menus.CommandDown();
        menus.Quit();
        steps.Append(Step("dda", menus.Canvas));                                   // the third command is Quit
        steps.Append(Step("ua", Title(hasSave: true).Canvas, Restart));            // to the title
        var run = EngineBuildTests.RunScript(toolchain, result, "title_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ sram = {layout.SramBytes}, noScreenshots = true, steps = {{ {steps}}} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Contains(FormattableString.Invariant($"STATE 8 {folder.Database.StartGold + 777} "), run.Output);
        var sram = Convert.FromHexString(run.Output.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("SRAM ", StringComparison.Ordinal))[5..]);
        for (var file = 0; file < 5; file++)
        {
            for (var copy = 0; copy < 2; copy++)
            {
                var bytes = sram.AsSpan(SaveFormat.Offset(layout, file, copy), layout.CopySize);
                Assert.Equal(file == 4, SaveFormat.IsValid(bytes, layout));
            }
        }
    }
}
