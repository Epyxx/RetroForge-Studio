// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>
/// The starter template's game "The Lost Crystal": its content and a play-through in Mesen 2.
/// </summary>
public sealed class StarterGameTests
{
    private static readonly string StarterFile = Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj");

    // item ids of the starter's database
    private const int Potion = 1, HiPotion = 2, Broadsword = 6, OakStaff = 8, LeatherCap = 10, CaveKey = 15, Crystal = 16;
    private const int Aren = 1, Mia = 2;

    [Fact]
    public void The_starter_has_a_complete_game()
    {
        var folder = ProjectFolder.Load(StarterFile);
        var db = folder.Database;
        Assert.Empty(DatabaseValidator.Validate(db));
        Assert.Equal(["Aren", "Mia"], db.Actors.Select(a => a.Name));
        Assert.Equal([Aren], db.StartParty);
        Assert.Contains(db.Items, i => i.Kind == ItemKind.Weapon);
        Assert.Contains(db.Items, i => i.Kind == ItemKind.Armor);
        Assert.Equal("Potion", db.Item(Potion)!.Name);
        Assert.Equal("Broadsword", db.Item(Broadsword)!.Name);
        Assert.Equal("Ancient Crystal", db.Item(Crystal)!.Name);

        IEnumerable<EventCommand> Commands() => folder.Maps.Values.SelectMany(m => m.Events)
            .SelectMany(e => e.Pages).SelectMany(p => Walk(p.Commands));
        Assert.Single(Commands().OfType<Shop>());
        Assert.Single(Commands().OfType<Inn>());
        Assert.Equal(2, Commands().OfType<OpenSaveMenu>().Count());
        Assert.Contains(Commands().OfType<ChangeParty>(), c => c.Actor == Mia && c.Operation == ChangeOperation.Add);
        Assert.True(folder.Project.Cartridge.SramSizeKb > 0 && folder.Project.Cartridge.Battery);
        Assert.False(folder.Project.TitleScreen.Skip);

        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        Assert.NotNull(assets.Title.Picture);
    }

    private static IEnumerable<EventCommand> Walk(List<EventCommand> list) =>
        list.SelectMany(c => new[] { c }.Concat(CommandBlocks.Of(c).SelectMany(Walk)));

    /// <summary>
    /// Takes the starter's battles out of a copy for tests with their own: no skills, states,
    /// enemies, troops or battle settings, no encounters and no Start battle commands.
    /// </summary>
    internal static ProjectFolder WithoutBattles(ProjectFolder folder)
    {
        var db = folder.Database;
        (db.Skills, db.States, db.Enemies, db.Troops) = ([], [], [], []);
        foreach (var actor in db.Actors)
        {
            actor.Skills = null;
        }
        folder.Project.Battle = new BattleSettings();
        static void Strip(List<EventCommand> list)
        {
            list.RemoveAll(c => c is StartBattle);
            foreach (var block in list.SelectMany(CommandBlocks.Of))
            {
                Strip(block);
            }
        }
        foreach (var map in folder.Maps.Values)
        {
            map.Battle = new MapBattle();
            foreach (var page in map.Events.SelectMany(e => e.Pages))
            {
                Strip(page.Commands);
            }
        }
        return folder;
    }

    /// <summary>
    /// Takes the starter's game out of a copy for tests with their own database: an empty
    /// database, and the events lose the commands that name its items and actors.
    /// </summary>
    internal static ProjectFolder WithoutGame(ProjectFolder folder)
    {
        WithoutBattles(folder);
        folder.Database = new DatabaseData();
        static void Strip(List<EventCommand> list)
        {
            list.RemoveAll(c => c is ChangeItems or ChangeParty or Shop);
            foreach (var block in list.SelectMany(CommandBlocks.Of))
            {
                Strip(block);
            }
        }
        foreach (var page in folder.Maps.Values.SelectMany(m => m.Events).SelectMany(e => e.Pages))
        {
            Strip(page.Commands);
        }
        return folder;
    }

    /// <summary>
    /// Phase 4 milestone: the starter game played through in Mesen 2 from the title screen: talks,
    /// a choice, switches, variables, four maps, a companion joining, chests with gold and items,
    /// damage, shopping, the main menu (a potion, equipment for both), the inn, saving at a save
    /// point, a console reset and continuing – the game state at every stage equals the C#
    /// reference, the loaded game equals the saved one, every map plays its song, no lag frames.
    /// Screenshots go to build/test-output/engine-playthrough/playthrough_*.png.
    /// </summary>
    [Fact]
    public void Starter_game_plays_through_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = ProjectFolder.Load(StarterFile);
        var result = new BuildPipeline(toolchain).Build(folder, TestPaths.NewWorkDirectory("engine-playthrough"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors)!;
        var db = folder.Database;

        var audio = result.Audio!;
        var symbols = audio.Driver.Symbols;
        static string Bytes(byte[] data) => "{ " + string.Join(", ", data.Select(b => b.ToString(CultureInfo.InvariantCulture))) + " }";
        var songs = string.Join(", ", folder.Songs.Keys.Select((key, i) => $"[\"{key}\"] = {Bytes(audio.SongImages[i])}"));
        var effects = string.Join(", ", folder.SoundEffects.Keys.Select(key => $"\"{key}\""));
        var fresh = GameState.NewGame(db, assets.Menu);
        var prefix = string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED = {{ playing = {symbols["playing"]}, songAt = {audio.Plan.SongAddress}, tmp = {symbols["tmp"]}, " +
            $"sfxNumber = {symbols["SfxNumber"]}, songs = {{ {songs} }}, effects = {{ {effects} }}, " +
            $"sram = {folder.Project.Cartridge.SramSizeKb * 1024}, startGold = {db.StartGold}, actors = {db.Actors.Count}, maxHp = {{ {fresh.MaxHp(Aren)}, {fresh.MaxHp(Mia)} }}, " +
            $"items = {{ potion = {Potion}, hiPotion = {HiPotion}, broadsword = {Broadsword}, caveKey = {CaveKey}, crystal = {Crystal} }} }}\n");

        var run = EngineBuildTests.RunScript(toolchain, result, "playthrough_test.lua", prefix);
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "playthrough");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
        var lines = run.Output.Split('\n').Select(l => l.Trim().Split(' ')).ToList();

        // the game state at every stage, from the reference
        var states = lines.Where(p => p[0] == "STATE").ToDictionary(p => p[1], p => p[2..]);
        var state = GameState.NewGame(db, assets.Menu);
        AssertState(state, states["new"], "new game");
        state.ChangeItems(CaveKey, 1);                                  // Bram's request
        state.Gold += 50;                                               // his chest
        state.ChangeItems(Potion, 1);
        state.Party.Add(Mia);                                           // Mia joins
        state.ChangeHp(Aren, -20);                                      // the falling rocks
        state.ChangeHp(Mia, -20);
        // the golem and the random encounters, each replayed from the random state it started with:
        // every member attacks the first enemy still standing (A on every prompt)
        var starts = lines.Where(p => p[0] == "BATTLE").ToList();
        var ends = lines.Where(p => p[0] == "BATTLED").ToList();
        Assert.Equal(starts.Count, ends.Count);
        Assert.True(starts.Count >= 2, $"{starts.Count} battles: the golem and at least one encounter");
        Assert.Equal("4", starts[0][1]);                                // the golem first
        Assert.All(starts.Skip(1), p => Assert.Contains(p[1], new[] { "1", "2", "3" }));
        for (var i = 0; i < starts.Count; i++)
        {
            var random = new EngineRandom(Convert.ToUInt16(starts[i][2], 16));
            var battle = new BattleModel(state, int.Parse(starts[i][1], CultureInfo.InvariantCulture), random);
            battle.Start();
            while (battle.Outcome == BattleOutcome.None)
            {
                battle.StartTurn();
                if (battle.Outcome != BattleOutcome.None)
                {
                    break;
                }
                var target = battle.Enemies.First(e => e.Present).Index;
                battle.PlayTurn([.. battle.Actors.Select(_ => (ActorCommand?)ActorCommand.Attack(target))]);
            }
            battle.Finish();
            Assert.Equal(BattleOutcome.Victory, battle.Outcome);
            Assert.True(ends[i][1] == random.State.ToString("X4", CultureInfo.InvariantCulture) && ends[i][2] == "1",
                $"battle {i + 1} (troop {starts[i][1]}): engine ends with random state {ends[i][1]} and outcome {ends[i][2]}, the model with {random.State:X4}");
        }
        state.ChangeItems(Crystal, 1);
        state.ChangeItems(Broadsword, 1);
        state.ChangeItems(Crystal, -1);                                 // Bram's reward
        state.ChangeItems(CaveKey, -1);
        state.Gold += 200;
        state.ChangeItems(HiPotion, 1);
        AssertState(state, states["rewarded"], "Bram's reward");
        state.Buy(Potion, 2);
        state.Buy(OakStaff, 1);
        state.Buy(LeatherCap, 1);
        AssertState(state, states["shopped"], "after shopping");
        state.UseItem(Potion, Aren);                                    // (no effect if the battles left Aren at full HP)
        state.Equip(Aren, EquipSlot.Weapon, Broadsword);
        state.Equip(Mia, EquipSlot.Weapon, OakStaff);
        state.Equip(Mia, EquipSlot.Helmet, LeatherCap);
        AssertState(state, states["equipped"], "after the main menu");
        state.Gold -= 20;                                               // the inn
        foreach (var id in state.Party)
        {
            state.Actor(id).Hp = state.MaxHp(id);
            state.Actor(id).Mp = state.MaxMp(id);
        }
        AssertState(state, states["rested"], "after the inn");
        AssertState(state, states["saved"], "saved");

        // the loaded game is the saved one, at the save point
        Assert.Equal(states["saved"], states["loaded"]);
        Assert.Equal(["3", "7", "4"], states["loaded"][..3]);

        var played = lines.Where(p => p[0] == "SONG").ToList();
        Assert.DoesNotContain(played, p => p.Length > 3);                            // "(differs from the build)"
        Assert.Equal(["meadow", "house", "meadow", "cave", .. starts.SelectMany(_ => new[] { "battle", "victory", "cave" }),
            "meadow", "house", "meadow", "house", "meadow", "house", "meadow"], played.Select(p => p[1]).Where(n => n != "-"));
    }

    /// <summary>Compares a STATE line (map x y gold party items actors switches) with the reference.</summary>
    private static void AssertState(GameState state, string[] line, string stage)
    {
        Assert.True(int.Parse(line[3], CultureInfo.InvariantCulture) == state.Gold, $"{stage}: gold {line[3]}, expected {state.Gold}");
        var party = Convert.FromHexString(line[4]);
        Assert.True(party.Take(state.Party.Count).Select(b => (int)b).SequenceEqual(state.Party), $"{stage}: party {line[4]}");
        var items = Convert.FromHexString(line[5]);
        for (var i = 1; i < items.Length; i++)
        {
            Assert.True(items[i] == state.Items[i], $"{stage}: item {i} count {items[i]}, expected {state.Items[i]}");
        }
        var actors = line[6].Split(',').Select(Convert.FromHexString).ToList();
        for (var a = 1; a <= actors.Count; a++)
        {
            var bytes = actors[a - 1];
            var actor = state.Actor(a);
            var actual = (Level: bytes[0] | bytes[1] << 8, Exp: bytes[2] | bytes[3] << 8 | bytes[4] << 16, Hp: bytes[6] | bytes[7] << 8, Mp: bytes[8] | bytes[9] << 8);
            Assert.True(actual == (actor.Level, actor.Exp, actor.Hp, actor.Mp), $"{stage}: actor {a} is {actual}, expected {(actor.Level, actor.Exp, actor.Hp, actor.Mp)}");
            Assert.True(bytes[10..15].Select(b => (int)b).SequenceEqual(actor.Equipment), $"{stage}: actor {a} equipment {Convert.ToHexString(bytes[10..15])}");
        }
    }
}
