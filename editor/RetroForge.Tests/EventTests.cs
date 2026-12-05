// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class EventTests
{
    private static CompiledFont Font() =>
        CompiledFont.Convert(Png.Load(Path.Combine(TestPaths.Root, "templates", "starter", "assets", "fonts", "font.png")), new List<string>())!;

    /// <summary>The starter template with only its meadow, without events and database (no sample game).</summary>
    private static ProjectFolder Starter()
    {
        var folder = ProjectFolder.Load(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"));
        foreach (var key in folder.Maps.Keys.Where(k => k != "map001").ToList())
        {
            folder.Maps.Remove(key);
        }
        folder.Maps["map001"].Events = [];
        folder.System = new SystemData();
        folder.Database = new DatabaseData();
        return folder;
    }

    private static MapEvent Event(int id, int x, int y, params EventCommand[] commands) => new()
    {
        Id = id,
        Name = $"E{id}",
        X = x,
        Y = y,
        Pages = [new EventPage { Commands = [.. commands] }],
    };

    private static (CompiledMapEvents? Events, List<string> Errors) Compile(params MapEvent[] events)
    {
        var folder = Starter();
        var map = folder.Maps["map001"];
        map.Events = [.. events];
        var errors = new List<string>();
        var indices = folder.Maps.Keys.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i);
        return (EventCompiler.Compile(folder, "map001", map, indices, Font(), 0, errors), errors);
    }

    [Fact]
    public void Events_round_trip_through_the_map_json()
    {
        var map = new GameMap("m", "starter", 20, 15);
        map.Events.Add(new MapEvent
        {
            Id = 7,
            Name = "Old man",
            X = 3,
            Y = 4,
            Pages =
            [
                new EventPage
                {
                    Conditions = new EventConditions { Switch = 2, SelfSwitch = "B" },
                    Charset = "assets/graphics/hero.png",
                    Trigger = EventTrigger.Touch,
                    Movement = EventMovement.Route,
                    Route = [MoveStep.Left, MoveStep.Wait, MoveStep.Right],
                    Commands =
                    [
                        new ShowText { Text = "Hello" },
                        new IfCommand
                        {
                            Condition = new VariableCondition { Id = 1, Compare = Comparison.Greater, Operand = new Operand { Kind = OperandKind.Random, Value = 1, Max = 6 } },
                            Then = [new SetSwitch { Id = 3, Value = SwitchValue.Toggle }],
                            Else = [new LoopCommand { Body = [new BreakLoop()] }],
                        },
                        new ShowChoices { Options = [new ChoiceOption { Text = "Yes" }, new ChoiceOption { Text = "No" }], Cancel = 1 },
                        new Teleport { Map = "map002", X = 1, Y = 2, Facing = Facing.Up },
                        new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Up] },
                        new Comment { Text = "note" },
                    ],
                },
            ],
        });

        var json = ProjectFolder.SerializeMap(map);
        var loaded = ProjectFolder.DeserializeMap(json);

        Assert.Contains("\"op\": \"text\"", json);
        Assert.Contains("\"type\": \"variable\"", json);
        Assert.Equal(json, ProjectFolder.SerializeMap(loaded));
        Assert.DoesNotContain("\"events\"", ProjectFolder.SerializeMap(new GameMap("e", "t", 16, 14)));
    }

    [Fact]
    public void Command_type_may_come_after_other_properties()
    {
        var command = JsonSerializer.Deserialize<EventCommand>("{ \"frames\": 30, \"op\": \"wait\" }", ProjectJson.Options);

        Assert.Equal(30, Assert.IsType<WaitCommand>(command).Frames);
    }

    [Fact]
    public void Branches_and_loops_compile_to_resolved_jumps()
    {
        var (events, errors) = Compile(Event(1, 3, 4,
            new ShowText { Text = "Hi" },
            new IfCommand
            {
                Condition = new SwitchCondition { Id = 1 },
                Then = [new SetSwitch { Id = 2 }],
                Else = [new SetVariable { Id = 1, Operation = VariableOperation.Add, Operand = new Operand { Value = 1 } }],
            },
            new LoopCommand
            {
                Body =
                [
                    new WaitCommand { Frames = 10 },
                    new IfCommand
                    {
                        Condition = new VariableCondition { Id = 1, Compare = Comparison.GreaterOrEqual, Operand = new Operand { Value = 3 } },
                        Then = [new BreakLoop()],
                    },
                ],
            },
            new Comment { Text = "not compiled" },
            new Teleport { Map = "map001", X = 5, Y = 6, Facing = Facing.Up }));

        Assert.True(events is not null, string.Join("\n", errors));
        Assert.Equal(
            """
            event 0 at (3,4) self slot 0
              page 0: flags 0 trigger 0 priority 1 charset 0 script @001E
            script @001E
              001E: text "Hi"
              0023: jump if not (switch 1 on) @0030
              0029: switch 2 on
              002D: jump @0037
              0030: variable 1 add 1
              0037: wait 10
              003A: jump if not (variable 1 >= 3) @0047
              0044: jump @004A
              0047: jump @0037
              004A: teleport map 0 (5,6) up
              0052: end

            """.ReplaceLineEndings("\n"),
            EventDisassembler.Disassemble(events.Blob));
    }

    [Fact]
    public void Choices_jump_to_their_option_and_then_to_the_end()
    {
        var (events, errors) = Compile(Event(1, 3, 4,
            new ShowChoices
            {
                Options =
                [
                    new ChoiceOption { Text = "Yes", Commands = [new SetSwitch { Id = 1 }] },
                    new ChoiceOption { Text = "No", Commands = [new SetSwitch { Id = 2 }] },
                ],
                Cancel = 1,
            },
            new EraseEvent()));

        Assert.True(events is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(events.Blob);
        // 001E choices (1+1+1+1+2+2+"Yes\0"+"No\0" = 15 bytes) → option 1 at 002D, jump at 0031, option 2 at 0034, end at 0038
        Assert.Contains("001E: choices cancel 1 \"Yes\"->@002D, \"No\"->@0034", listing);
        Assert.Contains("0031: jump @0038", listing);
        Assert.Contains("0038: erase", listing);
    }

    [Fact]
    public void Pages_carry_conditions_charsets_and_routes()
    {
        var e = Event(4, 10, 11);
        e.Pages.Add(new EventPage
        {
            Conditions = new EventConditions { Switch = 5, Variable = 2, VariableAtLeast = -3, SelfSwitch = "C" },
            Charset = "assets/graphics/hero.png",
            Facing = Facing.Left,
            Trigger = EventTrigger.Parallel,
            Priority = EventPriority.Above,
            Movement = EventMovement.Route,
            Route = [MoveStep.Left, MoveStep.Right],
        });

        var (events, errors) = Compile(e, Event(9, 1, 1));

        Assert.True(events is not null, string.Join("\n", errors));
        var blob = events.Blob;
        Assert.Equal(["assets/graphics/hero.png"], events.Charsets);
        Assert.Equal(1, blob[EventLayout.HeaderSize + EventLayout.EventSize + EventLayout.EventSelfSlot]);   // second event
        var page = (blob[EventLayout.HeaderSize + EventLayout.EventFirstPage] | blob[EventLayout.HeaderSize + EventLayout.EventFirstPage + 1] << 8)
                   + EventLayout.PageSize;                                                             // page 2 of event 4
        Assert.Equal(EventLayout.FlagSwitch | EventLayout.FlagVariable | EventLayout.FlagSelfSwitch, blob[page + EventLayout.PageFlags]);
        Assert.Equal(2, blob[page + EventLayout.PageSelfSwitch]);
        Assert.Equal(0xFFFD, blob[page + EventLayout.PageVariableMin] | blob[page + EventLayout.PageVariableMin + 1] << 8);
        Assert.Equal(1, blob[page + EventLayout.PageCharset]);
        Assert.Equal((byte)EventTrigger.Parallel, blob[page + EventLayout.PageTrigger]);
        var route = blob[page + EventLayout.PageRoute] | blob[page + EventLayout.PageRoute + 1] << 8;
        Assert.Equal("[left right] repeat skip", EventDisassembler.Steps(blob, ref route));
    }

    [Theory]
    [InlineData("break", "\"break\" is only allowed inside a loop")]
    [InlineData("switch0", "switch 0 does not exist")]
    [InlineData("teleportMap", "teleport to map 'nowhere', which does not exist")]
    [InlineData("teleportOutside", "is outside map 'map001'")]
    [InlineData("moveTarget", "event 42 does not exist on map 'map001'")]
    [InlineData("glyph", "the font has no glyph for '☃'")]
    [InlineData("division", "division by zero")]
    [InlineData("self", "self switch \"E\" does not exist")]
    public void Mistakes_are_explained_with_their_location(string kind, string message)
    {
        EventCommand command = kind switch
        {
            "break" => new BreakLoop(),
            "switch0" => new SetSwitch { Id = 0 },
            "teleportMap" => new Teleport { Map = "nowhere" },
            "teleportOutside" => new Teleport { Map = "map001", X = 500 },
            "moveTarget" => new MoveRoute { Target = 42, Steps = [MoveStep.Up] },
            "glyph" => new ShowText { Text = "Snow ☃" },
            "division" => new SetVariable { Id = 1, Operation = VariableOperation.Divide, Operand = new Operand { Value = 0 } },
            _ => new SetSelfSwitch { Name = "E" },
        };

        var (events, errors) = Compile(Event(3, 1, 1, new WaitCommand(), command));

        Assert.Null(events);
        var error = Assert.Single(errors);
        Assert.StartsWith("Map 'map001' event 3 'E3' page 1, command 2", error, StringComparison.Ordinal);
        Assert.Contains(message, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Event_records_are_checked()
    {
        var (events, errors) = Compile(Event(1, 1, 1), Event(1, 2, 2), Event(2, 999, 0));

        Assert.Null(events);
        Assert.Contains(errors, e => e.Contains("ids must be unique", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("position (999, 0) is outside", StringComparison.Ordinal));
    }

    [Fact]
    public void At_most_eleven_parallel_events_per_map()
    {
        var events = Enumerable.Range(1, 12).Select(i =>
        {
            var e = Event(i, i, 1);
            e.Pages[0].Trigger = EventTrigger.Parallel;
            return e;
        }).ToArray();

        var (compiled, errors) = Compile(events);

        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("12 events with a parallel page", StringComparison.Ordinal));
        Assert.NotNull(Compile(events[..11]).Events);
    }

    [Fact]
    public void Charset_and_sprite_slot_limits_per_map()
    {
        var folder = Starter();
        var map = folder.Maps["map001"];
        var charsets = Enumerable.Range(0, 8).Select(i =>
        {
            var path = Path.Combine(TestPaths.NewWorkDirectory($"charset-{i}"), "c.png");
            File.Copy(folder.Resolve("assets/graphics/hero.png"), path);
            return path;
        }).ToList();
        map.Events = [.. charsets.Select((c, i) => new MapEvent { Id = i + 1, X = i, Y = 1, Pages = [new EventPage { Charset = c }] })];
        var errors = new List<string>();
        var indices = new Dictionary<string, int> { ["map001"] = 0 };

        Assert.Null(EventCompiler.Compile(folder, "map001", map, indices, Font(), 0, errors));
        Assert.Contains(errors, e => e.Contains("8 different charsets", StringComparison.Ordinal));

        errors.Clear();
        map.Events = [.. Enumerable.Range(1, 33).Select(i => new MapEvent { Id = i, X = i % 60, Y = 2, Pages = [new EventPage { Charset = "assets/graphics/hero.png" }] })];
        Assert.Null(EventCompiler.Compile(folder, "map001", map, indices, Font(), 0, errors));
        Assert.Contains(errors, e => e.Contains("33 events with a charset", StringComparison.Ordinal));
    }

    [Fact]
    public void Event_charsets_are_stored_in_slot_order_and_shared_between_maps()
    {
        var folder = Starter();
        folder.Maps["map001"].Events.Add(new MapEvent { Id = 1, X = 3, Y = 3, Pages = [new EventPage { Charset = "assets/graphics/hero.png" }] });
        var copy = folder.Maps["map001"].Clone("Copy");
        folder.Maps["map002"] = copy;
        var errors = new List<string>();

        var assets = AssetCompiler.Compile(folder, errors);

        Assert.True(assets is not null, string.Join("\n", errors));
        Assert.Equal(["assets/graphics/hero.png"], assets.EventCharsets);
        var hero = RetroForge.Compiler.Graphics.CharsetConverter.Convert(Png.Load(folder.Resolve("assets/graphics/hero.png")), errors)!;
        var frames = Assert.Single(assets.Blobs, b => b.Name == "charset0_frames").Data;
        Assert.Equal(12 * RetroForge.Compiler.Graphics.CharsetConverter.SlotFrameBytes, frames.Length);
        // frame 4 (left, standing), row 2 = bottom OBJ upper row = sheet tiles TopTile + 32, + 33
        var top = RetroForge.Compiler.Graphics.CharsetConverter.TopTile(1, 1);
        Assert.Equal(hero.Chr.AsSpan((top + 32) * 32, 64).ToArray(), frames.AsSpan(4 * 256 + 2 * 64, 64).ToArray());
    }

    [Fact]
    public void Resize_moves_events_and_drops_those_outside()
    {
        var map = new GameMap("m", "t", 20, 15) { Events = [Event(1, 2, 2), Event(2, 19, 14)] };

        var resized = map.Resized(18, 15, anchorX: 2, anchorY: 0);
        var copy = map.Clone();
        copy.Events[0].X = 9;

        Assert.Equal([(1, 0, 2), (2, 17, 14)], resized.Events.Select(e => (e.Id, e.X, e.Y)));
        Assert.Single(map.Resized(16, 14, 0, 0).Events);
        Assert.Equal(2, map.Events[0].X);                                      // the copy is deep
    }

    [Fact]
    public void System_data_and_events_survive_save_and_load()
    {
        var target = Path.Combine(TestPaths.NewWorkDirectory("event-save"), "E", "E.rfproj");
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"), target, "E");
        folder.System = new SystemData { Switches = ["Door open", "Met the old man"], Variables = ["Coins"] };
        folder.Maps["map001"].Events = [Event(1, 5, 5, new ShowText { Text = "Hi" })];

        folder.Save();
        var loaded = ProjectFolder.Load(target);

        Assert.Equal(["Door open", "Met the old man"], loaded.System.Switches);
        Assert.Equal(["Coins"], loaded.System.Variables);
        Assert.IsType<ShowText>(Assert.Single(Assert.Single(loaded.Maps["map001"].Events).Pages[0].Commands));
    }

    [Fact]
    public void Asset_build_includes_the_event_blobs()
    {
        var folder = Starter();
        folder.Maps["map001"].Events.Add(Event(1, 25, 21, new ShowText { Text = "Welcome!" }));
        var errors = new List<string>();

        var assets = AssetCompiler.Compile(folder, errors);

        Assert.True(assets is not null, string.Join("\n", errors));
        var events = assets.StartMap.Events!;
        Assert.Equal(1, events.EventCount);
        Assert.Contains(assets.Blobs, b => b.Name == "map0_events" && b.Data.SequenceEqual(events.Blob));
    }
}
