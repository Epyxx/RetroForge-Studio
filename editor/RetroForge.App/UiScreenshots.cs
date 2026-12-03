// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using RetroForge.App.ViewModels;
using RetroForge.App.Views;
using RetroForge.Core.Project;

namespace RetroForge.App;

/// <summary>
/// <c>--ui-screenshots &lt;project&gt; &lt;folder&gt;</c>: opens a project, adds sample events in
/// memory (nothing is saved) and renders the main window and the event dialogs to PNG files.
/// Used to check layouts and to make pictures for the documentation.
/// </summary>
internal static class UiScreenshots
{
    public static async Task<bool> RunAsync(Window main, MainWindowViewModel vm, string project, string folder)
    {
        Directory.CreateDirectory(folder);
        if (!vm.TryOpen(project) || vm.MapEditor is not { Map: { } map } editor)
        {
            return false;
        }
        editor.Mode = EditMode.Events;
        editor.Zoom = 2;
        var guard = AddSampleEvents(editor, map);
        await Task.Delay(500);
        Save(main, folder, "main_events");
        editor.ShowSpriteLoad = true;
        await Task.Delay(300);
        Save(main, folder, "main_sprite_heatmap");
        editor.ShowSpriteLoad = false;

        var dialog = editor.EventEditor(guard, isNew: false)!;
        var eventWindow = new EventEditorWindow { DataContext = dialog };
        eventWindow.Show(main);
        await Task.Delay(500);
        Save(eventWindow, folder, "event_dialog");
        dialog.SelectedPageIndex = 1;
        await Task.Delay(300);
        Save(eventWindow, folder, "event_dialog_page2");

        foreach (var command in SampleCommands(dialog.Context))
        {
            var model = CommandEditors.For(command, dialog.Context)!;
            await Show(new CommandEditorWindow { DataContext = model }, eventWindow, folder, "command_" + command.GetType().Name.ToLowerInvariant());
        }
        var route = new MoveRouteEditorViewModel(dialog.Context, [MoveStep.Left, MoveStep.Left, MoveStep.Right, MoveStep.Right], null);
        await Show(new CommandEditorWindow { DataContext = route }, eventWindow, folder, "page_route");
        await Show(new CommandPickerWindow(), eventWindow, folder, "command_picker");
        await Show(new NamesWindow { DataContext = new NamesViewModel(dialog.Context.System) }, main, folder, "names");
        var properties = new MapPropertiesViewModel("Map properties", map.Name, map.Width, map.Height,
            [new TilesetChoice(map.Tileset, map.Tileset)], map.Tileset, isNewMap: false, map.Music, dialog.Context.Folder.Songs.Keys);
        await Show(new MapPropertiesWindow { DataContext = properties }, main, folder, "map_properties");
        eventWindow.Close();
        return true;
    }

    private static MapEvent AddSampleEvents(MapEditorViewModel editor, GameMap map)
    {
        var folderSystem = editor.EventEditor(new MapEvent(), isNew: true)!.Context.Folder;
        folderSystem.System = new SystemData { Switches = ["Gate open", "Talked to the guard"], Variables = ["Coins", "Visits"] };
        var hero = folderSystem.Project.Player.Charset;

        var guard = Add(editor, 12, 7, e =>
        {
            e.Name = "Guard";
            var page = e.Pages[0];
            (page.Charset, page.Facing) = (hero, Facing.Down);
            page.Commands = SampleScript();
            e.Pages.Add(new EventPage
            {
                Conditions = { Switch = 1, SelfSwitch = "A" },
                Charset = hero,
                Facing = Facing.Left,
                Movement = EventMovement.Route,
                Route = [MoveStep.Left, MoveStep.Left, MoveStep.Right, MoveStep.Right],
                Commands = [new ShowText { Text = "The gate is open. Off you go!" }],
            });
        });
        Add(editor, 9, 5, e =>
        {
            e.Name = "Wanderer";
            (e.Pages[0].Charset, e.Pages[0].Facing, e.Pages[0].Movement) = (hero, Facing.Right, EventMovement.Random);
        });
        Add(editor, 15, 4, e =>
        {
            e.Name = "Cave door";
            e.Pages[0].Trigger = EventTrigger.Touch;
            e.Pages[0].Priority = EventPriority.Below;
            e.Pages[0].Commands = [new Teleport { Map = editor.SelectedMapName!, X = 3, Y = 4 }];
        });
        return guard;
    }

    private static MapEvent Add(MapEditorViewModel editor, int x, int y, Action<MapEvent> setup)
    {
        var created = editor.CreateEventAt(x, y)!;
        var dialog = editor.EventEditor(created, isNew: false)!;
        setup(dialog.Result);
        editor.ApplyEventEditor(dialog, created);
        return editor.SelectedEvent!;
    }

    private static List<EventCommand> SampleScript() =>
    [
        new Comment { Text = "The guard asks once; self switch A remembers the answer." },
        new ShowText { Text = "Halt! Who goes there? The castle gate stays closed after sunset, traveller." },
        new ShowChoices
        {
            Options =
            [
                new ChoiceOption
                {
                    Text = "I bring a letter",
                    Commands =
                    [
                        new ShowText { Text = "A letter from the king? Then pass." },
                        new SetSwitch { Id = 1 },
                        new SetSelfSwitch { Name = "A" },
                    ],
                },
                new ChoiceOption { Text = "Just passing", Commands = [new ShowText { Text = "Come back in the morning." }] },
            ],
            Cancel = 1,
        },
        new IfCommand
        {
            Condition = new SwitchCondition { Id = 1 },
            Then =
            [
                new MoveRoute { Target = EventTarget.This, Steps = [MoveStep.Left, MoveStep.TurnRight] },
                new SetVariable { Id = 2, Operation = VariableOperation.Add, Operand = new Operand { Value = 1 } },
            ],
            Else = [new WaitCommand { Frames = 30 }],
        },
    ];

    private static IEnumerable<EventCommand> SampleCommands(EventEditorContext context) =>
    [
        new ShowText { Text = "Welcome to the castle!\nThe king expects you in the great hall.\f[page 2] Follow the red carpet." },
        SampleScript()[2],
        new IfCommand { Condition = new VariableCondition { Id = 1, Compare = Comparison.GreaterOrEqual, Operand = new Operand { Value = 100 } } },
        new WaitCommand { Frames = 90 },
        new SetSwitch { Id = 2, Value = SwitchValue.Toggle },
        new SetVariable { Id = 1, Operation = VariableOperation.Add, Operand = new Operand { Kind = OperandKind.Random, Value = 1, Max = 6 } },
        new SetSelfSwitch { Name = "B" },
        new Teleport { Map = context.MapKey, X = 10, Y = 8, Facing = Facing.Up },
        new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Up, MoveStep.Up, MoveStep.TurnLeft], Skippable = true },
        new SetEventPosition { X = 4, Y = 6 },
        new FadeScreen(),
        new PlayMusic { Song = context.Folder.Songs.Keys.FirstOrDefault() },
        new FadeOutMusic { Seconds = 1.5 },
        new PlaySound { Sound = context.Folder.SoundEffects.Keys.FirstOrDefault() ?? string.Empty },
        new Comment { Text = "A note for the developer." },
    ];

    private static async Task Show(Window window, Window owner, string folder, string name)
    {
        window.Show(owner);
        await Task.Delay(350);
        Save(window, folder, name);
        window.Close();
    }

    private static void Save(Window window, string folder, string name)
    {
        var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(folder, name + ".png"), new PngBitmapEncoderOptions());
    }
}
