// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Compression;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Menus;

/// <summary>One line of menu text, pre-rendered (<see cref="VwfRenderer.RenderStrip"/>).</summary>
public sealed record MenuStrip(string Text, int Cells, byte[] Tiles);

/// <summary>Everything the menu screens need from the build: text strips, digits, palettes, lookup tables.</summary>
public sealed class CompiledMenu
{
    public const int NoStrip = 0xFFFF;

    public required IReadOnlyList<MenuStrip> Strips { get; init; }
    /// <summary><see cref="MenuCompiler.DigitChars"/> × 2 tiles (upper, lower) × 16 bytes.</summary>
    public required byte[] Digits { get; init; }
    /// <summary>BG3 palettes 2 (cursor row) and 3 (not available) for CGRAM 8-15.</summary>
    public required ushort[] Palettes { get; init; }
    /// <summary>Strip of each term (<see cref="Terms.Catalog"/> order).</summary>
    public required IReadOnlyList<int> TermStrips { get; init; }
    /// <summary>Strip of each actor's database name.</summary>
    public required IReadOnlyList<int> ActorNameStrips { get; init; }
    public required IReadOnlyList<int> ItemNameStrips { get; init; }
    /// <summary>Strip of each item's description, or <see cref="NoStrip"/>.</summary>
    public required IReadOnlyList<int> ItemDescriptionStrips { get; init; }
    /// <summary>Strip of each map's name (map index order), or <see cref="NoStrip"/>.</summary>
    public required IReadOnlyList<int> MapNameStrips { get; init; }
    /// <summary>Strip of each skill's name (battle skill list).</summary>
    public IReadOnlyList<int> SkillNameStrips { get; init; } = [];
    /// <summary>Strip of each skill's description, or <see cref="NoStrip"/>.</summary>
    public IReadOnlyList<int> SkillDescriptionStrips { get; init; } = [];
    /// <summary>Strip of each state's name, or <see cref="NoStrip"/>.</summary>
    public IReadOnlyList<int> StateNameStrips { get; init; } = [];
    /// <summary>
    /// Every name an actor can have (database names and Change name names) with its strip: a
    /// loaded save finds its names' strips here, since strip numbers change from build to build.
    /// </summary>
    public required IReadOnlyList<(string Name, int Strip)> NameStrips { get; init; }

    /// <summary>Layout scripts of the menu screens: main, items, equipment, status, shop, save, title, quit, game over, skills (<see cref="MenuLayouts"/>).</summary>
    public IReadOnlyList<byte[]> Layouts { get; set; } = [];

    /// <summary>The main menu's commands in their order.</summary>
    public IReadOnlyList<MainMenuCommand> Commands { get; init; } = new MenuSettings().Commands;

    /// <summary>Where the title's command window is.</summary>
    public WindowPosition TitlePosition { get; init; }

    /// <summary>Row of the first title command.</summary>
    public int TitleRow => MenuLayouts.TitleCommandRow(TitlePosition);

    public int StripIndex(string text) => Strips.ToList().FindIndex(s => s.Text == text);

    /// <summary>
    /// Strips wider than this are stored RFLZ-compressed (descriptions, shown one at a time);
    /// narrower ones (names and terms, drawn by the dozen in lists) raw, so they copy fast.
    /// </summary>
    public const int MaxRawCells = 16;

    /// <summary>Bit 7 of a strip's cell count in the table: the strip is compressed.</summary>
    public const int CompressedFlag = 0x80;

    public static bool IsCompressed(MenuStrip strip) => strip.Cells > MaxRawCells;

    /// <summary>Blobs "menu_strip{n}" (tiles, raw or RFLZ) and "menu_digits".</summary>
    public IEnumerable<AssetBlob> Blobs()
    {
        for (var i = 0; i < Strips.Count; i++)
        {
            yield return new AssetBlob(StripBlob(i), IsCompressed(Strips[i]) ? Rflz.Compress(Strips[i].Tiles) : Strips[i].Tiles);
        }
        yield return new AssetBlob("menu_digits", Digits);
    }

    public static string StripBlob(int index) => FormattableString.Invariant($"menu_strip{index}");
}

/// <summary>
/// Collects the texts menus show (terms, actor names including every name a <see cref="ChangeName"/>
/// command gives, item names and descriptions), renders each once as a strip and derives the
/// menu palettes from the window skin.
/// </summary>
public static class MenuCompiler
{
    /// <summary>A strip is at most this many cells wide (a full-width window's inside is 30).</summary>
    public const int MaxStripCells = 30;

    /// <summary>Characters of the fixed-width digit cells, in table order.</summary>
    public const string DigitChars = "0123456789 -/:";

    /// <summary>The menu texts in strip order without repeats, with the first place each comes from.</summary>
    public static List<(string Text, string Where)> StripTexts(ProjectFolder folder)
    {
        var db = folder.Database;
        var texts = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string text, string where)
        {
            if (text.Length > 0 && seen.Add(text))
            {
                texts.Add((text, where));
            }
        }
        foreach (var term in Terms.Catalog.Where(t => t.IsStrip))
        {
            Add(term.Get(db.Terms), $"Database, terms: \"{term.Label}\"");
        }
        for (var i = 0; i < db.Actors.Count; i++)
        {
            Add(db.Actors[i].Name, FormattableString.Invariant($"Database, actor {i + 1} ({db.Actors[i].Name})"));
        }
        foreach (var change in AudioEditing.Commands(folder).OfType<ChangeName>())
        {
            Add(change.Name, $"Change name \"{change.Name}\"");
        }
        for (var i = 0; i < db.Items.Count; i++)
        {
            Add(db.Items[i].Name, FormattableString.Invariant($"Database, item {i + 1} ({db.Items[i].Name})"));
        }
        for (var i = 0; i < db.Items.Count; i++)
        {
            Add(db.Items[i].Description, FormattableString.Invariant($"Database, item {i + 1} ({db.Items[i].Name}), description"));
        }
        foreach (var (key, map) in folder.Maps)
        {
            Add(map.Name, $"Map '{key}', name");
        }
        for (var i = 0; i < db.Skills.Count; i++)
        {
            Add(db.Skills[i].Name, FormattableString.Invariant($"Database, skill {i + 1} ({db.Skills[i].Name})"));
        }
        for (var i = 0; i < db.Skills.Count; i++)
        {
            Add(db.Skills[i].Description, FormattableString.Invariant($"Database, skill {i + 1} ({db.Skills[i].Name}), description"));
        }
        for (var i = 0; i < db.States.Count; i++)
        {
            Add(db.States[i].Name, FormattableString.Invariant($"Database, state {i + 1} ({db.States[i].Name})"));
        }
        return texts;
    }

    /// <summary>Strip number of a text (as <see cref="StripTexts"/> orders them), or <see cref="CompiledMenu.NoStrip"/>.</summary>
    public static int StripIndex(ProjectFolder folder, string text)
    {
        var index = StripTexts(folder).FindIndex(t => t.Text == text);
        return index < 0 ? CompiledMenu.NoStrip : index;
    }

    public static CompiledMenu? Compile(ProjectFolder folder, CompiledFont font, WindowSkin skin, ICollection<string> errors)
    {
        var errorCount = errors.Count;
        var strips = new List<MenuStrip>();
        foreach (var (text, where) in StripTexts(folder))
        {
            var missing = text.Where(c => c is < ' ' or > (char)0xFF || !font.Has((byte)c)).Distinct().ToList();
            if (missing.Count > 0)
            {
                errors.Add($"{where}: the font has no glyph for {string.Join(", ", missing.Select(c => $"'{c}'"))}.");
                continue;
            }
            var (tiles, cells) = VwfRenderer.RenderStrip(Encoding.Latin1.GetBytes(text), font);
            if (cells > MaxStripCells)
            {
                errors.Add(FormattableString.Invariant($"{where}: \"{text}\" is {text.Sum(c => font.Advances[c])} pixels wide; at most {MaxStripCells * 8} fit into a menu window."));
            }
            strips.Add(new MenuStrip(text, cells, tiles));
        }
        if (errors.Count > errorCount)
        {
            return null;
        }

        var digits = DigitChars.SelectMany(c => VwfRenderer.RenderCell((byte)c, font)).ToArray();
        int Strip(string text) => text.Length == 0 ? CompiledMenu.NoStrip : strips.FindIndex(s => s.Text == text);
        var db = folder.Database;
        var menu = new CompiledMenu
        {
            Strips = strips,
            Digits = digits,
            Palettes = Palettes(skin.Palette),
            TermStrips = [.. Terms.Catalog.Select(t => t.IsStrip ? Strip(t.Get(db.Terms)) : CompiledMenu.NoStrip)],
            ActorNameStrips = [.. db.Actors.Select(a => Strip(a.Name))],
            ItemNameStrips = [.. db.Items.Select(i => Strip(i.Name))],
            ItemDescriptionStrips = [.. db.Items.Select(i => Strip(i.Description))],
            MapNameStrips = [.. folder.Maps.Values.Select(m => Strip(m.Name))],
            SkillNameStrips = [.. db.Skills.Select(k => Strip(k.Name))],
            SkillDescriptionStrips = [.. db.Skills.Select(k => Strip(k.Description))],
            StateNameStrips = [.. db.States.Select(k => Strip(k.Name))],
            NameStrips = [.. db.Actors.Select(a => a.Name).Concat(AudioEditing.Commands(folder).OfType<ChangeName>().Select(c => c.Name))
                .Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).Select(n => (n, Strip(n))).Where(e => e.Item2 >= 0)],
            Commands = [.. folder.Project.Menu.Commands.Where(Enum.IsDefined).Distinct()],
            TitlePosition = Enum.IsDefined(folder.Project.TitleScreen.CommandPosition) ? folder.Project.TitleScreen.CommandPosition : WindowPosition.Bottom,
        };
        menu.Layouts =
        [
            MenuLayouts.MainScript(menu, db.Terms), MenuLayouts.ItemsScript(menu),
            MenuLayouts.EquipScript(menu, db.Terms), MenuLayouts.StatusScript(menu, db.Terms),
            MenuLayouts.ShopScript(menu, db.Terms), MenuLayouts.SaveScript(menu),
            MenuLayouts.TitleScript(menu, db.Terms), MenuLayouts.QuitScript(menu, db.Terms), MenuLayouts.GameOverScript(menu, db.Terms),
            MenuLayouts.SkillsScript(menu, db.Terms),
        ];
        return menu;
    }

    /// <summary>
    /// Palette 2: the window colors with a background a quarter of the way to the text color
    /// (the cursor row); palette 3: the text halfway to the background (not available).
    /// </summary>
    public static ushort[] Palettes(ushort[] window)
    {
        var (text, shadow, background) = (window[1], window[2], window[3]);
        return [0, text, shadow, Mix(background, text, 1, 4), 0, Mix(text, background, 1, 2), shadow, background];
    }

    /// <summary>a + (b − a) · num / den per 5-bit channel, rounded.</summary>
    private static ushort Mix(ushort a, ushort b, int num, int den)
    {
        var result = 0;
        for (var shift = 0; shift < 15; shift += 5)
        {
            var ca = a >> shift & 0x1F;
            var cb = b >> shift & 0x1F;
            var c = (int)Math.Round(ca + (cb - ca) * num / (double)den, MidpointRounding.AwayFromZero);
            result |= Math.Clamp(c, 0, 31) << shift;
        }
        return (ushort)result;
    }
}
