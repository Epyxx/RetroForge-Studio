// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using RetroForge.App.ViewModels;
using RetroForge.App.Views;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.App;

/// <summary>
/// <c>--ui-screenshots &lt;project&gt; &lt;folder&gt;</c>: copies a project to a temporary folder,
/// adds sample events (the original stays untouched) and renders the main window, its tabs
/// and the event dialogs to PNG files. Used to check layouts and to make pictures for the
/// documentation. The audio pages show the project's first instrument, its first one with a
/// short sample-based ring (the "Bell" of the starter, if any), first song and effect. The
/// database pages show a sample database if the project has no actors, and sample battle entries if it has no enemies.
/// </summary>
internal static class UiScreenshots
{
    public static async Task<bool> RunAsync(Window main, MainWindowViewModel vm, string project, string folder)
    {
        Directory.CreateDirectory(folder);
        var work = Path.Combine(Path.GetTempPath(), "retroforge-ui-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var name = Path.GetFileNameWithoutExtension(project);
            var copy = ProjectTemplate.Create(project, Path.Combine(work, name, name + ".rfproj"), name);
            return await RunAsync(main, vm, copy.ProjectFile, folder, project);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task<bool> RunAsync(Window main, MainWindowViewModel vm, string project, string folder, string original)
    {
        if (!vm.TryOpen(project) || vm.MapEditor is not { Map: { } map } editor || vm.Audio is not { } audio)
        {
            Console.Error.WriteLine($"{original}: the copy could not be opened.");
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
        AddSampleDatabase(dialog.Context.Folder);
        AddSampleBattleDatabase(dialog.Context.Folder);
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
        var partyIf = new IfCommand { Condition = new ItemCondition { Item = 5 } };
        await Show(new CommandEditorWindow { DataContext = CommandEditors.For(partyIf, dialog.Context)! }, eventWindow, folder, "command_ifcommand_item");
        var values = new ShowText { Text = @"\n[0] counts \g gold. Variable 1 is \v[1]; \n[2] nods." };
        await Show(new CommandEditorWindow { DataContext = CommandEditors.For(values, dialog.Context)! }, eventWindow, folder, "command_showtext_values");
        var faced = new ShowText
        {
            Text = "Ah, a visitor! Long ago I lost my old crystal in the cave north of here. Will you look for it?",
            Face = new MessageFace { Set = "assets/faces/people.png", Index = 2, Right = true },
        };
        await Show(new CommandEditorWindow { DataContext = CommandEditors.For(faced, dialog.Context)! }, eventWindow, folder, "command_showtext_face");
        var route = new MoveRouteEditorViewModel(dialog.Context, [MoveStep.Left, MoveStep.Left, MoveStep.Right, MoveStep.Right], null);
        await Show(new CommandEditorWindow { DataContext = route }, eventWindow, folder, "page_route");
        await Show(new CommandPickerWindow(), eventWindow, folder, "command_picker");
        await Show(new NamesWindow { DataContext = new NamesViewModel(dialog.Context.System) }, main, folder, "names");
        var properties = new MapPropertiesViewModel("Map properties", map.Name, map.Width, map.Height,
            [new TilesetChoice(map.Tileset, map.Tileset)], map.Tileset, isNewMap: false, map.Music, dialog.Context.Folder.Songs.Keys,
            new MapBattle { EncounterSteps = 30, Troops = [1] }, [.. dialog.Context.Folder.Database.Troops.Select(t => t.Name)], ["assets/battlers/field.png"]);
        await Show(new MapPropertiesWindow { DataContext = properties }, main, folder, "map_properties");
        eventWindow.Close();

        main.FindControl<TabControl>("MainTabs")!.SelectedIndex = 1;
        var gameHeight = main.Height;
        main.Height = 1900;                             // the whole settings page
        await Task.Delay(500);
        Save(main, folder, "game_settings");
        main.Height = gameHeight;
        main.FindControl<TabControl>("MainTabs")!.SelectedIndex = 2;
        audio.SettingsCommand.Execute(null);
        await Task.Delay(1500);                         // the ARAM map comes from a background build
        Save(main, folder, "audio_settings");
        var height = main.Height;
        main.Height = 1360;                             // the whole instrument page, down to the encoder report
        audio.SelectedInstrument = 0;
        await Task.Delay(1000);
        Save(main, folder, "audio_instrument");
        if (audio.Instruments.Count > 1)
        {
            audio.SelectedInstrument = Math.Max(1, audio.Instruments.ToList().FindIndex(i => i.EndsWith("Bell", StringComparison.Ordinal)));
            await Task.Delay(1000);
            Save(main, folder, "audio_instrument_2");
        }
        main.Height = height;
        if (audio.Songs.FirstOrDefault() is { } song)
        {
            audio.SelectedSong = song;
            await Task.Delay(500);
            Save(main, folder, "audio_song");
            audio.Text += "\n#1 @Oboe c4";             // an unknown instrument: shows the error list
            await Task.Delay(500);
            Save(main, folder, "audio_song_errors");
        }
        if (audio.Effects.FirstOrDefault() is { } effect)
        {
            audio.SelectedEffect = effect;
            await Task.Delay(500);
            Save(main, folder, "audio_effect");
        }

        if (vm.Database is { } database)
        {
            database.Refresh();
            main.FindControl<TabControl>("MainTabs")!.SelectedIndex = 3;
            main.Height = 1360;                         // the whole actor page, down to the level table
            database.SelectedPage = 0;
            database.SelectedActor = 0;
            await Task.Delay(800);
            Save(main, folder, "database_actor");
            main.Height = height;
            database.SelectedPage = 2;
            var items = dialog.Context.Folder.Database.Items;
            foreach (var (kind, shot) in new[] { (ItemKind.Weapon, "database_item_weapon"), (ItemKind.Medicine, "database_item_medicine") })
            {
                database.SelectedItem = items.FindIndex(i => i.Kind == kind);
                await Task.Delay(500);
                Save(main, folder, shot);
            }
            main.Height = 1300;                         // the whole skill, enemy (with the damage preview) and troop pages
            database.SelectedPage = 1;
            database.SkillList.Selected = 0;
            await Task.Delay(500);
            Save(main, folder, "database_skill");
            database.SelectedPage = 3;
            database.StateList.Selected = 0;
            await Task.Delay(500);
            Save(main, folder, "database_state");
            database.SelectedPage = 4;
            database.EnemyList.Selected = 0;
            await Task.Delay(500);
            Save(main, folder, "database_enemy");
            database.SelectedPage = 5;
            database.AnimationList.Selected = 0;
            database.SelectedFrame = 2;
            await Task.Delay(500);
            Save(main, folder, "database_animation");
            database.SelectedPage = 6;
            database.TroopList.Selected = Math.Max(0, dialog.Context.Folder.Database.Troops.FindIndex(t => t.Pages is { Count: > 1 }));
            await Task.Delay(500);
            Save(main, folder, "database_troop");
            if (database.BattleTest() is { } test)
            {
                await Show(new BattleTestWindow { DataContext = test }, main, folder, "battle_test");
            }
            if (database.TroopEvents() is { } events)
            {
                var troopWindow = new TroopEventsWindow { DataContext = events };
                troopWindow.Show(main);
                events.SelectedPageIndex = Math.Min(1, events.PageLabels.Count - 1);
                await Task.Delay(400);
                Save(troopWindow, folder, "troop_events");
                await Show(new CommandPickerWindow(CommandCatalog.BattleGroups), troopWindow, folder, "troop_command_picker");
                foreach (var command in (events.Page?.List.Rows ?? []).Select(r => r.Row.Command).OfType<EventCommand>()
                             .Where(c => c is ChangeBattlerHp or ChangeBattlerState))
                {
                    await Show(new CommandEditorWindow { DataContext = CommandEditors.For(command, events.Context)! }, troopWindow, folder,
                        "troop_command_" + command.GetType().Name.ToLowerInvariant());
                }
                troopWindow.Close();
            }
            main.Height = height;
            database.SelectedPage = 7;
            await Task.Delay(400);
            Save(main, folder, "database_new_game");
            database.SelectedPage = 8;
            await Task.Delay(400);
            Save(main, folder, "database_terms");
        }
        return true;
    }

    /// <summary>Two actors and a few items (only in the temporary copy, unless the project has a database).</summary>
    private static void AddSampleDatabase(ProjectFolder folder)
    {
        var db = folder.Database;
        if (db.Actors.Count > 0)
        {
            return;
        }
        DatabaseEditing.AddActor(folder, new Actor { Name = "Alex", Charset = folder.Project.Player.Charset, MaxLevel = 40 });
        var miner = folder.FindImages(48, 128).FirstOrDefault(p => p.EndsWith("miner.png", StringComparison.Ordinal));
        DatabaseEditing.AddActor(folder, new Actor
        {
            Name = "Mia",
            Charset = miner,
            InitialLevel = 3,
            MaxLevel = 40,
            Exp = { Base = 40, Increase = 25 },
            Parameters = { MaxHp = new ParameterCurve(55, 1800, 40), MaxMp = new ParameterCurve(0, 120, -30), Attack = new ParameterCurve(16, 320, 20) },
        });
        DatabaseEditing.AddItem(folder, new Item { Name = "Potion", Kind = ItemKind.Medicine, Price = 20, Hp = 50, Description = "Restores 50 HP." });
        DatabaseEditing.AddItem(folder, new Item { Name = "Ether", Kind = ItemKind.Medicine, Price = 120, MpPercent = 50, Description = "Restores half of the MP." });
        DatabaseEditing.AddItem(folder, new Item { Name = "Bronze sword", Kind = ItemKind.Weapon, Price = 150, Attack = 12, Description = "A plain blade.", EquippableBy = [1] });
        DatabaseEditing.AddItem(folder, new Item { Name = "Leather vest", Kind = ItemKind.Armor, Price = 90, Defense = 6, Description = "Light and sturdy." });
        DatabaseEditing.AddItem(folder, new Item { Name = "Cave key", Kind = ItemKind.Key, Description = "Opens the gate to the cave." });
        db.Actors[0].Equipment.Weapon = 3;
        db.Actors[0].Equipment.Armor = 4;
        db.StartParty = [1];
        db.StartGold = 100;
    }

    /// <summary>
    /// Two states, three skills, an enemy with a generated battler picture and a troop (only in the
    /// temporary copy, unless the project has enemies).
    /// </summary>
    private static void AddSampleBattleDatabase(ProjectFolder folder)
    {
        var db = folder.Database;
        if (db.Enemies.Count > 0 || db.Actors.Count == 0)
        {
            return;
        }
        const string battler = "assets/battlers/sample_slime.png";
        Directory.CreateDirectory(Path.GetDirectoryName(folder.Resolve(battler))!);
        Png.Save(SampleBattler(), folder.Resolve(battler));
        var poison = DatabaseEditing.AddState(folder, new State
        {
            Name = "Poison", Priority = 60, HpPerTurn = -10, HpOnMap = -2, Steps = 4, RecoveryTurns = 3, RecoveryChance = 30,
            ActorMessage = "{name} is poisoned!", EnemyMessage = "{name} is poisoned!", RecoveredMessage = "{name} feels better.",
        });
        DatabaseEditing.AddState(folder, new State
        {
            Name = "Sleep", Priority = 70, Restriction = StateRestriction.CannotAct, DefensePercent = 80, RecoveryTurns = 1,
            RecoveryChance = 50, DamageRecovery = 100, AfterBattle = true,
            ActorMessage = "{name} falls asleep.", EnemyMessage = "{name} falls asleep.", RecoveredMessage = "{name} wakes up.",
        });
        var fire = DatabaseEditing.AddSkill(folder, new Skill { Name = "Fire", Description = "Burns one enemy.", MpCost = 4, Power = 20, MindInfluence = 4, Variance = 3 });
        var heal = DatabaseEditing.AddSkill(folder, new Skill
        {
            Name = "Heal", Description = "Restores HP to one ally.", Kind = SkillKind.Recovery, Target = SkillTarget.Ally,
            Use = SkillUse.Both, MpCost = 3, Power = 30, MindInfluence = 3, Variance = 2,
        });
        var sting = DatabaseEditing.AddSkill(folder, new Skill
        {
            Name = "Poison Sting", Description = "A sting that may poison.", Power = 6, AttackInfluence = 2, Variance = 2,
            HitRate = 90, AddStates = [poison],
        });
        db.Actors[0].Skills = [new LearnedSkill { Level = 1, Skill = fire }, new LearnedSkill { Level = 4, Skill = heal }];
        var slime = DatabaseEditing.AddEnemy(folder, new Enemy
        {
            Name = "Slime", Battler = battler, Hp = 40, Attack = 14, Defense = 8, Mind = 6, Agility = 9, Exp = 6, Gold = 8,
            DropItem = 1, DropChance = 25,
            Actions =
            [
                new EnemyAction { Rating = 6 },
                new EnemyAction { Kind = EnemyActionKind.Skill, Skill = sting, Condition = EnemyActionCondition.Turns, ConditionA = 2, ConditionB = 3, Rating = 4 },
                new EnemyAction { Kind = EnemyActionKind.Defend, Condition = EnemyActionCondition.HpBelow, ConditionA = 30, Rating = 3 },
            ],
        });
        const string sheet = "assets/battlers/sample_sparks.png";
        Png.Save(SampleSheet(), folder.Resolve(sheet));
        var slash = DatabaseEditing.AddAnimation(folder, new BattleAnimation
        {
            Name = "Sparks", Sheet = sheet, Speed = 3,
            Frames =
            [
                new AnimationFrame { Cells = [new AnimationCell { Cell = 0 }] },
                new AnimationFrame { Cells = [new AnimationCell { Cell = 1, X = -12, Y = -8 }, new AnimationCell { Cell = 1, X = 12, Y = 8, FlipX = true }] },
                new AnimationFrame { Cells = [new AnimationCell { Cell = 2, X = -20 }, new AnimationCell { Cell = 2, X = 20, FlipX = true }, new AnimationCell { Cell = 3, Y = -24 }] },
                new AnimationFrame { Cells = [new AnimationCell { Cell = 3 }] },
            ],
            Timings = [new AnimationTiming { Frame = 1, Sound = folder.SoundEffects.Keys.FirstOrDefault() }, new AnimationTiming { Frame = 2, Flash = AnimationFlash.Screen, Red = 31, Green = 24, Blue = 8, Duration = 10 }],
        });
        db.Skills[fire - 1].Animation = slash;
        DatabaseEditing.AddTroop(folder, new Troop
        {
            Name = "Three slimes",
            Members = [new TroopMember { Enemy = slime, X = 6, Y = 12 }, new TroopMember { Enemy = slime, X = 14, Y = 13 }, new TroopMember { Enemy = slime, X = 22, Y = 12 }],
            Pages =
            [
                new TroopPage { TurnA = 1, Commands = [new ShowText { Text = "The slimes wobble closer." }] },
                new TroopPage
                {
                    EnemySlot = 2, EnemyHpPercent = 30,
                    Commands =
                    [
                        new ShowText { Text = "Slime B calls for help!" },
                        new ChangeBattlerHp { Side = BattlerSide.Enemies, Slot = 2, Operation = ChangeOperation.Add, Amount = 20 },
                        new ChangeBattlerState { Side = BattlerSide.Party, Slot = 0, Operation = ChangeOperation.Add, State = 1 },
                        new SetSwitch { Id = 3 },
                    ],
                },
                new TroopPage { Switch = 3, TurnA = 4, TurnB = 2, Commands = [new EndBattle()] },
            ],
        });
    }

    /// <summary>Four 32 × 32 cells of growing sparks (yellow, orange, white).</summary>
    private static RgbaImage SampleSheet()
    {
        const int size = 32;
        var pixels = new uint[4 * size * size];
        for (var cell = 0; cell < 4; cell++)
        {
            var radius = 5 + cell * 4;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var (dx, dy) = (x - 15.5, y - 15.5);
                    var d = Math.Sqrt(dx * dx + dy * dy);
                    var ray = Math.Abs(dx) < 1.5 || Math.Abs(dy) < 1.5 || Math.Abs(Math.Abs(dx) - Math.Abs(dy)) < 1.5;
                    pixels[y * 4 * size + cell * size + x] = d < radius * 0.5 ? 0xFFFFFFF0u : d < radius ? 0xFFFFD040u : ray && d < radius + 6 ? 0xFFF08020u : 0u;
                }
            }
        }
        return new RgbaImage(4 * size, size, pixels);
    }

    /// <summary>A 32×24 green blob with eyes.</summary>
    private static RgbaImage SampleBattler()
    {
        const int width = 32, height = 24;
        var pixels = new uint[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (dx, dy) = ((x - 15.5) / 15.5, (y - 23.0) / 20.0);
                var inside = dx * dx + dy * dy <= 1 && y < height;
                var edge = inside && dx * dx + dy * dy > 0.8;
                pixels[y * width + x] = !inside ? 0u : edge ? 0xFF205830u : y < 10 ? 0xFF78D878u : 0xFF40A850u;
            }
        }
        foreach (var (ex, ey) in new[] { (11, 12), (20, 12) })
        {
            pixels[ey * width + ex] = pixels[(ey + 1) * width + ex] = 0xFF101818u;
        }
        return new RgbaImage(width, height, pixels);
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
        new ShowText { Text = "Welcome to the castle!\nThe king expects you in the great hall.\f[page 2] Follow the red carpet.", Position = WindowPosition.Top },
        SampleScript()[2],
        new IfCommand { Condition = new VariableCondition { Id = 1, Compare = Comparison.GreaterOrEqual, Operand = new Operand { Value = 100 } } },
        new WaitCommand { Frames = 90 },
        new SetSwitch { Id = 2, Value = SwitchValue.Toggle },
        new SetVariable { Id = 1, Operation = VariableOperation.Add, Operand = new Operand { Kind = OperandKind.Random, Value = 1, Max = 6 } },
        new SetSelfSwitch { Name = "B" },
        new Teleport { Map = context.MapKey, X = 10, Y = 8, Facing = Facing.Up, Transition = new TeleportTransition { Shape = TransitionShape.WipeLeft } },
        new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Up, MoveStep.Up, MoveStep.TurnLeft], Skippable = true, Speed = MoveSpeed.Fast },
        new ChangePlayerSpeed { Speed = MoveSpeed.Fast },
        new SetEventPosition { X = 4, Y = 6 },
        new FadeScreen(),
        new PlayMusic { Song = context.Folder.Songs.Keys.FirstOrDefault() },
        new FadeOutMusic { Seconds = 1.5 },
        new PlaySound { Sound = context.Folder.SoundEffects.Keys.FirstOrDefault() ?? string.Empty },
        new ChangeGold { Amount = new Operand { Value = 250 } },
        new ChangeItems { Item = 1, Amount = new Operand { Value = 3 } },
        new ChangeParty { Actor = 2 },
        new ChangeExp { Amount = new Operand { Kind = OperandKind.Variable, Value = 1 } },
        new RecoverAll(),
        new ChangeEquipment { Actor = 1, Slot = EquipSlot.Weapon, Item = 3 },
        new ChangeName { Actor = 2, Name = "Mia the Brave" },
        new MenuAccess { Allowed = false },
        new Shop { Goods = [1, 3, 2] },
        new Inn { Price = 30, Stayed = [], NotStayed = [] },
        new StartBattle { Troop = 1, CanEscape = false, Victory = [], Escaped = [], Defeated = [] },
        new TintScreen { Red = -10, Green = -8, Blue = 6, Frames = 60, Wait = true },
        new FlashScreen { Red = 31, Green = 24, Blue = 8, Frames = 20 },
        new ShakeScreen { Strength = 5, Speed = 6, Frames = 45, Wait = true },
        new SetMosaic { Size = 8, Frames = 30 },
        new ScreenTransition { Shape = TransitionShape.Iris, Frames = 40 },
        new SetWeather { Kind = WeatherKind.Snow, Strength = 3 },
        new SaveAccess { Allowed = false },
        new ShowHud { Visible = false },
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
