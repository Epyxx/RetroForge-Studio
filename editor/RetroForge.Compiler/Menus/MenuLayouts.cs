// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Menus;

/// <summary>A rectangle of cells.</summary>
public readonly record struct CellRect(int X, int Y, int W, int H);

/// <summary>
/// The layout of the main menu screens in cells (32 × 28). The fixed parts (windows and terms)
/// become layout scripts in ROM that the engine draws with Menu_Draw; the places of the values
/// (names, numbers, lists) are the same constants in engine/logic/mainmenu.s. Every field has a
/// width limit the build checks, so texts never run into their neighbours.
/// </summary>
public static class MenuLayouts
{
    // --- main screen ---
    public static readonly CellRect Commands = new(0, 0, 9, 12);
    public const int CommandX = 2, CommandY = 1, CommandCells = 7;
    public static readonly CellRect Gold = new(0, 22, 9, 6);
    public const int CurrencyX = 1, CurrencyY = 23, GoldRight = 7, GoldY = 25, GoldDigits = 7, CurrencyCells = 7;
    public static readonly CellRect Party = new(9, 0, 23, 28);
    /// <summary>First cell row of each member's block (6 rows: name and level, HP, MP).</summary>
    public const int MemberY = 2, MemberRows = 6;
    public const int MemberHighlightX = 10, MemberHighlightW = 21;
    public const int SpriteX = 10;
    public const int NameX = 13, NameCells = 10;
    public const int LevelTermX = 24, LevelTermCells = 4, LevelRight = 29, LevelDigits = 2;
    public const int GaugeTermX = 13, GaugeTermCells = 5, GaugeRight = 22, GaugeDigits = 4, SlashX = 23, GaugeMaxRight = 27;
    /// <summary>A member's state with the highest priority stands in place of its level.</summary>
    public const int StateX = LevelTermX, StateCells = 7;

    // --- items ---
    public static readonly CellRect Description = new(0, 0, 32, 4);
    public const int DescriptionX = 1, DescriptionY = 1;
    public static readonly CellRect ItemList = new(0, 4, 32, 24);
    public const int ItemX = 2, ItemY = 5, ItemRows = 11, ItemHighlightW = 29, ItemNameCells = 23, ColonX = 26, CountRight = 28, CountDigits = 2;

    // --- equipment ---
    public static readonly CellRect EquipActor = new(0, 0, 32, 4);
    public const int EquipNameX = 1, EquipNameY = 1;
    public static readonly CellRect EquipParameters = new(0, 4, 14, 12);
    public const int ParameterTermX = 1, ParameterY = 5, ParameterTermCells = 7, ParameterRight = 9, PreviewRight = 13, ParameterDigits = 3;
    public static readonly CellRect EquipSlots = new(14, 4, 18, 12);
    public const int SlotTermX = 16, SlotY = 5, SlotTermCells = 6, SlotItemX = 22, SlotItemCells = 8, SlotHighlightW = 16;
    public static readonly CellRect EquipItems = new(0, 16, 32, 12);
    public const int EquipItemX = 2, EquipItemY = 17, EquipItemRows = 5, EquipItemHighlightW = 29;

    // --- status ---
    public static readonly CellRect Status = new(0, 0, 32, 28);
    public const int StatusNameX = 2, StatusNameY = 1;
    public const int StatusLevelTermX = 16, StatusLevelRight = 21;
    public const int StatusTermX = 2, StatusHpY = 4, StatusMpY = 6, StatusGaugeRight = 11, StatusSlashX = 12, StatusGaugeMaxRight = 16;
    public const int StatusExpY = 9, StatusNextY = 11, StatusExpRight = 16, StatusExpDigits = 7, StatusTermCells = 7;
    public const int StatusParameterY = 14, StatusParameterRight = 13;
    public const int StatusSlotX = 16, StatusSlotY = 14, StatusSlotItemX = 22;
    /// <summary>The member's states (id order), one per two rows.</summary>
    public const int StatusStateX = 19, StatusStateY = 4, StatusStateRows = 4;

    // --- skills (the description, the member with its MP, the skills it knows) ---
    public static readonly CellRect SkillActor = new(0, 4, 32, 4);
    public const int SkillNameX = 1, SkillNameY = 5, SkillMpTermX = 17, SkillMpRight = 25, SkillSlashX = 26, SkillMpMaxRight = 30;
    public static readonly CellRect SkillList = new(0, 8, 32, 20);
    public const int SkillX = 2, SkillY = 9, SkillRows = 9, SkillHighlightW = 29, SkillCostRight = 28, SkillCostDigits = 3;

    // --- shop ---
    public static readonly CellRect ShopHelp = new(0, 0, 32, 4);
    public const int ShopHelpX = 1, ShopHelpY = 1, ShopHelpCells = 30;
    /// <summary>The list of commands, goods or the inventory: name and price per row.</summary>
    public static readonly CellRect ShopList = new(0, 4, 32, 14);
    public const int ShopItemX = 2, ShopItemY = 5, ShopRows = 6, ShopHighlightW = 30, PriceRight = 30, PriceDigits = 5;
    /// <summary>The members' names, in the window palette if they can equip the item under the cursor.</summary>
    public static readonly CellRect ShopParty = new(0, 18, 12, 10);
    public const int ShopMemberX = 1, ShopMemberY = 19;
    public static readonly CellRect ShopInfo = new(12, 18, 11, 10);
    public const int InfoTermX = 13, OwnedY = 19, EquippedY = 23, InfoRight = 21, InfoDigits = 2, InfoCells = 9;
    public static readonly CellRect ShopGold = new(23, 18, 9, 10);
    public const int ShopCurrencyX = 24, ShopCurrencyY = 19, ShopGoldRight = 30, ShopGoldY = 21;
    /// <summary>Over the lower part of the list (from a row's top) while the quantity is chosen.</summary>
    public static readonly CellRect Quantity = new(0, 11, 32, 7);
    public const int QuantityY = 12, QuantityColonX = 27, QuantityRight = 30, QuantityDigits = 2;
    public const int TotalY = 14, TotalRight = 22, TotalDigits = 7, TotalCurrencyX = 24;

    // --- save screen ---
    public static readonly CellRect SaveHelp = new(0, 0, 32, 4);
    /// <summary>The files: one list row of 7 cell rows each (a line with the leader, a line with the place and time).</summary>
    public static readonly CellRect SaveFiles = new(0, 4, 32, 24);
    public const int FileX = 2, FileY = 5, FileStep = 7, FileHighlightW = 30;
    /// <summary>"File" (at most 5 cells), its number one cell after it, then the leader's name.</summary>
    public const int FileTermCells = 5, FileNameX = 10, FileLevelTermX = 22, FileLevelRight = 28;
    public const int FileMapCells = 12, FileTimeRight = 28;

    // --- title screen (over the picture on BG1) ---
    /// <summary>The title's command window at the bottom (the default position).</summary>
    public static readonly CellRect TitleCommands = new(10, 19, 12, 6);
    public const int TitleCommandX = 12, TitleCommandY = 20, TitleHighlightW = 10, TitleCommandCells = 8;

    /// <summary>The battle's windows (engine/logic/fight.s): command words and skill names in their lists.</summary>
    public const int BattleCommandCells = 7, BattleSkillCells = 24;

    /// <summary>The title's command window at a position (bottom, middle or top of the screen).</summary>
    public static CellRect TitleWindow(WindowPosition position) => TitleCommands with
    {
        Y = position switch { WindowPosition.Middle => 11, WindowPosition.Top => 3, _ => TitleCommands.Y },
    };

    /// <summary>Row of the first title command (New game) for a window position.</summary>
    public static int TitleCommandRow(WindowPosition position) => TitleWindow(position).Y + TitleCommandY - TitleCommands.Y;

    // --- quit (main menu): to the title or back ---
    public static readonly CellRect QuitWindow = new(9, 11, 14, 6);
    public const int QuitX = 11, QuitY = 12, QuitHighlightW = 12, QuitCells = 10;

    // --- game over: the term centered in a window ---
    public const int GameOverY = 12;

    /// <summary>The four parameters menus show (Max HP and Max MP appear as HP and MP).</summary>
    public static readonly Parameter[] ShownParameters = [Parameter.Attack, Parameter.Defense, Parameter.Mind, Parameter.Agility];

    /// <summary>The term of a main menu command.</summary>
    public static string CommandTerm(Terms t, MainMenuCommand command) => command switch
    {
        MainMenuCommand.Items => t.Items,
        MainMenuCommand.Equipment => t.Equip,
        MainMenuCommand.Status => t.Status,
        MainMenuCommand.Save => t.Save,
        MainMenuCommand.Skills => t.SkillCommand,
        _ => t.Quit,
    };

    /// <summary>Checks the main menu's commands: at least one, each at most once.</summary>
    public static void ValidateCommands(IReadOnlyList<MainMenuCommand> commands, ICollection<string> errors)
    {
        if (commands.Count == 0)
        {
            errors.Add("Game settings, main menu: the main menu needs at least one command.");
        }
        foreach (var command in commands.Where(c => !Enum.IsDefined(c)).Distinct())
        {
            errors.Add(FormattableString.Invariant($"Game settings, main menu: command {(int)command} does not exist."));
        }
        foreach (var command in commands.Where(Enum.IsDefined).GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            errors.Add($"Game settings, main menu: the command \"{command}\" is in the list more than once.");
        }
    }

    // --- layout scripts (Menu_Draw) ---

    public static byte[] MainScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        s.Window(Commands);
        for (var i = 0; i < menu.Commands.Count; i++)
        {
            s.Strip(CommandTerm(terms, menu.Commands[i]), CommandX, CommandY + 2 * i);
        }
        s.Window(Gold);
        s.Strip(terms.Currency, CurrencyX, CurrencyY);
        s.Window(Party);
        return s.End();
    }

    public static byte[] ItemsScript(CompiledMenu menu)
    {
        var s = new ScriptBuilder(menu);
        s.Window(Description);
        s.Window(ItemList);
        return s.End();
    }

    public static byte[] SkillsScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        s.Window(Description);
        s.Window(SkillActor);
        s.Strip(terms.Mp, SkillMpTermX, SkillNameY);
        s.Window(SkillList);
        return s.End();
    }

    public static byte[] EquipScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        s.Window(EquipActor);
        s.Window(EquipParameters);
        for (var i = 0; i < ShownParameters.Length; i++)
        {
            s.Strip(terms[ShownParameters[i]], ParameterTermX, ParameterY + 2 * i);
        }
        s.Window(EquipSlots);
        foreach (var slot in Enum.GetValues<EquipSlot>())
        {
            s.Strip(terms[slot], SlotTermX, SlotY + 2 * (int)slot);
        }
        s.Window(EquipItems);
        return s.End();
    }

    public static byte[] StatusScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        s.Window(Status);
        s.Strip(terms.Level, StatusLevelTermX, StatusNameY);
        s.Strip(terms.Hp, StatusTermX, StatusHpY);
        s.Strip(terms.Mp, StatusTermX, StatusMpY);
        s.Strip(terms.Exp, StatusTermX, StatusExpY);
        s.Strip(terms.Next, StatusTermX, StatusNextY);
        for (var i = 0; i < ShownParameters.Length; i++)
        {
            s.Strip(terms[ShownParameters[i]], StatusTermX, StatusParameterY + 2 * i);
        }
        foreach (var slot in Enum.GetValues<EquipSlot>())
        {
            s.Strip(terms[slot], StatusSlotX, StatusSlotY + 2 * (int)slot);
        }
        return s.End();
    }

    public static byte[] ShopScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        s.Window(ShopHelp);
        s.Window(ShopList);
        s.Window(ShopParty);
        s.Window(ShopInfo);
        s.Strip(terms.Owned, InfoTermX, OwnedY);
        s.Strip(terms.Equipped, InfoTermX, EquippedY);
        s.Window(ShopGold);
        s.Strip(terms.Currency, ShopCurrencyX, ShopCurrencyY);
        return s.End();
    }

    public static byte[] SaveScript(CompiledMenu menu)
    {
        var s = new ScriptBuilder(menu);
        s.Window(SaveHelp);
        s.Window(SaveFiles);
        return s.End();
    }

    public static byte[] TitleScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        s.Window(TitleWindow(menu.TitlePosition));
        s.Strip(terms.NewGame, TitleCommandX, menu.TitleRow);
        s.Strip(terms.Continue, TitleCommandX, menu.TitleRow + 2);
        return s.End();
    }

    public static byte[] QuitScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        s.Window(QuitWindow);
        s.Strip(terms.ToTitle, QuitX, QuitY);
        s.Strip(terms.Cancel, QuitX, QuitY + 2);
        return s.End();
    }

    /// <summary>The game over window: as wide as its term plus a margin, in the middle.</summary>
    public static CellRect GameOverWindow(CompiledMenu menu, Terms terms)
    {
        var index = menu.StripIndex(terms.GameOver);
        var width = (index < 0 ? 0 : menu.Strips[index].Cells) + 4;
        return new CellRect((32 - width) / 2, GameOverY, width, 4);
    }

    public static byte[] GameOverScript(CompiledMenu menu, Terms terms)
    {
        var s = new ScriptBuilder(menu);
        var window = GameOverWindow(menu, terms);
        s.Window(window);
        s.Strip(terms.GameOver, window.X + 2, window.Y + 1);
        return s.End();
    }

    /// <summary>The shop's commands, in order.</summary>
    public static IReadOnlyList<string> ShopCommandTerms(Terms t) => [t.Buy, t.Sell, t.ShopLeave];

    /// <summary>
    /// Checks that every text fits its field; the messages name the text, its width and the room.
    /// </summary>
    public static void Validate(CompiledMenu menu, ProjectFolder folder, ICollection<string> errors)
    {
        var db = folder.Database;
        void Fit(string text, int cells, string what)
        {
            var index = menu.StripIndex(text);
            if (index >= 0 && menu.Strips[index].Cells > cells)
            {
                errors.Add(FormattableString.Invariant(
                    $"{what}: \"{text}\" is {menu.Strips[index].Cells} cells ({menu.Strips[index].Cells * 8} pixels) wide; the menu has room for {cells} cells ({cells * 8} pixels)."));
            }
        }
        ValidateCommands(folder.Project.Menu.Commands, errors);
        if (!Enum.IsDefined(folder.Project.TitleScreen.CommandPosition))
        {
            errors.Add(FormattableString.Invariant($"Game settings, title screen: window position {(int)folder.Project.TitleScreen.CommandPosition} does not exist."));
        }
        var t = db.Terms;
        foreach (var (label, text) in new[] { ("Items command", t.Items), ("Skill command", t.SkillCommand), ("Equipment command", t.Equip),
                     ("Status command", t.Status), ("Save command", t.Save), ("Quit command", t.Quit) })
        {
            Fit(text, CommandCells, $"Database, terms: \"{label}\"");
        }
        Fit(t.Currency, CurrencyCells, "Database, terms: \"Currency\"");
        Fit(t.Level, LevelTermCells, "Database, terms: \"Level\"");
        Fit(t.Hp, GaugeTermCells, "Database, terms: \"HP\"");
        Fit(t.Mp, GaugeTermCells, "Database, terms: \"MP\"");
        Fit(t.Exp, StatusTermCells, "Database, terms: \"Experience\"");
        Fit(t.Next, StatusTermCells, "Database, terms: \"Next level\"");
        Fit(t.Remove, EquipItemHighlightW - 2, "Database, terms: \"Remove equipment\"");
        foreach (var (label, text) in new[] { ("Buy command", t.Buy), ("Sell command", t.Sell), ("Leave command", t.ShopLeave) })
        {
            Fit(text, ShopHighlightW - 2, $"Database, terms: \"{label}\"");
        }
        Fit(t.NewGame, TitleCommandCells, "Database, terms: \"New game\"");
        Fit(t.Continue, TitleCommandCells, "Database, terms: \"Continue\"");
        Fit(t.ToTitle, QuitCells, "Database, terms: \"Quit: to title\"");
        Fit(t.Cancel, QuitCells, "Database, terms: \"Quit: cancel\"");
        Fit(t.GameOver, 28, "Database, terms: \"Game over\"");
        Fit(t.File, FileTermCells, "Database, terms: \"File\"");
        Fit(t.Empty, FileHighlightW - FileNameX, "Database, terms: \"Empty file\"");
        foreach (var (label, text) in new[] { ("Save which file", t.SaveWhich), ("Load which file", t.LoadWhich), ("Saved", t.Saved) })
        {
            Fit(text, ShopHelpCells, $"Database, terms: \"{label}\"");
        }
        foreach (var (key, map) in folder.Maps)
        {
            Fit(map.Name, FileMapCells, $"Map '{key}', name");
        }
        Fit(t.Owned, InfoCells, "Database, terms: \"Owned\"");
        Fit(t.Equipped, InfoCells, "Database, terms: \"Equipped\"");
        foreach (var (label, text) in new[] { ("Greeting", t.ShopGreeting), ("How many", t.ShopHowMany), ("Thanks", t.ShopThanks) })
        {
            Fit(text, ShopHelpCells, $"Database, terms: \"{label}\"");
        }
        foreach (var parameter in ShownParameters)
        {
            Fit(t[parameter], ParameterTermCells, $"Database, terms: \"{parameter}\"");
        }
        foreach (var slot in Enum.GetValues<EquipSlot>())
        {
            Fit(t[slot], SlotTermCells, $"Database, terms: \"{slot}\"");
        }
        for (var i = 0; i < db.Actors.Count; i++)
        {
            Fit(db.Actors[i].Name, NameCells, FormattableString.Invariant($"Database, actor {i + 1}"));
        }
        foreach (var change in Core.Editing.AudioEditing.Commands(folder).OfType<ChangeName>())
        {
            Fit(change.Name, NameCells, "Change name");
        }
        for (var i = 0; i < db.Items.Count; i++)
        {
            var item = db.Items[i];
            Fit(item.Name, item.IsEquipment ? SlotItemCells : ItemNameCells, FormattableString.Invariant($"Database, item {i + 1}"));
        }
        foreach (var (label, text) in new[] { ("Fight command", t.Fight), ("Escape command", t.Escape), ("Attack command", t.AttackCommand),
                     ("Skill command", t.SkillCommand), ("Defend command", t.DefendCommand), ("Items command", t.Items) })
        {
            Fit(text, BattleCommandCells, $"Database, terms: \"{label}\" (battle)");
        }
        for (var i = 0; i < db.Skills.Count; i++)
        {
            Fit(db.Skills[i].Name, BattleSkillCells, FormattableString.Invariant($"Database, skill {i + 1}"));
        }
        for (var i = 0; i < db.States.Count; i++)
        {
            Fit(db.States[i].Name, StateCells, FormattableString.Invariant($"Database, state {i + 1}"));
        }
    }

    /// <summary>Layout script bytes (see engine/logic/menu.s).</summary>
    private sealed class ScriptBuilder(CompiledMenu menu)
    {
        private readonly List<byte> _bytes = [];

        public void Window(CellRect r) => _bytes.AddRange([1, (byte)r.X, (byte)r.Y, (byte)r.W, (byte)r.H]);

        public void Strip(string text, int x, int y)
        {
            var index = menu.StripIndex(text);
            if (index >= 0)
            {
                _bytes.AddRange([3, (byte)x, (byte)y, (byte)index, (byte)(index >> 8)]);
            }
        }

        public byte[] End() => [.. _bytes, 0];
    }
}
