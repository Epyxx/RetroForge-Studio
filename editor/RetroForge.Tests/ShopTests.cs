// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The Shop and Inn commands: compilation, terms, the shop screen in Mesen.</summary>
public sealed partial class ShopTests
{
    private static Operand Const(int value) => new() { Value = value };

    /// <summary>The menu test project (actors Alex, Bo, Cy, Di; Potion, Old key, Sword, Shield, Ring) with an autorun scenario.</summary>
    private static ProjectFolder ShopProject(string workName, params EventCommand[] commands)
    {
        var folder = MenuTests.MenuProject(workName);
        var db = folder.Database;
        db.Items[2].Description = "A plain blade.";
        db.Items[3].Description = "Wood with an iron rim.";
        folder.Maps["map001"].Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Scenario", X = 2, Y = 2,
                Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = [.. commands, new EraseEvent()] }],
            },
        ];
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    private static (CompiledAssets? Assets, List<string> Errors) Compile(ProjectFolder folder)
    {
        var errors = new List<string>();
        return (AssetCompiler.Compile(folder, errors), errors);
    }

    private static void Has(string text, string part) =>
        Assert.True(text.Contains(part, StringComparison.Ordinal), $"missing: {part}\n{text}");

    private static string Listing(CompiledAssets assets) =>
        EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);

    [Fact]
    public void Shop_compiles_to_its_goods()
    {
        var folder = ShopProject("shop-bytecode",
            new Shop { Goods = [1, 3, 5] },
            new Shop { Kind = ShopKind.BuyOnly, Goods = [4] },
            new Shop { Kind = ShopKind.SellOnly, Goods = [1] });
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = Listing(assets);
        Assert.Contains("shop buy and sell [1 3 5]", listing);
        Assert.Contains("shop buy only [4]", listing);
        Assert.Contains("shop sell only []", listing);                  // a sell-only shop keeps no goods
    }

    [Fact]
    public void Shop_errors_name_the_problem()
    {
        var folder = ShopProject("shop-errors",
            new Shop(),
            new Shop { Goods = [1, 99] },
            new Shop { Goods = [3, 1, 3] },
            new Shop { Goods = [.. Enumerable.Range(0, 33).Select(i => 1 + i % 17)] },
            new Shop { Goods = [DatabaseEditing.Removed] },
            new Inn { Price = 1_000_000 });
        var (_, errors) = Compile(folder);
        var text = string.Join("\n", errors);
        var at = "Map 'map001' event 1 'Scenario' page 1, command";
        Has(text, $"{at} 1: shop: there are no goods to buy.");
        Has(text, $"{at} 2: shop: item 99 does not exist (the database has 17).");
        Has(text, $"{at} 3: shop: Sword is listed more than once.");
        Has(text, $"{at} 4: shop: 33 goods are more than 32.");
        Has(text, $"{at} 5: shop: the item was removed from the database.");
        Has(text, $"{at} 6: inn: the price 1000000 is outside 0-999,999.");
        Assert.Equal(1, errors.Count(e => e.Contains("command 4", StringComparison.Ordinal) && e.Contains("more than once", StringComparison.Ordinal)));
        Assert.Single(errors, e => e.Contains("command 6", StringComparison.Ordinal));   // the price is not reported again inside the inn
    }

    [Fact]
    public void Inn_compiles_like_the_commands_it_stands_for()
    {
        Inn[] inns =
        [
            new() { Price = 30 },
            new() { Price = 0 },
            new() { Price = 15, Stayed = [new SetSwitch { Id = 4 }], NotStayed = [new SetSwitch { Id = 5 }] },
        ];
        foreach (var inn in inns)
        {
            var folder = ShopProject("inn-bytecode", inn);
            var terms = folder.Database.Terms;
            var expected = ShopProject("inn-expected", [.. EventCompiler.InnCommands(inn, terms)]);
            var (assets, errors) = Compile(folder);
            var (reference, _) = Compile(expected);
            Assert.True(assets is not null && reference is not null, string.Join("\n", errors));
            Assert.Equal(Listing(reference), Listing(assets));
        }

        var paid = EventCompiler.InnCommands(new Inn { Price = 30, Stayed = [new SetSwitch { Id = 4 }] }, new Terms());
        Assert.Equal("A night's rest costs 30 G. Will you stay?", ((ShowText)paid[0]).Text);
        var choices = (ShowChoices)paid[1];
        Assert.Equal(["Stay", "Leave"], choices.Options.Select(o => o.Text));
        Assert.Equal(1, choices.Cancel);                                // B leaves
        var stay = (IfCommand)choices.Options[0].Commands.Single();
        Assert.Equal(30, ((GoldCondition)stay.Condition).Amount);
        Assert.Equal([typeof(ChangeGold), typeof(FadeScreen), typeof(RecoverAll), typeof(WaitCommand), typeof(FadeScreen), typeof(SetSwitch)],
            stay.Then.Select(c => c.GetType()));
        Assert.Equal("You don't have enough money.", ((ShowText)stay.Else![0]).Text);
        Assert.IsType<FadeScreen>(EventCompiler.InnCommands(new Inn { Price = 0 }, new Terms())[1] is ShowChoices free
            ? free.Options[0].Commands[0] : null);                      // free: no gold check
    }

    [Fact]
    public void Inn_and_shop_texts_are_checked_like_the_other_terms()
    {
        var folder = ShopProject("shop-terms", new Inn { Price = 5 });
        folder.Database.Terms.Owned = "WWWWWWWWWWWW";
        folder.Database.Terms.InnPrompt = "Rest for {price}? Λ";
        var (_, errors) = Compile(folder);
        var text = string.Join("\n", errors);
        Has(text, "Database, terms: \"Owned\": \"WWWWWWWWWWWW\" is");
        Has(text, "the menu has room for 9 cells (72 pixels).");
        Has(text, "Map 'map001' event 1 'Scenario' page 1, command 1, inn 1 (text)");   // the message is compiled with the inn

        var problems = DatabaseValidator.Validate(new DatabaseData { Terms = { ShopGreeting = new string('x', 41), InnPrompt = new string('y', 100) } });
        Assert.Contains(problems, p => p.Message == "Database, terms: \"Greeting\" has 41 characters; at most 40 are allowed.");
        Assert.DoesNotContain(problems, p => p.Message.Contains("Message ({price}", StringComparison.Ordinal));
    }

    [Fact]
    public void Inn_and_shop_message_terms_are_not_strips()
    {
        var folder = ShopProject("shop-strips");
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var texts = assets.Menu.Strips.Select(s => s.Text).ToList();
        Assert.Contains("Welcome! What can I do for you?", texts);
        Assert.DoesNotContain("You don't have enough money.", texts);
        Assert.Equal(CompiledMenu.NoStrip, assets.Menu.TermStrips[Terms.Catalog.ToList().FindIndex(t => t.Label == "Stay")]);
    }

    [Fact]
    public void Removing_an_item_renumbers_the_goods()
    {
        var folder = ShopProject("shop-renumber", new Shop { Goods = [1, 3, 5] });
        DatabaseEditing.RemoveItem(folder, 3);
        var shop = (Shop)folder.Maps["map001"].Events[0].Pages[0].Commands[0];
        Assert.Equal([1, DatabaseEditing.Removed, 4], shop.Goods);
    }

    [Fact]
    public void Engine_shop_constants_follow_the_layout_and_the_catalog()
    {
        var source = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", "shop.s"));
        var values = Constant().Matches(source).ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        var labels = Terms.Catalog.Select(t => t.Label).ToList();
        Assert.Equal(("Currency", "Buy command", "Sell command", "Leave command"),
            (labels[values["TERM_CURRENCY"]], labels[values["TERM_BUY"]], labels[values["TERM_BUY"] + 1], labels[values["TERM_BUY"] + 2]));
        Assert.Equal(("Greeting", "How many", "Thanks"), (labels[values["TERM_GREETING"]], labels[values["TERM_HOW_MANY"]], labels[values["TERM_THANKS"]]));

        var expected = new Dictionary<string, int>
        {
            ["HELP_X"] = MenuLayouts.ShopHelpX, ["HELP_Y"] = MenuLayouts.ShopHelpY, ["HELP_W"] = MenuLayouts.ShopHelpCells,
            ["LIST_WIN_X"] = MenuLayouts.ShopList.X, ["LIST_WIN_Y"] = MenuLayouts.ShopList.Y,
            ["LIST_WIN_W"] = MenuLayouts.ShopList.W, ["LIST_WIN_H"] = MenuLayouts.ShopList.H,
            ["ITEM_X"] = MenuLayouts.ShopItemX, ["ITEM_Y"] = MenuLayouts.ShopItemY, ["ROWS"] = MenuLayouts.ShopRows,
            ["HIGHLIGHT_W"] = MenuLayouts.ShopHighlightW, ["PRICE_RIGHT"] = MenuLayouts.PriceRight, ["PRICE_DIGITS"] = MenuLayouts.PriceDigits,
            ["MEMBER_X"] = MenuLayouts.ShopMemberX, ["MEMBER_Y"] = MenuLayouts.ShopMemberY, ["NAME_CELLS"] = MenuLayouts.NameCells,
            ["INFO_RIGHT"] = MenuLayouts.InfoRight, ["INFO_DIGITS"] = MenuLayouts.InfoDigits,
            ["OWNED_Y"] = MenuLayouts.OwnedY, ["EQUIPPED_Y"] = MenuLayouts.EquippedY,
            ["GOLD_RIGHT"] = MenuLayouts.ShopGoldRight, ["GOLD_Y"] = MenuLayouts.ShopGoldY, ["GOLD_DIGITS"] = MenuLayouts.GoldDigits,
            ["QTY_WIN_X"] = MenuLayouts.Quantity.X, ["QTY_WIN_Y"] = MenuLayouts.Quantity.Y,
            ["QTY_WIN_W"] = MenuLayouts.Quantity.W, ["QTY_WIN_H"] = MenuLayouts.Quantity.H,
            ["QTY_Y"] = MenuLayouts.QuantityY, ["QTY_COLON_X"] = MenuLayouts.QuantityColonX,
            ["QTY_RIGHT"] = MenuLayouts.QuantityRight, ["QTY_DIGITS"] = MenuLayouts.QuantityDigits,
            ["TOTAL_Y"] = MenuLayouts.TotalY, ["TOTAL_RIGHT"] = MenuLayouts.TotalRight, ["TOTAL_DIGITS"] = MenuLayouts.TotalDigits,
            ["TOTAL_CURRENCY_X"] = MenuLayouts.TotalCurrencyX, ["MAX_GOODS"] = Shop.MaxGoods,
        };
        foreach (var (name, value) in expected)
        {
            Assert.True(values.TryGetValue(name, out var engine) && engine == value, $"{name}: engine {engine}, layout {value}");
        }
    }

    /// <summary>Phase 4: buying (quantity, limits by gold), selling (half price, key items not), counts and who can equip – like ShopScreens.</summary>
    [Fact]
    public void Shop_works_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        int[] goods = [1, 3, 4, 5];
        var folder = ShopProject("engine-shop",
            new ChangeGold { Amount = Const(300) },
            new ChangeItems { Item = 1, Amount = Const(2) },
            new ChangeItems { Item = 2, Amount = Const(1) },
            new ChangeItems { Item = 3, Amount = Const(1) },
            new Shop { Goods = [.. goods] });
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));

        var state = GameState.NewGame(folder.Database, assets.Menu);
        state.Gold += 300;
        state.ChangeItems(1, 2);
        state.ChangeItems(2, 1);
        state.ChangeItems(3, 1);
        var shop = new ShopScreens(assets.Menu, assets.Window, state, ShopKind.BuyAndSell, goods);

        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var steps = new StringBuilder();
        var expected = new List<(byte[] Tiles, byte[] Map)>();
        void Step(string keys)
        {
            if (keys.Length == 0)
            {
                shop.Open();
            }
            foreach (var key in keys)
            {
                shop.Press(key);
            }
            expected.Add(([.. shop.Canvas.Tiles], shop.Canvas.MapBytes()));
            steps.Append(FormattableString.Invariant($"{{ keys = \"{keys}\", tiles = {Fnv(shop.Canvas.Tiles)}, map = {Fnv(shop.Canvas.MapBytes())} }}, "));
        }
        Step("");                       // the shop opens by itself
        Step("a");                      // buy: the goods
        Step("dd");                     // Shield: only Alex can equip it
        Step("u");                      // Sword: owned 1, equipped 1
        Step("a");                      // how many (at most 3 for 350 gold)
        Step("uuu");                    // 3 (no more)
        Step("rd");                     // 3, then 2
        Step("a");                      // bought: 150 gold left, the Ring is too expensive now
        Step("b");                      // the commands
        Step("da");                     // sell: Potion, Old key (no price), Sword
        Step("dda");                    // how many Swords
        Step("r");                      // all 3
        Step("a");                      // sold: the list shrinks, the cursor moves up
        Step("b");
        Assert.False(shop.Closed);
        var prefix = "EXPECTED = { steps = { " + steps + "} }\n";

        var run = EngineBuildTests.RunScript(toolchain, result, "menu_steps_test.lua", prefix);
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "shop");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{MenuTests.CanvasDifferences(run.Output, expected)}\n{run.Output}");

        var lines = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        byte[] Hex(string key) => Convert.FromHexString(lines.Single(l => l.StartsWith(key + " ", StringComparison.Ordinal))[(key.Length + 1)..]);
        Assert.Equal(300, state.Gold);
        Assert.Equal(state.Gold, BitConverter.ToInt32(Hex("GOLD")));
        Assert.Equal(state.Items.Take(16).Select(i => (byte)i), Hex("ITEMS"));
    }

    [GeneratedRegex(@"^(\w+)\s*=\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex Constant();
}
