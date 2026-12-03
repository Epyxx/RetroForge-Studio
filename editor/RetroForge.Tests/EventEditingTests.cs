// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Event editor logic: command rows, descriptions, edits.</summary>
public sealed class EventEditingTests
{
    private static readonly SystemData System = new() { Switches = ["Door open", "", "Boss"], Variables = ["Coins"] };

    private static CommandDescriber Describer(GameMap? map = null) =>
        new(System, new Dictionary<string, GameMap> { ["map002"] = new("Cave", "t", 16, 14) },
            map?.Events ?? [new MapEvent { Id = 3, Name = "Guard" }]);

    private static List<EventCommand> Sample() =>
    [
        new ShowText { Text = "Hello!\nHow are you?" },
        new ShowChoices
        {
            Options =
            [
                new ChoiceOption { Text = "Yes", Commands = [new SetSwitch { Id = 1 }] },
                new ChoiceOption { Text = "No" },
            ],
            Cancel = 1,
        },
        new IfCommand
        {
            Condition = new VariableCondition { Id = 1, Compare = Comparison.GreaterOrEqual, Operand = new Operand { Value = 10 } },
            Then = [new LoopCommand { Body = [new BreakLoop()] }],
            Else = [],
        },
    ];

    [Fact]
    public void Rows_show_the_command_tree_like_rpg_maker()
    {
        var rows = CommandList.Rows(Sample(), Describer());

        Assert.Equal(
        [
            "0 ◆Text: Hello!",
            "0  : How are you?",
            "0 ◆Show choices: Yes / No (B: No)",
            "0 :When [Yes]",
            "1 ◆Switch [0001: Door open] = ON",
            "1 ◆",
            "0 :When [No]",
            "1 ◆",
            "0 :End",
            "0 ◆If variable [0001: Coins] ≥ 10",
            "1 ◆Loop",
            "2 ◆Break loop",
            "2 ◆",
            "1 :Repeat",
            "1 ◆",
            "0 :Else",
            "1 ◆",
            "0 :End",
            "0 ◆",
        ], rows.Select(r => $"{r.Depth} {r.Text}"));
    }

    [Fact]
    public void Insert_goes_before_a_command_into_a_branch_or_after_a_block()
    {
        var commands = Sample();
        var rows = CommandList.Rows(commands, Describer());

        CommandList.Insert(rows.Single(r => r.Text == ":When [No]"), [new ExitEvent()]);
        Assert.IsType<ExitEvent>(((ShowChoices)commands[1]).Options[1].Commands[0]);

        CommandList.Insert(rows.First(r => r.Text == ":End"), [new WaitCommand()]);
        Assert.IsType<WaitCommand>(commands[2]);                 // right after the choices block

        rows = CommandList.Rows(commands, Describer());
        CommandList.Insert(rows[1], [new Comment { Text = "x" }]);   // message line 2 → before the message
        Assert.IsType<Comment>(commands[0]);

        rows = CommandList.Rows(commands, Describer());
        CommandList.Insert(rows[^1], [new EraseEvent()]);           // last empty line → append
        Assert.IsType<EraseEvent>(commands[^1]);
    }

    [Fact]
    public void Delete_and_move_act_on_whole_blocks()
    {
        var commands = Sample();
        var rows = CommandList.Rows(commands, Describer());

        Assert.False(CommandList.Delete(rows.Last()));              // the empty line holds no command
        Assert.True(CommandList.Move(rows.Single(r => r.Text == ":When [Yes]"), -1));
        Assert.IsType<ShowChoices>(commands[0]);
        Assert.IsType<ShowText>(commands[1]);

        rows = CommandList.Rows(commands, Describer());
        Assert.False(CommandList.Move(rows[0], -1));                // already first
        Assert.True(CommandList.Delete(rows.First(r => r.Text == ":Repeat")));
        Assert.Empty(((IfCommand)commands[2]).Then);

        rows = CommandList.Rows(commands, Describer());
        CommandList.Replace(rows.Single(r => r.Text.StartsWith("◆If", StringComparison.Ordinal)), new ExitEvent());
        Assert.IsType<ExitEvent>(commands[2]);
    }

    [Fact]
    public void Descriptions_name_switches_variables_maps_and_events()
    {
        var d = Describer();

        Assert.Equal("Switch [0002] toggle", d.Describe(new SetSwitch { Id = 2, Value = SwitchValue.Toggle }));
        Assert.Equal("Variable [0001: Coins] += random 1..6",
            d.Describe(new SetVariable { Id = 1, Operation = VariableOperation.Add, Operand = new Operand { Kind = OperandKind.Random, Value = 1, Max = 6 } }));
        Assert.Equal("Teleport: map002 'Cave' (3, 4), facing up", d.Describe(new Teleport { Map = "map002", X = 3, Y = 4, Facing = Facing.Up }));
        Assert.Equal("Teleport: map009 (missing) (0, 0)", d.Describe(new Teleport { Map = "map009" }));
        Assert.Equal("Move route: event 0003: Guard – Up, Up, Face player (skip blocked, wait)",
            d.Describe(new MoveRoute { Target = 3, Steps = [MoveStep.Up, MoveStep.Up, MoveStep.FacePlayer], Skippable = true }));
        Assert.Equal("Move route: player – Left, Left, Left, Left, Left, Left, Left, Left, … (9 steps) (repeat)",
            d.Describe(new MoveRoute { Target = EventTarget.Player, Steps = [.. Enumerable.Repeat(MoveStep.Left, 9)], Repeat = true, Wait = false }));
        Assert.Equal("Wait 90 frames (1.5 s)", d.Describe(new WaitCommand { Frames = 90 }));
        Assert.Equal("If self switch B is OFF", d.Describe(new IfCommand { Condition = new SelfSwitchCondition { Name = "B", On = false } }));
        Assert.Equal("Event position: this event to (5, 6)", d.Describe(new SetEventPosition { X = 5, Y = 6 }));
    }

    [Fact]
    public void Page_markers_round_trip_message_text()
    {
        foreach (var text in new[] { "One", "a\nb\fc", "\f", "a\n\fb\n", "x\f\fy" })
        {
            Assert.Equal(text, CommandDescriber.FromEditorText(CommandDescriber.ToEditorText(text)));
        }
        Assert.Equal("a\nb\fc", CommandDescriber.FromEditorText("a\r\nb\r\n [page] \r\nc"));

        var rows = CommandList.Rows([new ShowText { Text = "Hi\fBye" }], Describer());
        Assert.Equal(["◆Text: Hi", " : [page]", " : Bye", "◆"], rows.Select(r => r.Text));
    }

    [Fact]
    public void Event_edits_swap_lists_and_undo()
    {
        var map = new GameMap("m", "t", 20, 15);
        var undo = new UndoStack();
        var first = EventTools.Create(map, 2, 3);
        undo.Do(new SetEventsEdit(map, EventTools.Replace(map.Events, null, first), "new event"));
        var second = EventTools.CopyTo(first, map, 4, 3);
        undo.Do(new SetEventsEdit(map, EventTools.Replace(map.Events, null, second), "paste event"));

        Assert.Equal(("EV0001", 2, 2), (first.Name, second.Id, map.Events.Count));
        Assert.Same(second, EventTools.At(map, 4, 3));
        Assert.Null(EventTools.At(map, 3, 3));

        var moved = ProjectJson.Clone(first);
        moved.X = 9;
        undo.Do(new SetEventsEdit(map, EventTools.Replace(map.Events, first, moved), "move event"));
        undo.Do(new SetEventsEdit(map, EventTools.Remove(map.Events, second), "delete event"));
        Assert.Equal([9], map.Events.Select(e => e.X));
        Assert.Equal(2, EventTools.NextId(map));

        undo.Undo();
        undo.Undo();
        Assert.Equal([2, 4], map.Events.Select(e => e.X));
        Assert.Same(first, map.Events[0]);                          // the original object is back
        undo.Undo();
        undo.Undo();
        Assert.Empty(map.Events);
    }

    [Fact]
    public void Name_lists_offer_unnamed_entries_and_store_only_named_ones()
    {
        Assert.Equal(NameLists.MinimumShown, NameLists.ShownCount(System.Switches, SystemData.MaxSwitches));
        Assert.Equal(300, NameLists.ShownCount(System.Switches, SystemData.MaxSwitches, include: 300));
        Assert.Equal(SystemData.MaxVariables, NameLists.ShownCount(System.Variables, SystemData.MaxVariables, include: 999));
        Assert.Equal("0003: Boss", NameLists.Label(System.Switches, 3));
        Assert.Equal("0004", NameLists.Label(System.Switches, 4));
        Assert.Equal(["a", "", "b"], NameLists.Trimmed(["a", " ", "b ", "", "  "]));

        var folder = new ProjectFolder("p.rfproj", new RfProject());
        var undo = new UndoStack();
        var old = folder.System;
        undo.Do(new SystemDataEdit(folder, new SystemData { Switches = ["x"] }));
        Assert.Equal(["x"], folder.System.Switches);
        undo.Undo();
        Assert.Same(old, folder.System);
    }

    [Fact]
    public void Charset_images_are_found_by_size_and_imported_once()
    {
        var dir = TestPaths.NewWorkDirectory("event-charsets");
        var folder = new ProjectFolder(Path.Combine(dir, "p.rfproj"), new RfProject());
        Directory.CreateDirectory(Path.Combine(dir, "assets", "people"));
        Png.Save(new RgbaImage(48, 128), Path.Combine(dir, "assets", "people", "guard.png"));
        Png.Save(new RgbaImage(32, 24), Path.Combine(dir, "assets", "window.png"));
        File.WriteAllText(Path.Combine(dir, "assets", "broken.png"), "not a png");

        Assert.Equal((48, 128), Png.ReadSize(Path.Combine(dir, "assets", "people", "guard.png")));
        Assert.Null(Png.ReadSize(Path.Combine(dir, "assets", "broken.png")));
        Assert.Equal(["assets/people/guard.png"], folder.FindImages(48, 128));

        var source = Path.Combine(dir, "Old Man.png");
        Png.Save(new RgbaImage(48, 128), source);
        Assert.Equal("assets/graphics/old_man.png", folder.ImportImage(source));
        Assert.Equal("assets/graphics/old_man.png", folder.ImportImage(source));     // same content: reused
        Png.Save(new RgbaImage(48, 128) { [0, 0] = 0xFF00FF00 }, source);
        Assert.Equal("assets/graphics/old_man_2.png", folder.ImportImage(source));   // other content: new name
        Assert.Equal(3, folder.FindImages(48, 128).Count);
    }
}
