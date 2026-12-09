// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>An enemy of a compiled troop: its id, the cells of its battler and its name in battle.</summary>
public sealed record TroopSlot(int Enemy, int X, int Y, int W, int H, string Name);

/// <summary>A troop's enemies as one BG2 picture: tiles for VRAM $4000, the tilemap rows, palettes 5-7.</summary>
public sealed record CompiledTroop(int Id, BgGraphics Graphics, IReadOnlyList<TroopSlot> Slots)
{
    /// <summary>The priority bit puts the enemies (BG2) in front of the background (BG1) in mode 1.</summary>
    public const ushort Priority = 0x2000;

    /// <summary>The BG2 tilemap rows 0-17 (32 words each, all with the priority bit); empty cells show tile 0.</summary>
    public byte[] MapBytes()
    {
        var bytes = new byte[Troop.AreaColumns * Troop.AreaRows * 2];
        for (var i = 0; i < Graphics.Cells.Length; i++)
        {
            var word = (ushort)(Graphics.Cells[i].Encode() | Priority);
            bytes[i * 2] = (byte)word;
            bytes[i * 2 + 1] = (byte)(word >> 8);
        }
        return bytes;
    }

    /// <summary>CGRAM 80-127 (BG palettes 5-7; missing ones black).</summary>
    public byte[] PaletteBytes() => BattleCompiler.Palettes(Graphics, BattleCompiler.TroopPalettes);
}

/// <summary>A troop's share of the battle screen: tiles and palettes of its enemies, bytes of its battle events.</summary>
public sealed record TroopBudget(int Tiles, int Palettes, int EventBytes);

/// <summary>A battle background: a 256 × 224 picture on BG1 (tiles from VRAM $0000, palettes 1-4).</summary>
public sealed record BattleBackground(string Path, BgGraphics Graphics)
{
    /// <summary>The BG1 tilemap (32 × 32 words; rows below the picture are 0).</summary>
    public byte[] MapBytes()
    {
        var map = new byte[32 * 32 * 2];
        for (var i = 0; i < Graphics.Cells.Length; i++)
        {
            var word = Graphics.Cells[i].Encode();
            map[i * 2] = (byte)word;
            map[i * 2 + 1] = (byte)(word >> 8);
        }
        return map;
    }

    /// <summary>CGRAM 16-79 (BG palettes 1-4; missing ones black).</summary>
    public byte[] PaletteBytes() => BattleCompiler.Palettes(Graphics, BattleCompiler.BackgroundPalettes);
}

/// <summary>
/// Battle graphics and music from the build (see BattleCompiler): the backgrounds (the game's
/// first, then the maps' own), the battle and victory songs, the troops and the sprites.
/// </summary>
public sealed record CompiledBattle(IReadOnlyList<BattleBackground> Backgrounds, int Song, int VictorySong,
    IReadOnlyList<CompiledTroop> Troops, byte[] SpriteTiles, ushort[] SpritePalette)
{
    /// <summary>A map whose battles have no background (black).</summary>
    public const int NoBackground = 0xFFFF;

    /// <summary>The index of the background of a picture, <see cref="NoBackground"/> for none (or one that failed).</summary>
    public int BackgroundIndex(string? path)
    {
        for (var i = 0; i < Backgrounds.Count; i++)
        {
            if (path is { Length: > 0 } && Backgrounds[i].Path == path)
            {
                return i;
            }
        }
        return NoBackground;
    }

    public byte[] SpritePaletteBytes() => AssetCompiler.PaletteBytes([SpritePalette]);
}

/// <summary>
/// The battle screen's graphics: the background picture on BG1 (palettes 1-4, tiles from VRAM
/// $0000), every troop's enemies composed into one BG2 picture (palettes 5-7, tiles from VRAM
/// $4000; enemies may not overlap, so each one can be flashed and erased on its own cells), and
/// the sprites of the target cursor and the damage digits (OBJ tiles 384+, OBJ palette 0 from
/// the window skin's text and shadow colors).
/// </summary>
public static class BattleCompiler
{
    public const int Width = 256, Height = 224;
    public const int BackgroundFirstPalette = 1, BackgroundPalettes = 4, BackgroundTiles = 512;
    public const int TroopFirstPalette = 5, TroopPalettes = 3, TroopTiles = 256;

    /// <summary>First OBJ tile of the battle sprites (VRAM $7800): the cursor, then each digit's upper and lower tile.</summary>
    public const int SpriteTile = 384;
    public const int CursorTile = SpriteTile;
    public const int FirstDigitTile = SpriteTile + 1;
    public const int SpriteTileCount = 1 + 2 * 10;

    /// <summary>The skin's cursor tile (column 3, row 1 of the 4 × 3 tiles).</summary>
    private const int SkinCursor = 7;

    public static CompiledBattle Compile(ProjectFolder folder, WindowSkin window, CompiledFont font, ICollection<string> errors)
    {
        var settings = folder.Project.Battle;
        int Song(string? name, string what)
        {
            if (name is not { Length: > 0 })
            {
                return AssetCompiler.NoSound;
            }
            var number = AssetCompiler.SongNumber(folder, name);
            if (number < 0)
            {
                errors.Add($"Battle settings: the {what} '{name}' does not exist.");
                return AssetCompiler.NoSound;
            }
            return number;
        }
        var song = Song(settings.Music, "song");
        var victory = Song(settings.VictoryMusic, "victory song");

        var backgrounds = new List<BattleBackground>();
        var tried = new HashSet<string>(StringComparer.Ordinal);
        void Background(string? path, string what)
        {
            if (path is not { Length: > 0 } || !tried.Add(path) || Load(folder, path, what, errors) is not { } image)
            {
                return;
            }
            if (image.Width != Width || image.Height != Height)
            {
                errors.Add($"{what}: the picture is {image.Width}×{image.Height} pixels; it must be {Width}×{Height}.");
                return;
            }
            var problems = new List<string>();
            var graphics = BgTileConverter.Convert(image, BackgroundFirstPalette, BackgroundPalettes, BackgroundTiles, problems);
            foreach (var problem in problems)
            {
                errors.Add($"{what} picture: {problem}");
            }
            if (graphics is not null)
            {
                backgrounds.Add(new BattleBackground(path, graphics));
            }
        }
        Background(settings.Background, "Battle background");
        foreach (var (key, map) in folder.Maps)
        {
            Background(map.Battle.Background, $"Map '{key}', battle background");
        }

        var db = folder.Database;
        var troops = new List<CompiledTroop>();
        for (var i = 0; i < db.Troops.Count; i++)
        {
            if (CompileTroop(folder, i + 1, db.Troops[i], errors) is { } troop)
            {
                troops.Add(troop);
            }
        }
        return new CompiledBattle(backgrounds, song, victory, troops, SpriteTiles(window, font), [0, window.Palette[1], window.Palette[2], .. new ushort[13]]);
    }

    /// <summary>
    /// What a troop takes of the battle screen's budgets: its enemies' tiles (of
    /// <see cref="TroopTiles"/>), palettes (of <see cref="TroopPalettes"/>) and battle event bytes;
    /// null and the problems if its picture cannot be built.
    /// </summary>
    public static (TroopBudget? Budget, List<string> Problems) Budget(ProjectFolder folder, int id, Troop troop, CompiledFont? font = null)
    {
        var problems = new List<string>();
        var compiled = CompileTroop(folder, id, troop, problems);
        var events = font is null ? 0 : TroopEvents.Compile(id, troop, font, problems)?.Length ?? 0;
        return (compiled is null ? null : new TroopBudget(compiled.Graphics.TileCount, compiled.Graphics.Palettes.Count, events), problems);
    }

    public static CompiledTroop? CompileTroop(ProjectFolder folder, int id, Troop troop, ICollection<string> errors)
    {
        var db = folder.Database;
        var where = $"Troop {id} ({troop.Name})";
        const int width = Troop.AreaColumns * 8, height = Troop.AreaRows * 8;
        var pixels = new uint[width * height];
        var slots = new List<TroopSlot>();
        var letters = new Dictionary<int, int>();
        foreach (var member in troop.Members)
        {
            if (db.Enemy(member.Enemy) is not { } enemy || enemy.Battler is not { Length: > 0 } battler ||
                Load(folder, battler, $"{where}, {enemy.Name}", errors) is not { } image)
            {
                return null;                                  // the database check names the problem
            }
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    var (px, py) = (member.X * 8 + x, member.Y * 8 + y);
                    var argb = image[x, y];
                    if (!SnesColor.IsTransparent(argb) && px < width && py < height)
                    {
                        pixels[py * width + px] = argb;
                    }
                }
            }
            var name = enemy.Name;
            if (troop.Members.Count(m => m.Enemy == member.Enemy) > 1)
            {
                letters[member.Enemy] = letters.GetValueOrDefault(member.Enemy) + 1;
                name += " " + (char)('A' + letters[member.Enemy] - 1);
            }
            slots.Add(new TroopSlot(member.Enemy, member.X, member.Y, image.Width / 8, image.Height / 8, name));
        }
        var problems = new List<string>();
        var graphics = BgTileConverter.Convert(new RgbaImage(width, height, pixels), TroopFirstPalette, TroopPalettes, TroopTiles, problems);
        foreach (var problem in problems)
        {
            errors.Add($"{where}: the enemies' pictures: {problem}");
        }
        return graphics is null ? null : new CompiledTroop(id, graphics, slots);
    }

    private static RgbaImage? Load(ProjectFolder folder, string path, string what, ICollection<string> errors)
    {
        var file = folder.Resolve(path);
        if (!File.Exists(file))
        {
            errors.Add($"{what}: the picture {path} was not found.");
            return null;
        }
        try
        {
            return Png.Load(file);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            errors.Add($"{what}: the picture {path} cannot be read: {ex.Message}");
            return null;
        }
    }

    /// <summary><paramref name="count"/> palettes of 16 colors from the graphics (missing ones black).</summary>
    internal static byte[] Palettes(BgGraphics graphics, int count)
    {
        var bytes = new byte[count * 32];
        for (var p = 0; p < Math.Min(count, graphics.Palettes.Count); p++)
        {
            for (var c = 0; c < 16; c++)
            {
                var color = graphics.Palettes[p][c];
                bytes[p * 32 + c * 2] = (byte)color;
                bytes[p * 32 + c * 2 + 1] = (byte)(color >> 8);
            }
        }
        return bytes;
    }

    /// <summary>
    /// The cursor from the window skin and the digits 0-9 (upper and lower tile, drawn like the
    /// menus' digit cells) as 4bpp OBJ tiles: text color 1, shadow color 2, the window background
    /// transparent.
    /// </summary>
    public static byte[] SpriteTiles(WindowSkin window, CompiledFont font)
    {
        var tiles = new List<byte[]> { window.Tiles[(SkinCursor * 16)..(SkinCursor * 16 + 16)] };
        for (var d = 0; d < 10; d++)
        {
            var cell = VwfRenderer.RenderCell((byte)('0' + d), font);
            tiles.Add(cell[..16]);
            tiles.Add(cell[16..32]);
        }
        return [.. tiles.SelectMany(To4bpp)];
    }

    /// <summary>A 2bpp tile as a 4bpp tile; color 3 (the window background) becomes transparent.</summary>
    private static byte[] To4bpp(byte[] tile)
    {
        var result = new byte[32];
        for (var y = 0; y < 8; y++)
        {
            var (p0, p1) = (tile[y * 2], tile[y * 2 + 1]);
            var both = p0 & p1;                               // color 3
            result[y * 2] = (byte)(p0 & ~both);
            result[y * 2 + 1] = (byte)(p1 & ~both);
        }
        return result;
    }

    /// <summary>A troop member's name as $00-terminated text for the engine.</summary>
    public static byte[] NameBytes(string name) => [.. Encoding.Latin1.GetBytes(name), 0];
}
