// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Build;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class DatabaseTests
{
    private static ProjectFolder NewFolder(string name = "Db") =>
        new(Path.Combine(TestPaths.NewWorkDirectory("database-" + name), name + ".rfproj"), new RfProject { Name = name });

    /// <summary>Two actors, a sword only the first can equip, leather armor for both, a potion and a key.</summary>
    private static ProjectFolder Sample(string name = "Db")
    {
        var folder = NewFolder(name);
        var db = folder.Database;
        db.Actors.Add(new Actor { Name = "Alex", Equipment = { Weapon = 1, Armor = 2 } });
        db.Actors.Add(new Actor { Name = "Mia", InitialLevel = 3, Equipment = { Armor = 2 } });
        db.Items.Add(new Item { Name = "Sword", Kind = ItemKind.Weapon, Price = 100, Attack = 12, EquippableBy = [1] });
        db.Items.Add(new Item { Name = "Leather", Kind = ItemKind.Armor, Price = 80, Defense = 6, EquippableBy = [1, 2] });
        db.Items.Add(new Item { Name = "Potion", Kind = ItemKind.Medicine, Price = 20, Hp = 50, Description = "Restores 50 HP." });
        db.Items.Add(new Item { Name = "Old key", Kind = ItemKind.Key });
        db.StartParty = [1, 2];
        db.StartGold = 250;
        return folder;
    }

    [Fact]
    public void Database_round_trips_and_leaves_out_unused_fields()
    {
        var folder = Sample("roundtrip");
        folder.Database.Terms.Currency = "Coins";
        folder.Save();

        var file = Path.Combine(folder.Root, ProjectFolder.DatabaseFile);
        var json = File.ReadAllText(file);
        var loaded = ProjectFolder.Load(folder.ProjectFile);

        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(loaded.Database, ProjectJson.Options) + "\n");
        Assert.Equal("Coins", loaded.Database.Terms.Currency);
        Assert.Equal([1, 2], loaded.Database.StartParty);
        Assert.Contains("\"kind\": \"medicine\"", json);
        var potion = json[json.IndexOf("\"Potion\"", StringComparison.Ordinal)..json.IndexOf("\"Old key\"", StringComparison.Ordinal)];
        Assert.Contains("\"hp\": 50", potion);
        Assert.DoesNotContain("\"mp\"", potion);                      // defaults of other kinds are not written
        Assert.DoesNotContain("\"attack\"", potion);
        Assert.DoesNotContain("equippableBy", potion);
    }

    [Fact]
    public void Missing_terms_take_their_defaults_and_empty_projects_write_no_file()
    {
        var folder = NewFolder("terms");
        folder.Save();
        Assert.False(File.Exists(Path.Combine(folder.Root, ProjectFolder.DatabaseFile)));

        Directory.CreateDirectory(Path.Combine(folder.Root, "data"));
        File.WriteAllText(Path.Combine(folder.Root, ProjectFolder.DatabaseFile), """{ "terms": { "currency": "Gil" }, "startGold": 7 }""");
        var loaded = ProjectFolder.Load(folder.ProjectFile);
        Assert.Equal("Gil", loaded.Database.Terms.Currency);
        Assert.Equal("Attack", loaded.Database.Terms.Attack);
        Assert.Equal("New Game", loaded.Database.Terms.NewGame);
        Assert.Equal(7, loaded.Database.StartGold);
    }

    [Theory]
    [InlineData(0, 1, 10)]
    [InlineData(0, 4, 40)]        // linear: 10 + 90 · 3/9
    [InlineData(0, 10, 100)]
    [InlineData(100, 4, 20)]      // late growth: 10 + 90 · (3/9)²
    [InlineData(100, 10, 100)]
    [InlineData(-100, 4, 60)]     // early growth: 10 + 90 · (2·3/9 − (3/9)²)
    [InlineData(50, 4, 30)]       // halfway: 10 + 90 · (1/3 − 0.5 · 1/3 · 2/3)
    [InlineData(0, 12, 100)]      // levels above the maximum stay at the end value
    public void Parameter_curves_follow_their_growth(int growth, int level, int expected)
    {
        var curve = new ParameterCurve(10, 100, growth);
        Assert.Equal(expected, curve.ValueAt(level, maxLevel: 10));
    }

    [Fact]
    public void Parameter_curves_round_half_away_from_zero_and_handle_one_level()
    {
        Assert.Equal(1, new ParameterCurve(0, 1).ValueAt(2, 3));
        Assert.Equal(0, new ParameterCurve(1, 0).ValueAt(2, 3));
        Assert.Equal(7, new ParameterCurve(7, 99).ValueAt(1, 1));
        var steep = new ParameterCurve(1, 9999, 100);
        var values = Enumerable.Range(1, 99).Select(l => steep.ValueAt(l, 99)).ToList();
        Assert.Equal(values.Order(), values);                         // a curve never goes down
        Assert.Equal(9999, values[^1]);
    }

    [Fact]
    public void Exp_curve_adds_the_increase_per_level_and_is_capped()
    {
        var exp = new ExpCurve { Base = 30, Increase = 20 };
        Assert.Equal([0, 30, 80, 150, 240], Enumerable.Range(1, 5).Select(exp.TotalFor));
        Assert.Equal(ExpCurve.MaxTotal, new ExpCurve { Base = 9999, Increase = 9999 }.TotalFor(99));
    }

    [Fact]
    public void Sample_database_is_valid()
    {
        var problems = DatabaseValidator.Validate(Sample("valid").Database);
        Assert.Empty(problems);
    }

    [Fact]
    public void Validation_names_every_problem()
    {
        var folder = Sample("invalid");
        var db = folder.Database;
        db.Actors[0].Charset = "assets/graphics/nobody.png";
        db.Actors[0].Parameters.MaxHp.Start = 0;
        db.Actors[0].Parameters.Agility.Growth = 150;
        db.Actors[1].InitialLevel = 60;
        db.Actors[1].Equipment.Weapon = 2;                            // armor in the weapon slot
        db.Actors[1].Equipment.Shield = 9;
        db.Items[1].EquippableBy = [1, 9];                            // Mia may no longer wear the leather
        db.Items.Add(new Item { Name = "Dust", Kind = ItemKind.Medicine });
        db.Items.Add(new Item { Name = "Lever", Kind = ItemKind.Switch });
        db.Items.Add(new Item { Name = string.Empty, Price = 100_000, Description = new string('x', 49) });
        db.Items.Add(new Item { Name = "Ring", Kind = ItemKind.Accessory, Agility = 1000, EquippableBy = [] });
        db.StartParty = [1, 1, 3, 2, 2];
        db.StartGold = 1_000_000;
        db.Terms.Save = " ";

        var problems = DatabaseValidator.Validate(db, _ => false);
        var text = string.Join("\n", problems.Select(p => (p.IsWarning ? "W " : "E ") + p.Message));

        Assert.Contains("E Database, actor 1 (Alex): charset image not found: assets/graphics/nobody.png.", text);
        Assert.Contains("E Database, actor 1 (Alex): Max HP goes from 0 to 1500; both must be within 1-9999.", text);
        Assert.Contains("E Database, actor 1 (Alex): the growth of Agility is 150; it must be within -100..100.", text);
        Assert.Contains("E Database, actor 2 (Mia): the initial level 60 is outside 1-50 (the maximum level).", text);
        Assert.Contains("E Database, actor 2 (Mia): initial weapon: Leather does not fit the Weapon slot.", text);
        Assert.Contains("E Database, actor 2 (Mia): initial shield: item 9 does not exist.", text);
        Assert.Contains("E Database, actor 2 (Mia): initial armor: Mia cannot equip Leather (see the item's \"equippable by\" list).", text);
        Assert.Contains("E Database, item 2 (Leather): \"equippable by\" names actor 9, which does not exist.", text);
        Assert.Contains("W Database, item 5 (Dust): the medicine restores nothing.", text);
        Assert.Contains("E Database, item 6 (Lever): a switch item needs a switch (1-512).", text);
        Assert.Contains("E Database, item 7 (): the name is empty.", text);
        Assert.Contains("E Database, item 7 (): the price 100000 is outside 0-99,999.", text);
        Assert.Contains("E Database, item 7 (): the description has 49 characters; at most 48 fit on one line.", text);
        Assert.Contains("E Database, item 8 (Ring): the Agility bonus 1000 is outside -999..999.", text);
        Assert.Contains("W Database, item 8 (Ring): nobody can equip it.", text);
        Assert.Contains("E Database, start party: 5 members; a party has at most 4.", text);
        Assert.Contains("E Database, start party: actor 3 does not exist.", text);
        Assert.Contains("E Database, start party: an actor is listed twice.", text);
        Assert.Contains("E Database: start gold 1000000 is outside 0-999,999.", text);
        Assert.Contains("E Database, terms: \"Save command\" is empty.", text);
        Assert.Equal(20, problems.Count);
    }

    [Fact]
    public void New_actors_can_equip_what_everybody_can()
    {
        var folder = Sample("add");
        var id = DatabaseEditing.AddActor(folder);

        Assert.Equal(3, id);
        Assert.Equal([1], folder.Database.Items[0].EquippableBy);         // only Alex has the sword
        Assert.Equal([1, 2, 3], folder.Database.Items[1].EquippableBy);
        Assert.Equal("Actor 3", folder.Database.Actors[2].Name);
    }

    [Fact]
    public void Removing_and_moving_actors_updates_every_reference()
    {
        var folder = Sample("actors");
        var db = folder.Database;

        DatabaseEditing.CopyActor(folder, 1);                           // Alex, Alex 2, Mia
        Assert.Equal(["Alex", "Alex 2", "Mia"], db.Actors.Select(a => a.Name));
        Assert.Equal([1, 3], db.StartParty);
        Assert.Equal([1, 2], db.Items[0].EquippableBy);                  // the copy may use the sword too
        Assert.Equal([1, 2, 3], db.Items[1].EquippableBy);

        DatabaseEditing.MoveActor(folder, 3, 1);                         // Mia, Alex, Alex 2
        Assert.Equal(["Mia", "Alex", "Alex 2"], db.Actors.Select(a => a.Name));
        Assert.Equal([2, 1], db.StartParty);
        Assert.Equal([2, 3], db.Items[0].EquippableBy);

        DatabaseEditing.RemoveActor(folder, 2);                          // Mia, Alex 2
        Assert.Equal(["Mia", "Alex 2"], db.Actors.Select(a => a.Name));
        Assert.Equal([1], db.StartParty);
        Assert.Equal([2], db.Items[0].EquippableBy);
        Assert.Empty(DatabaseValidator.Validate(db));
    }

    [Fact]
    public void Removing_and_moving_items_updates_initial_equipment()
    {
        var folder = Sample("items");
        var db = folder.Database;

        DatabaseEditing.MoveItem(folder, 1, 3);                          // Leather, Potion, Sword, Old key
        Assert.Equal(["Leather", "Potion", "Sword", "Old key"], db.Items.Select(i => i.Name));
        Assert.Equal((3, 1), (db.Actors[0].Equipment.Weapon, db.Actors[0].Equipment.Armor));

        DatabaseEditing.CopyItem(folder, 1);                             // Leather, Leather 2, Potion, Sword, Old key
        Assert.Equal((4, 1), (db.Actors[0].Equipment.Weapon, db.Actors[0].Equipment.Armor));
        Assert.Equal([1, 2], db.Items[1].EquippableBy);

        DatabaseEditing.RemoveItem(folder, 1);                           // Leather 2, Potion, Sword, Old key
        Assert.Equal((3, 0), (db.Actors[0].Equipment.Weapon, db.Actors[0].Equipment.Armor));
        Assert.Equal(0, db.Actors[1].Equipment.Armor);
        Assert.Empty(DatabaseValidator.Validate(db));
    }

    [Fact]
    public void Changing_the_kind_clears_old_fields_and_unequips()
    {
        var folder = Sample("kind");
        var db = folder.Database;

        DatabaseEditing.SetKind(folder, 1, ItemKind.Medicine);           // the sword becomes medicine
        Assert.Null(db.Items[0].EquippableBy);
        Assert.Equal(0, db.Items[0].Attack);
        Assert.Equal(0, db.Actors[0].Equipment.Weapon);

        DatabaseEditing.SetKind(folder, 3, ItemKind.Shield);             // the potion becomes a shield
        Assert.Equal(0, db.Items[2].Hp);
        Assert.Equal([1, 2], db.Items[2].EquippableBy);

        DatabaseEditing.SetKind(folder, 2, ItemKind.Helmet);             // leather armor becomes a helmet
        Assert.Equal(0, db.Actors[0].Equipment.Armor);

        DatabaseEditing.SetEquippable(folder, 3, 2, allowed: false);
        db.Actors[1].Equipment.Shield = 3;
        Assert.Contains(DatabaseValidator.Validate(db), p => p.Message.Contains("Mia cannot equip Potion", StringComparison.Ordinal));
        DatabaseEditing.SetEquippable(folder, 3, 2, allowed: true);
        DatabaseEditing.SetEquippable(folder, 3, 2, allowed: false);     // taking it away unequips it
        Assert.Equal(0, db.Actors[1].Equipment.Shield);
    }

    [Fact]
    public void Database_errors_stop_the_build()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain is null)
        {
            Assert.Skip("cc65 not installed (run tools/setup-tools.ps1).");
        }
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory("database-build"), "Db", "Db.rfproj"), "Db");
        folder.Database.Items.Add(new Item { Name = "Lever", Kind = ItemKind.Switch });
        var number = folder.Database.Items.Count;                       // after the starter's items

        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));

        Assert.False(result.Success);
        Assert.Contains(result.Messages, m => m.ToString().Contains($"item {number} (Lever): a switch item needs a switch", StringComparison.Ordinal));
    }
}
