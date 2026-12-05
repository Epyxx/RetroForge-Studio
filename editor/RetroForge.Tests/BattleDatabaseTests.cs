// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Skills, states, enemies and troops in the database: file, checks and renumbering.</summary>
public sealed class BattleDatabaseTests
{
    private static ProjectFolder NewFolder(string name) =>
        new(Path.Combine(TestPaths.NewWorkDirectory("battle-db-" + name), name + ".rfproj"), new RfProject { Name = name });

    /// <summary>
    /// Two actors, a potion; states Poison and Sleep; skills Fire, Heal and Sting (adds Poison);
    /// a slime (attack, Sting every 3 turns from turn 2, drops the potion) and a bat; a troop of
    /// two slimes and a bat.
    /// </summary>
    private static ProjectFolder Sample(string name)
    {
        var folder = NewFolder(name);
        var db = folder.Database;
        db.Actors.Add(new Actor { Name = "Alex", Skills = [new LearnedSkill { Level = 1, Skill = 1 }, new LearnedSkill { Level = 5, Skill = 2 }] });
        db.Actors.Add(new Actor { Name = "Mia", Skills = [new LearnedSkill { Level = 1, Skill = 2 }] });
        db.Items.Add(new Item { Name = "Potion", Kind = ItemKind.Medicine, Hp = 50 });
        db.States.Add(new State { Name = "Poison", HpPerTurn = -10, HpOnMap = -2, Steps = 4, RecoveryTurns = 3, RecoveryChance = 30, ActorMessage = "{name} is poisoned!" });
        db.States.Add(new State { Name = "Sleep", Restriction = StateRestriction.CannotAct, DamageRecovery = 100, AfterBattle = true });
        db.Skills.Add(new Skill { Name = "Fire", MpCost = 4, Power = 20, MindInfluence = 4, Variance = 3 });
        db.Skills.Add(new Skill { Name = "Heal", Kind = SkillKind.Recovery, Target = SkillTarget.Ally, Use = SkillUse.Both, Power = 30, MindInfluence = 3, RemoveStates = [1] });
        db.Skills.Add(new Skill { Name = "Sting", Power = 6, AttackInfluence = 2, HitRate = 90, AddStates = [1] });
        db.Enemies.Add(new Enemy
        {
            Name = "Slime", Battler = "assets/battlers/slime.png", Hp = 40, Exp = 6, Gold = 8, DropItem = 1, DropChance = 25,
            Actions = [new EnemyAction(), new EnemyAction { Kind = EnemyActionKind.Skill, Skill = 3, Condition = EnemyActionCondition.Turns, ConditionA = 2, ConditionB = 3 }],
        });
        db.Enemies.Add(new Enemy { Name = "Bat", Battler = "assets/battlers/bat.png", Hp = 25, Agility = 30 });
        db.Troops.Add(new Troop
        {
            Name = "Mixed",
            Members = [new TroopMember { Enemy = 1, X = 4, Y = 12 }, new TroopMember { Enemy = 2, X = 14, Y = 6 }, new TroopMember { Enemy = 1, X = 22, Y = 12 }],
        });
        return folder;
    }

    private static (int, int)? Size(string path) => path.EndsWith("bat.png", StringComparison.Ordinal) ? (48, 24) : (32, 24);

    [Fact]
    public void Battle_entries_round_trip_and_leave_out_unused_fields()
    {
        var folder = Sample("roundtrip");
        folder.Save();
        var json = File.ReadAllText(Path.Combine(folder.Root, ProjectFolder.DatabaseFile));
        var loaded = ProjectFolder.Load(folder.ProjectFile).Database;

        Assert.Equal(json, JsonSerializer.Serialize(loaded, ProjectJson.Options) + "\n");
        Assert.Equal(["Fire", "Heal", "Sting"], loaded.Skills.Select(s => s.Name));
        Assert.Equal([1], loaded.Skills[2].AddStates);
        Assert.Equal(StateRestriction.CannotAct, loaded.States[1].Restriction);
        Assert.Equal(3, loaded.Enemies[0].Actions[1].Skill);
        Assert.Equal([1, 2, 1], loaded.Troops[0].Members.Select(m => m.Enemy));
        Assert.Equal(5, loaded.Actors[0].Skills![1].Level);
        var sleep = json[json.IndexOf("\"Sleep\"", StringComparison.Ordinal)..json.IndexOf("\"enemies\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("hpPerTurn", sleep);                    // defaults are not written
        Assert.Contains("\"afterBattle\": true", sleep);
        var fire = json[json.IndexOf("\"Fire\"", StringComparison.Ordinal)..json.IndexOf("\"Heal\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("addStates", fire);
        Assert.DoesNotContain("\"switch\"", fire);
    }

    [Fact]
    public void A_change_of_kind_clears_the_other_fields()
    {
        var skill = new Skill { Name = "X", Power = 20, AttackInfluence = 3, AddStates = [1], Use = SkillUse.Battle };
        skill.Kind = SkillKind.Switch;
        skill.Normalize();
        Assert.Equal((0, 0, (List<int>?)null), (skill.Power, skill.AttackInfluence, skill.AddStates));

        var heal = new Skill { Kind = SkillKind.Recovery, Use = SkillUse.Both, Power = 10, Switch = 4 };
        heal.Kind = SkillKind.Damage;
        heal.Normalize();
        Assert.Equal((SkillUse.Battle, 10, 0), (heal.Use, heal.Power, heal.Switch));   // damage is for battles
    }

    [Fact]
    public void The_sample_has_no_problems()
    {
        Assert.Empty(DatabaseValidator.Validate(Sample("valid").Database, _ => true, Size));
    }

    [Fact]
    public void Wrong_battle_entries_are_reported()
    {
        var db = Sample("errors").Database;
        db.Actors[0].CriticalRate = 101;
        db.Actors[1].Skills = [new LearnedSkill { Level = 1, Skill = 9 }, new LearnedSkill { Level = 77, Skill = 1 }];
        db.Skills[0].Use = SkillUse.Menu;
        db.Skills[0].Variance = 11;
        db.Skills[1].AddStates = [7];
        db.Skills.Add(new Skill { Name = "Lever", Kind = SkillKind.Switch, Target = SkillTarget.User });
        db.States[0].HpPerTurn = -101;
        db.States[0].ActorMessage = "{target} is poisoned!";
        db.States[1].HpOnMap = -5;
        db.Enemies[0].Battler = null;
        db.Enemies[0].DropItem = 4;
        db.Enemies[0].Actions[1].Skill = 12;
        db.Enemies[0].Actions[0].Rating = 0;
        db.Enemies[1].Actions = [];
        db.Enemies[1].Battler = "assets/battlers/big.png";
        db.Troops[0].Members[1].X = 30;
        db.Troops.Add(new Troop { Name = "Empty" });
        db.Terms.BattleDamage = "{target} loses {amount} HP!";

        var problems = DatabaseValidator.Validate(db, _ => true, path => path.EndsWith("big.png", StringComparison.Ordinal) ? (130, 20) : Size(path))
            .Select(p => (p.IsWarning ? "warning: " : "") + p.Message).ToList();

        void Has(string text) => Assert.True(problems.Any(p => p.Contains(text, StringComparison.Ordinal)), $"missing: {text}\n{string.Join("\n", problems)}");
        Has("actor 1 (Alex): the critical hit chance 101 % is outside 0-100 %.");
        Has("actor 2 (Mia): learns skill 9, which does not exist.");
        Has("actor 2 (Mia): learns Fire at level 77, outside 1-50 (the maximum level).");
        Has("skill 1 (Fire): a damage skill can only be used in battle.");
        Has("skill 1 (Fire): a skill used in the menu needs an ally, all allies or the user as its target.");
        Has("skill 1 (Fire): the variance 11 is outside 0-10.");
        Has("skill 2 (Heal): adds state 7, which does not exist.");
        Has("skill 4 (Lever): a switch skill needs a switch (1-512).");
        Has("state 1 (Poison): the HP changes (-101 % per turn, -2 % on the map) must be within -100..100 %.");
        Has("state 1 (Poison): the actor message contains {target}; it may use {name}.");
        Has("warning: Database, state 2 (Sleep): the HP change on the map needs a number of steps.");
        Has("enemy 1 (Slime): it has no battler picture.");
        Has("enemy 1 (Slime): it drops item 4, which does not exist.");
        Has("enemy 1 (Slime): action 2 uses skill 12, which does not exist.");
        Has("enemy 1 (Slime): action 1 has the rating 0; it must be within 1-10.");
        Has("warning: Database, enemy 2 (Bat): it has no actions and only waits.");
        Has("enemy 2 (Bat): the battler picture is 130×20 pixels; it must be at most 128×96 with sides in multiples of 8.");
        Has("troop 1 (Mixed): Bat (member 2) at cell (30, 6) does not fit into the battle area of 32×19 cells.");
        Has("troop 2 (Empty): it has no enemies.");
        Has("terms: \"HP damage\" contains {amount}; it may use {user}, {target}, {value}.");
        Assert.Equal(20, problems.Count);
    }

    [Fact]
    public void Removing_and_moving_entries_renumbers_their_references()
    {
        var folder = Sample("renumber");
        var db = folder.Database;

        Assert.Equal(2, DatabaseEditing.CopySkill(folder, 1));          // Fire 2 after Fire: Heal → 3, Sting → 4
        Assert.Equal([1, 3], db.Actors[0].Skills!.Select(l => l.Skill));
        Assert.Equal(4, db.Enemies[0].Actions[1].Skill);
        DatabaseEditing.MoveSkill(folder, 4, 1);                         // Sting first
        Assert.Equal(1, db.Enemies[0].Actions[1].Skill);
        Assert.Equal([2, 4], db.Actors[0].Skills!.Select(l => l.Skill));
        DatabaseEditing.RemoveSkill(folder, 1);                          // without Sting the slime loses that action
        Assert.Single(db.Enemies[0].Actions);
        Assert.Equal([1, 3], db.Actors[0].Skills!.Select(l => l.Skill));
        DatabaseEditing.RemoveSkill(folder, 3);                          // Heal: Mia learns nothing more
        Assert.Null(db.Actors[1].Skills);

        DatabaseEditing.MoveState(folder, 1, 2);                         // Poison second
        Assert.Equal([1], db.States.Select((s, n) => (s, n)).Where(e => e.s.Name == "Sleep").Select(e => e.n + 1));
        DatabaseEditing.RemoveState(folder, 2);                          // no skill changes Poison now
        Assert.All(db.Skills, s => Assert.Null(s.AddStates));

        DatabaseEditing.RemoveEnemy(folder, 1);                          // the troop keeps only the bat, now enemy 1
        Assert.Equal([1], db.Troops[0].Members.Select(m => m.Enemy));
        Assert.Equal(2, DatabaseEditing.CopyEnemy(folder, 1));
        DatabaseEditing.MoveEnemy(folder, 2, 1);
        Assert.Equal([2], db.Troops[0].Members.Select(m => m.Enemy));

        db.Enemies[0].DropItem = 1;
        db.Enemies[0].DropChance = 50;
        DatabaseEditing.RemoveItem(folder, 1);                           // nothing to drop any more
        Assert.Equal((0, 0), (db.Enemies[0].DropItem, db.Enemies[0].DropChance));

        Assert.Equal(2, DatabaseEditing.CopyTroop(folder, 1));
        DatabaseEditing.RemoveTroop(folder, 1);
        Assert.Single(db.Troops);
    }

    [Fact]
    public void New_terms_come_after_the_ones_the_engine_numbers()
    {
        var catalog = Terms.Catalog.ToList();
        var lastMenuTerm = catalog.FindIndex(t => t.Label == "Quit: cancel");
        Assert.Equal(lastMenuTerm + 1, catalog.FindIndex(t => t.Label == "Fight command"));
        Assert.All(catalog.Where(t => t.Group.StartsWith("Battle", StringComparison.Ordinal)),
            t => Assert.True(catalog.IndexOf(t) > lastMenuTerm, t.Label));
        Assert.All(Terms.Catalog.Where(t => t.Kind == TermKind.Battle), t =>
        {
            Assert.NotNull(t.Placeholders);
            Assert.False(t.IsStrip);
            Assert.All(DatabaseValidatorPlaceholders(t.Get(new Terms())), p => Assert.Contains(p, t.Placeholders!));
        });
        Assert.Empty(DatabaseValidator.Validate(new DatabaseData()));     // the default terms are valid
    }

    private static IEnumerable<string> DatabaseValidatorPlaceholders(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text, @"\{(\w+)\}").Select(m => m.Groups[1].Value);
}
