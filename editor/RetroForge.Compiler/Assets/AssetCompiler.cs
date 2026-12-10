// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using RetroForge.Compiler.Compression;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Assets;

/// <summary>A tileset as the engine sees it.</summary>
public sealed class CompiledTileset
{
    public required int Index { get; init; }
    public required string Key { get; init; }
    public required Tileset Tileset { get; init; }
    public required int MetatileCount { get; init; }
    public required BgGraphics Graphics { get; init; }
    /// <summary>256 entries × 4 tilemap words; entry 0 = empty cell, entry n + 1 = metatile n.</summary>
    public required byte[] MetatileTable { get; init; }
}

/// <summary>A map as the engine sees it.</summary>
public sealed class CompiledMap
{
    public required int Index { get; init; }
    public required string Key { get; init; }
    public required GameMap Map { get; init; }
    public required CompiledTileset Tileset { get; init; }
    public required byte[] Collision { get; init; }
    /// <summary>Events and their scripts (set after all maps are known).</summary>
    public CompiledMapEvents? Events { get; set; }

    /// <summary>Music when the map is entered: a song number, <see cref="AssetCompiler.MusicKeep"/> or <see cref="AssetCompiler.MusicStop"/>.</summary>
    public int Music { get; init; } = AssetCompiler.MusicKeep;

    /// <summary>The background of its battles (index in AssetBattle), <see cref="Battle.CompiledBattle.NoBackground"/> for black.</summary>
    public int BattleBackground { get; set; } = Battle.CompiledBattle.NoBackground;
}

/// <summary>Everything the engine needs from the project, as binary blobs plus metadata.</summary>
public sealed class CompiledAssets
{
    public required IReadOnlyList<CompiledMap> Maps { get; init; }
    public required IReadOnlyList<CompiledTileset> Tilesets { get; init; }
    public required CharsetGraphics Player { get; init; }
    /// <summary>Charsets used by events, in the order of AssetCharsetTable.</summary>
    public IReadOnlyList<string> EventCharsets { get; init; } = [];
    /// <summary>Faces of map messages (set, index), in the order of AssetFaceTable.</summary>
    public IReadOnlyList<(string Set, int Index)> Faces { get; init; } = [];
    public required CompiledFont Font { get; init; }
    public required WindowSkin Window { get; init; }
    public required int TextSpeed { get; init; }
    public required CompiledDatabase Database { get; init; }
    public required Menus.CompiledMenu Menu { get; init; }
    /// <summary>The HUD's window, or null without HUD lines.</summary>
    public Menus.HudLayout? Hud { get; init; }
    public HudSettings HudSettings { get; init; } = new();
    public required CompiledMap StartMap { get; init; }
    public required int StartX { get; init; }
    public required int StartY { get; init; }
    public required Facing StartFacing { get; init; }

    /// <summary>The player's speed at the start of a new game.</summary>
    public MoveSpeed PlayerSpeed { get; init; } = MoveSpeed.Normal;

    /// <summary>Quarter pixels per frame of a speed (the engine's unit): 1, 2, 4, 8, 16, 32.</summary>
    public static int QuarterPixels(MoveSpeed speed) => 1 << ((int)speed - 1);
    /// <summary>What a save holds; null without SRAM (no saving).</summary>
    public Saves.SaveLayout? Save { get; init; }
    /// <summary>The title screen.</summary>
    public CompiledTitle Title { get; init; } = new(null, AssetCompiler.NoSound);

    /// <summary>The battle screen's graphics and music.</summary>
    public Battle.CompiledBattle? Battle { get; init; }

    /// <summary>The battle animations that were built (by id).</summary>
    public IReadOnlyList<Battle.CompiledAnimation> Animations { get; init; } = [];

    public IReadOnlyList<AssetBlob> Blobs { get; init; } = [];

    /// <summary>Sound effect numbers for cursor, confirm and cancel (<see cref="AssetCompiler.NoSound"/> = silent).</summary>
    public IReadOnlyList<int> SystemSounds { get; init; } = [AssetCompiler.NoSound, AssetCompiler.NoSound, AssetCompiler.NoSound];

    /// <summary>The sound driver and its data (set by the build pipeline).</summary>
    public Audio.CompiledAudio? Audio { get; set; }

    /// <summary>The blobs of <see cref="Audio"/>: the IPL stream and one per upload block.</summary>
    public IEnumerable<AssetBlob> AudioBlobs() => Audio is null
        ? []
        : [new AssetBlob(RetroForge.Compiler.Audio.AudioCompiler.IplBlobName, Audio.IplStream),
           .. Audio.Uploads.Select((u, i) => new AssetBlob(Invariant($"audio_up{i}"), u.Data)),
           .. Audio.SongImages.Select((s, i) => new AssetBlob(Invariant($"song{i}"), s))];

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>Uncompressed size of the compressed blobs, for the build log.</summary>
    public int UnpackedBytes { get; init; }
}

/// <summary>
/// Converts the project data into engine data:
/// every map → compressed lower/upper layer and combined collision, every tileset in use →
/// compressed CHR, palettes (BG palettes 1-7) and compressed metatile table,
/// player charset → OBJ sheet and palette, plus the map and tileset tables.
/// </summary>
public static class AssetCompiler
{
    /// <summary>First BG palette for map graphics; palette 0 belongs to BG3 text.</summary>
    public const int FirstMapPalette = 1;
    public const int MaxMapPalettes = 7;
    /// <summary>BG1/BG2 character area: 1024 tiles (32 KB) at VRAM $0000.</summary>
    public const int MaxMapTiles = 1024;
    /// <summary>Bytes per metatile in the table: 4 tilemap words (TL, TR, BL, BR).</summary>
    public const int MetatileEntrySize = 8;
    public const int MaxMaps = 256;
    /// <summary>The visible area in cells; smaller maps would show garbage at the edges.</summary>
    public const int MinMapWidth = 16;
    public const int MinMapHeight = 14;
    /// <summary>Events in the whole project (each has 4 self switches in WRAM).</summary>
    public const int MaxEvents = 2048;

    public static CompiledAssets? Compile(ProjectFolder folder, ICollection<string> errors)
    {
        var project = folder.Project;
        var errorCount = errors.Count;
        int[] systemSounds =
        [
            SoundNumber(folder, folder.Audio.SystemSounds.Cursor, "The cursor sound", errors),
            SoundNumber(folder, folder.Audio.SystemSounds.Confirm, "The confirm sound", errors),
            SoundNumber(folder, folder.Audio.SystemSounds.Cancel, "The cancel sound", errors),
        ];
        if (folder.Maps.Count == 0)
        {
            errors.Add("The project has no maps.");
            return null;
        }
        if (folder.Maps.Count > MaxMaps)
        {
            errors.Add($"The project has {folder.Maps.Count} maps; at most {MaxMaps} are supported.");
            return null;
        }

        // tilesets in use, in key order
        var tilesets = new Dictionary<string, CompiledTileset>(StringComparer.Ordinal);
        foreach (var key in folder.Maps.Values.Select(m => m.Tileset).Distinct().Order(StringComparer.Ordinal))
        {
            if (!folder.Tilesets.TryGetValue(key, out var tileset))
            {
                var users = string.Join(", ", folder.Maps.Where(m => m.Value.Tileset == key).Select(m => $"'{m.Key}'"));
                errors.Add($"Map {users} uses tileset '{key}', which does not exist.");
                continue;
            }
            if (CompileTileset(folder, key, tileset, tilesets.Count, errors) is { } compiled)
            {
                tilesets[key] = compiled;
            }
        }

        var maps = new List<CompiledMap>();
        foreach (var (key, map) in folder.Maps)
        {
            if (map.Width < MinMapWidth || map.Height < MinMapHeight)
            {
                errors.Add($"Map '{key}' is {map.Width}×{map.Height} cells; maps must be at least " +
                           $"{MinMapWidth}×{MinMapHeight} cells, the size of the screen.");
                continue;
            }
            if (!tilesets.TryGetValue(map.Tileset, out var tileset))
            {
                continue;                               // reported above
            }
            CheckEncounters(folder, key, map.Battle, errors);
            var collision = BuildCollision(map, tileset.Tileset, tileset.MetatileCount, key, errors);
            if (collision is not null)
            {
                maps.Add(new CompiledMap
                {
                    Index = maps.Count, Key = key, Map = map, Tileset = tileset, Collision = collision,
                    Music = MusicCode(folder, key, map.Music, errors),
                });
            }
        }

        if (project.Player.Charset is not { Length: > 0 } charsetPath)
        {
            errors.Add("The project has no player charset (Player.Charset).");
            return null;
        }
        var charsetImage = LoadImage(folder, charsetPath, "player charset", errors);
        var player = charsetImage is null ? null : CharsetConverter.Convert(charsetImage, errors);

        var text = project.Text;
        var fontImage = LoadImage(folder, text.Font, "the message font", errors);
        var font = fontImage is null ? null : CompiledFont.Convert(fontImage, errors);
        var windowImage = LoadImage(folder, text.Window, "the window skin", errors);
        var window = windowImage is null ? null : WindowSkin.Convert(windowImage, errors);
        if (text.Speed is < 0 or > 15)
        {
            errors.Add($"Text speed {text.Speed} is out of range: use 0 (fastest) to 15 frames per character.");
        }

        var start = project.Start;
        var startMap = maps.FirstOrDefault(m => m.Key == start.Map);
        if (start.Map is not { Length: > 0 })
        {
            errors.Add("The project has no start map (Start.Map).");
        }
        else if (!folder.Maps.ContainsKey(start.Map))
        {
            errors.Add($"Start map '{start.Map}' not found in {ProjectFolder.MapFolder}.");
        }
        else if (startMap is not null)
        {
            if (!startMap.Map.Contains(start.X, start.Y))
            {
                errors.Add($"Start position ({start.X}, {start.Y}) is outside map '{start.Map}' " +
                           $"({startMap.Map.Width}×{startMap.Map.Height}).");
            }
            else if (startMap.Collision[start.Y * startMap.Map.Width + start.X] == (byte)Walls.All)
            {
                errors.Add($"Start position ({start.X}, {start.Y}) on map '{start.Map}' is inside a wall.");
            }
        }
        if (!Enum.IsDefined(folder.Project.Player.Speed))
        {
            errors.Add(Invariant($"Game settings, player: speed {(int)folder.Project.Player.Speed} does not exist (1-6)."));
        }

        if (errors.Count > errorCount || player is null || startMap is null || font is null || window is null)
        {
            return null;
        }

        // events: compiled once all map indices are known (teleport targets)
        var mapIndices = maps.ToDictionary(m => m.Key, m => m.Index, StringComparer.Ordinal);
        var menu = Menus.MenuCompiler.Compile(folder, font, window, errors);
        var save = SaveLayoutFor(folder, errors);
        var title = TitleCompiler.Compile(folder, errors);
        var battle = Battle.BattleCompiler.Compile(folder, window, font, errors);
        foreach (var map in maps)
        {
            map.BattleBackground = battle.BackgroundIndex(map.Map.Battle.Background ?? folder.Project.Battle.Background);
        }
        var troopEvents = folder.Database.Troops.Select((troop, i) => Battle.TroopEvents.Compile(i + 1, troop, font, errors)).ToList();
        Battle.BattleData.CheckGlyphs(folder.Database, font, errors);
        if (menu is not null)
        {
            Menus.MenuLayouts.Validate(menu, folder, errors);
        }
        var database = DatabaseCompiler.Compile(folder, font, errors, menu);
        var hud = menu is null ? null : Menus.HudLayout.Build(folder.Project.Hud, menu, errors);
        if (menu is not null && folder.Project.Hud.MapName)
        {
            foreach (var (key, map) in folder.Maps)
            {
                if (menu.StripIndex(map.Name) is var strip and >= 0 && menu.Strips[strip].Cells > Menus.HudLayout.MaxNameCells)
                {
                    errors.Add(Invariant($"Map '{key}': its name \"{map.Name}\" is {menu.Strips[strip].Cells} cells wide; the HUD shows names of up to {Menus.HudLayout.MaxNameCells} cells ({Menus.HudLayout.MaxNameCells * 8} pixels)."));
                }
            }
        }
        var codes = MessageCodes.For(folder, font);
        var selfSlot = 0;
        foreach (var map in maps)
        {
            map.Events = EventCompiler.Compile(folder, map.Key, map.Map, mapIndices, font, selfSlot, errors, codes);
            selfSlot += map.Events?.EventCount ?? 0;
        }
        if (selfSlot > MaxEvents)
        {
            errors.Add($"The project has {selfSlot} events; at most {MaxEvents} are supported.");
        }
        if (errors.Count > errorCount || database is null || menu is null)
        {
            return null;
        }

        // charsets of events and actors: one project-wide list, frames in slot order (dynamic OBJ uploads)
        var eventCharsets = maps.SelectMany(m => m.Events!.Charsets)
            .Concat(folder.Database.Actors.Select(a => a.Charset).OfType<string>().Where(c => c.Length > 0))
            .Distinct(StringComparer.Ordinal).ToList();
        database.SetCharsets(folder.Database, eventCharsets);
        var charsetBlobs = new List<AssetBlob>();
        for (var i = 0; i < eventCharsets.Count; i++)
        {
            var image = LoadImage(folder, eventCharsets[i], $"event charset {eventCharsets[i]}", errors);
            var graphics = image is null ? null : CharsetConverter.Convert(image, errors);
            if (graphics is not null)
            {
                charsetBlobs.Add(new AssetBlob($"charset{i}_frames", CharsetConverter.SlotFrames(graphics)));
                charsetBlobs.Add(new AssetBlob($"charset{i}_palette", PaletteBytes([graphics.Palette])));
            }
        }
        if (errors.Count > errorCount)
        {
            return null;
        }

        var blobs = new List<AssetBlob>();
        var unpacked = 0;
        void Packed(string name, byte[] data)
        {
            blobs.Add(new AssetBlob(name, Rflz.Compress(data)));
            unpacked += data.Length;
        }
        foreach (var tileset in tilesets.Values)
        {
            Packed($"tileset{tileset.Index}_chr", tileset.Graphics.Chr);
            blobs.Add(new AssetBlob($"tileset{tileset.Index}_palettes", PaletteBytes(tileset.Graphics.Palettes)));
            Packed($"tileset{tileset.Index}_metatiles", tileset.MetatileTable);
        }
        foreach (var map in maps)
        {
            Packed($"map{map.Index}_lower", map.Map.Lower);
            Packed($"map{map.Index}_upper", map.Map.Upper);
            Packed($"map{map.Index}_collision", map.Collision);
            blobs.Add(new AssetBlob($"map{map.Index}_events", map.Events!.Blob));
        }
        blobs.AddRange(charsetBlobs);
        var faceSets = new Dictionary<string, RgbaImage?>(StringComparer.Ordinal);
        for (var i = 0; i < codes.Faces.Count; i++)
        {
            var (set, index) = codes.Faces[i];
            if (!faceSets.TryGetValue(set, out var image))
            {
                faceSets[set] = image = LoadImage(folder, set, $"face set {set}", errors);
            }
            if (image is not null && FaceConverter.Convert(image, index, window.Palette[3], $"Face set {set}", errors) is { } face)
            {
                blobs.Add(new AssetBlob(Invariant($"face{i}"), face));
            }
        }
        blobs.Add(new AssetBlob("player_chr", player.Chr));
        blobs.Add(new AssetBlob("player_palette", PaletteBytes([player.Palette])));
        blobs.Add(new AssetBlob("text_glyphs", font.Glyphs));
        blobs.Add(new AssetBlob("text_advances", font.Advances));
        blobs.Add(new AssetBlob("window_tiles", window.Tiles));
        blobs.Add(new AssetBlob("window_palette", PaletteBytes([window.Palette])));
        blobs.AddRange(database.Blobs());
        blobs.AddRange(menu.Blobs());
        if (hud is not null)
        {
            blobs.Add(new AssetBlob("hud_rows", [.. hud.Rows.SelectMany(w => new[] { (byte)w, (byte)(w >> 8) })]));
            if (hud.LabelTiles.Length > 0)
            {
                blobs.Add(new AssetBlob("hud_labels", hud.LabelTiles));
            }
        }
        if (title.Picture is { } picture)
        {
            Packed("title_chr", picture.Chr);
            Packed("title_map", title.MapBytes());
            blobs.Add(new AssetBlob("title_palettes", title.PaletteBytes()));
        }
        for (var i = 0; i < battle.Backgrounds.Count; i++)
        {
            Packed(Invariant($"battle_bg{i}_chr"), battle.Backgrounds[i].Graphics.Chr);
            Packed(Invariant($"battle_bg{i}_map"), battle.Backgrounds[i].MapBytes());
            blobs.Add(new AssetBlob(Invariant($"battle_bg{i}_palettes"), battle.Backgrounds[i].PaletteBytes()));
        }
        blobs.Add(new AssetBlob("battle_sprites", battle.SpriteTiles));
        blobs.Add(new AssetBlob("battle_sprite_palette", battle.SpritePaletteBytes()));
        foreach (var troop in battle.Troops)
        {
            Packed(Invariant($"troop{troop.Id}_chr"), troop.Graphics.Chr);
            Packed(Invariant($"troop{troop.Id}_map"), troop.MapBytes());
            blobs.Add(new AssetBlob(Invariant($"troop{troop.Id}_palettes"), troop.PaletteBytes()));
        }
        var animations = Battle.AnimationCompiler.Compile(folder, errors);
        foreach (var animation in animations)
        {
            blobs.Add(new AssetBlob(Invariant($"anim{animation.Id}_cells"), animation.Blocks));
        }
        blobs.Add(new AssetBlob("battle_data", Battle.BattleData.Compile(folder.Database, menu, animations, troopEvents)));

        return new CompiledAssets
        {
            Animations = animations,
            Maps = maps,
            Tilesets = [.. tilesets.Values],
            Player = player,
            EventCharsets = eventCharsets,
            Faces = codes.Faces,
            Font = font,
            Window = window,
            TextSpeed = text.Speed,
            Database = database,
            Menu = menu,
            Hud = hud,
            HudSettings = folder.Project.Hud,
            StartMap = startMap,
            StartX = start.X,
            StartY = start.Y,
            StartFacing = start.Facing,
            PlayerSpeed = Enum.IsDefined(folder.Project.Player.Speed) ? folder.Project.Player.Speed : MoveSpeed.Normal,
            Blobs = blobs,
            UnpackedBytes = unpacked,
            SystemSounds = systemSounds,
            Save = save,
            Title = title,
            Battle = battle,
        };
    }

    /// <summary>
    /// The save layout if the cartridge has SRAM, checked against its size; without SRAM the
    /// save commands are errors.
    /// </summary>
    public static Saves.SaveLayout? SaveLayoutFor(ProjectFolder folder, ICollection<string> errors)
    {
        var cart = folder.Project.Cartridge;
        if (cart.SramSizeKb == 0)
        {
            if (Core.Editing.AudioEditing.Commands(folder).Any(c => c is OpenSaveMenu))
            {
                errors.Add("Saving needs SRAM: an event opens the save screen, but the cartridge has none " +
                           "(choose an SRAM size and a battery in the game settings).");
            }
            return null;
        }
        var files = folder.Project.Menu.SaveFiles;
        if (files is < MenuSettings.MinSaveFiles or > MenuSettings.MaxSaveFiles)
        {
            errors.Add(Invariant($"Game settings, save files: {files} is not {MenuSettings.MinSaveFiles}-{MenuSettings.MaxSaveFiles}."));
        }
        var layout = Saves.SaveLayout.For(folder);
        if (layout.CopySize > Saves.SaveFormat.MaxCopySize)
        {
            errors.Add(Invariant($"A save would need {layout.CopySize:N0} bytes; at most {Saves.SaveFormat.MaxCopySize:N0} are supported."));
        }
        else if (layout.SramBytes > cart.SramSizeKb * 1024)
        {
            errors.Add(Invariant($"Saving needs {layout.SramBytes:N0} bytes of SRAM ({layout.Files} {(layout.Files == 1 ? "file" : "files")} × 2 copies × {layout.CopySize:N0} bytes); ") +
                       Invariant($"the cartridge has {cart.SramSizeKb} KiB. Choose a larger SRAM size in the game settings."));
        }
        return layout;
    }

    /// <summary>A map's random encounters: the steps between them and troops that exist.</summary>
    private static void CheckEncounters(ProjectFolder folder, string key, MapBattle battle, ICollection<string> errors)
    {
        if (battle.EncounterSteps is < 0 or > MapBattle.MaxSteps)
        {
            errors.Add(Invariant($"Map '{key}': encounters every {battle.EncounterSteps} steps; use 0 (none) to {MapBattle.MaxSteps}."));
        }
        if (battle.Troops.Count > MapBattle.MaxTroops)
        {
            errors.Add(Invariant($"Map '{key}': {battle.Troops.Count} encounter troops; at most {MapBattle.MaxTroops} are supported."));
        }
        foreach (var id in battle.Troops.Where(id => folder.Database.Troop(id) is null).Distinct())
        {
            errors.Add(Invariant($"Map '{key}': encounter troop {id} does not exist."));
        }
        if (folder.Maps[key].Tint is { } tint && new[] { tint.Red, tint.Green, tint.Blue }.Any(v => v is < -ScreenTint.Max or > ScreenTint.Max))
        {
            errors.Add(Invariant($"Map '{key}': the tint ({tint.Red}, {tint.Green}, {tint.Blue}) must be within -31..31 each."));
        }
        if (folder.Maps[key].Weather is { IsNone: false } weather &&
            (!Enum.IsDefined(weather.Kind) || weather.Strength is < 1 or > MapWeather.MaxStrength))
        {
            errors.Add(Invariant($"Map '{key}': the weather ({weather.Kind}, strength {weather.Strength}) needs a kind and a strength of 1-{MapWeather.MaxStrength}."));
        }
        if (battle.EncounterSteps > 0 && battle.Troops.Count == 0)
        {
            errors.Add(Invariant($"Map '{key}': encounters every {battle.EncounterSteps} steps need at least one troop."));
        }
    }

    public const int MusicKeep = 0xFFFF;
    public const int MusicStop = 0xFFFE;
    public const int NoSound = 0xFF;

    /// <summary>Song number of a key (position among the project's songs), or -1.</summary>
    public static int SongNumber(ProjectFolder folder, string? key) =>
        key is null ? -1 : folder.Songs.Keys.ToList().IndexOf(key);

    /// <summary>Sound effect number of a key (position among the project's sound effects), or -1.</summary>
    public static int EffectNumber(ProjectFolder folder, string? key) =>
        key is null ? -1 : folder.SoundEffects.Keys.ToList().IndexOf(key);

    private static int MusicCode(ProjectFolder folder, string mapKey, MapMusic music, ICollection<string> errors)
    {
        switch (music.Mode)
        {
            case MapMusicMode.Stop:
                return MusicStop;
            case MapMusicMode.Play when SongNumber(folder, music.Song) is var number and >= 0:
                return number;
            case MapMusicMode.Play:
                errors.Add($"Map {mapKey}: the music '{music.Song}' does not exist in {ProjectFolder.SongFolder}.");
                return MusicKeep;
            default:
                return MusicKeep;
        }
    }

    private static int SoundNumber(ProjectFolder folder, string? key, string what, ICollection<string> errors)
    {
        if (key is null)
        {
            return NoSound;
        }
        var number = EffectNumber(folder, key);
        if (number < 0)
        {
            errors.Add($"{what} '{key}' does not exist in {ProjectFolder.SoundEffectFolder}.");
            return NoSound;
        }
        return number;
    }

    private static CompiledTileset? CompileTileset(ProjectFolder folder, string key, Tileset tileset, int index,
        ICollection<string> errors)
    {
        var image = LoadImage(folder, tileset.Image, $"tileset '{key}'", errors);
        if (image is null)
        {
            return null;
        }
        if (image.Width % Tileset.MetatileSize != 0 || image.Height % Tileset.MetatileSize != 0)
        {
            errors.Add($"Tileset image {tileset.Image} must be a multiple of 16 pixels wide and high.");
            return null;
        }
        var metatilesWide = image.Width / Tileset.MetatileSize;
        var metatileCount = metatilesWide * (image.Height / Tileset.MetatileSize);
        if (metatileCount > Tileset.MaxMetatiles)
        {
            errors.Add($"Tileset '{key}' has {metatileCount} metatiles; at most {Tileset.MaxMetatiles} are allowed.");
            return null;
        }
        tileset.Resize(metatileCount);

        var tileErrors = new List<string>();
        var graphics = BgTileConverter.Convert(image, FirstMapPalette, MaxMapPalettes, MaxMapTiles, tileErrors);
        foreach (var error in tileErrors)
        {
            errors.Add($"Tileset '{key}': {error}");
        }
        if (graphics is null)
        {
            return null;
        }

        var table = new byte[(Tileset.MaxMetatiles + 1) * MetatileEntrySize];
        for (var n = 0; n < metatileCount; n++)
        {
            var mx = n % metatilesWide * 2;
            var my = n / metatilesWide * 2;
            var above = tileset.Above[n];
            var words = new[]
            {
                graphics.Cell(mx, my), graphics.Cell(mx + 1, my),
                graphics.Cell(mx, my + 1), graphics.Cell(mx + 1, my + 1),
            };
            for (var i = 0; i < 4; i++)
            {
                var word = (words[i] with { Priority = above }).Encode();
                table[(n + 1) * MetatileEntrySize + i * 2] = (byte)word;
                table[(n + 1) * MetatileEntrySize + i * 2 + 1] = (byte)(word >> 8);
            }
        }
        return new CompiledTileset
        {
            Index = index,
            Key = key,
            Tileset = tileset,
            MetatileCount = metatileCount,
            Graphics = graphics,
            MetatileTable = table,
        };
    }

    /// <summary>
    /// Collision byte per cell = blocked edges (Walls bits). Lower and upper layer
    /// are combined; "above" metatiles never block.
    /// </summary>
    public static byte[]? BuildCollision(GameMap map, Tileset tileset, int metatileCount, string mapName,
        ICollection<string> errors)
    {
        var collision = new byte[map.Width * map.Height];
        var ok = true;
        for (var i = 0; i < collision.Length; i++)
        {
            var walls = Walls.None;
            foreach (var layer in new[] { map.Lower, map.Upper })
            {
                var value = layer[i];
                if (value == 0)
                {
                    continue;
                }
                if (value > metatileCount)
                {
                    if (ok)
                    {
                        errors.Add($"Map '{mapName}' cell ({i % map.Width}, {i / map.Width}) uses metatile {value - 1}, " +
                                   $"but the tileset has only {metatileCount}.");
                    }
                    ok = false;
                    continue;
                }
                if (!tileset.Above[value - 1])
                {
                    walls |= tileset.Walls[value - 1];
                }
            }
            collision[i] = (byte)walls;
        }
        return ok ? collision : null;
    }

    public static byte[] PaletteBytes(IEnumerable<ushort[]> palettes) =>
        palettes.SelectMany(p => p.SelectMany(c => new[] { (byte)c, (byte)(c >> 8) })).ToArray();

    /// <summary>
    /// Writes the blobs and the generated assembly module (assets.s) that the
    /// engine links against. Returns the path of assets.s.
    /// </summary>
    public static string WriteModule(CompiledAssets assets, IReadOnlyList<BlobPlacement> placements, string directory)
    {
        Directory.CreateDirectory(directory);
        var sb = new StringBuilder();
        void Line(string text) => sb.Append(text).Append('\n');
        Line("; Generated by RetroForge Studio - do not edit.");
        Line("; Asset data for the engine (see engine/include/assets.inc).");
        Line("");
        Line(".export AssetMapCount, AssetMapTable, AssetTilesetTable, AssetCharsetTable, AssetPlayerInfo, AssetStart, AssetText");
        Line(".export AssetVmCost, AssetAudio, AssetAudioUploads, AssetSongs, AssetSongAddress, AssetSystemSounds");
        Line(".export AssetDatabase, AssetLevelTables, AssetMenu, AssetSave, AssetTitle, AssetBattle");
        Line(".export AssetBattleData: far, AssetAnimations, AssetFaceTable, AssetHud");
        Line(".import game_gold: far, game_party: far, game_party_size: far, game_flags: far, game_time: far, game_steps: far");
        Line(".import game_items: far, game_actors: far, game_switches: far, game_vars: far, game_self: far");
        foreach (var group in placements.GroupBy(p => p.Bank).OrderBy(g => g.Key))
        {
            Line("");
            Line(Invariant($".segment \"BANK{group.Key}\""));
            foreach (var placement in group.OrderBy(p => p.Offset))
            {
                var file = placement.Blob.Name + ".bin";
                File.WriteAllBytes(Path.Combine(directory, file), placement.Blob.Data);
                Line($"Blob_{placement.Blob.Name}:");
                Line($"        .incbin \"{file}\"");
            }
        }

        int Size(string name) => placements.Single(p => p.Blob.Name == name).Blob.Data.Length;
        Line("");
        Line("AssetBattleData = Blob_battle_data   ; skills, states, enemies, learned skills, item names, messages (BattleData.cs)");
        Line("");
        Line(".segment \"RODATA\"");
        Line(Invariant($"AssetMapCount:  .word {assets.Maps.Count}"));
        Line("AssetMapTable:");
        foreach (var map in assets.Maps)
        {
            Line(Invariant($"        .addr MapInfo{map.Index}"));
        }
        foreach (var map in assets.Maps)
        {
            var m = map.Map;
            Line(Invariant($"MapInfo{map.Index}:                      ; {map.Key} \"{Comment(m.Name)}\""));
            Line(Invariant($"        .word {m.Width}, {m.Height}, {m.Width * m.Height}, {map.Tileset.Index}"));
            Line(Invariant($"        .faraddr Blob_map{map.Index}_lower, Blob_map{map.Index}_upper, Blob_map{map.Index}_collision"));
            Line(Invariant($"        .faraddr Blob_map{map.Index}_events"));
            Line(Invariant($"        .addr MapCharsets{map.Index}"));
            Line(Invariant($"        .word ${map.Music:X4}                   ; music"));
            Line(Invariant($"        .word ${map.BattleBackground:X4}, {m.Battle.EncounterSteps}    ; battle background, steps between encounters"));
            Line(Invariant($"        .addr MapTroops{map.Index}"));
            var tint = m.Tint ?? new ScreenTint();
            Line(Invariant($"        .byte {(byte)(sbyte)Math.Clamp(tint.Red, -31, 31)}, {(byte)(sbyte)Math.Clamp(tint.Green, -31, 31)}, {(byte)(sbyte)Math.Clamp(tint.Blue, -31, 31)}, 0   ; tint"));
            var weather = m.Weather is { IsNone: false } w ? w : new MapWeather { Kind = WeatherKind.None, Strength = 0 };
            var flags = (map.Events!.UsesWeather ? 1 : 0) | (map.Events.Translucent ? 2 : 0);
            Line(Invariant($"        .byte {(int)weather.Kind}, {Math.Clamp(weather.Strength, 0, MapWeather.MaxStrength)}, {flags}, {map.Events.FacePalette}   ; weather: kind, strength, flags; face palette"));
        }
        foreach (var map in assets.Maps)
        {
            var troops = map.Map.Battle.Troops.Take(MapBattle.MaxTroops).ToList();
            Line(Invariant($"MapTroops{map.Index}:"));
            Line(Invariant($"        .word {troops.Count}{string.Concat(troops.Select(t => Invariant($", {t}")))}"));
        }
        foreach (var map in assets.Maps)
        {
            var indices = map.Events!.Charsets.Select(c => assets.EventCharsets.ToList().IndexOf(c));
            Line(Invariant($"MapCharsets{map.Index}:"));
            Line(Invariant($"        .word {map.Events.Charsets.Count}{string.Concat(indices.Select(i => $", {i}"))}"));
        }
        Line("AssetCharsetTable:");
        for (var i = 0; i < assets.EventCharsets.Count; i++)
        {
            Line(Invariant($"        .addr CharsetInfo{i}"));
        }
        for (var i = 0; i < assets.EventCharsets.Count; i++)
        {
            Line(Invariant($"CharsetInfo{i}:                  ; {Comment(assets.EventCharsets[i])}"));
            Line(Invariant($"        .faraddr Blob_charset{i}_frames, Blob_charset{i}_palette"));
        }
        Line("AssetFaceTable:                        ; far pointers: 36 tiles, then 16 colors");
        for (var i = 0; i < assets.Faces.Count; i++)
        {
            Line(Invariant($"        .faraddr Blob_face{i}            ; {Comment(assets.Faces[i].Set)} {assets.Faces[i].Index + 1}"));
        }
        Line("AssetTilesetTable:");
        foreach (var tileset in assets.Tilesets)
        {
            Line(Invariant($"        .addr TilesetInfo{tileset.Index}"));
        }
        foreach (var tileset in assets.Tilesets)
        {
            Line(Invariant($"TilesetInfo{tileset.Index}:                  ; {tileset.Key}"));
            Line(Invariant($"        .faraddr Blob_tileset{tileset.Index}_chr"));
            Line(Invariant($"        .faraddr Blob_tileset{tileset.Index}_palettes"));
            Line(Invariant($"        .word {Size($"tileset{tileset.Index}_palettes")}"));
            Line(Invariant($"        .faraddr Blob_tileset{tileset.Index}_metatiles"));
        }
        Line("AssetPlayerInfo:");
        Line("        .faraddr Blob_player_chr");
        Line(Invariant($"        .word {Size("player_chr")}"));
        Line("        .faraddr Blob_player_palette");
        Line(Invariant($"        .word {Size("player_palette")}"));
        Line("AssetText:");
        Line("        .faraddr Blob_text_glyphs, Blob_text_advances, Blob_window_tiles");
        Line(Invariant($"        .word {Size("window_tiles")}"));
        Line("        .faraddr Blob_window_palette");
        Line(Invariant($"        .word {assets.TextSpeed}"));
        Line("AssetStart:");
        Line(Invariant($"        .word {assets.StartMap.Index}, {assets.StartX}, {assets.StartY}, {(int)assets.StartFacing}, {CompiledAssets.QuarterPixels(assets.PlayerSpeed)}"));
        if (assets.Audio is { } audio)
        {
            Line("AssetAudio:                     ; sound driver in IPL ROM data blocks");
            Line(Invariant($"        .faraddr Blob_{RetroForge.Compiler.Audio.AudioCompiler.IplBlobName}"));
            Line("AssetAudioUploads:              ; count, then ARAM address, length, data");
            Line(Invariant($"        .word {audio.Uploads.Count}"));
            for (var i = 0; i < audio.Uploads.Count; i++)
            {
                var upload = audio.Uploads[i];
                Line(Invariant($"        .word ${upload.Address:X4}, {upload.Data.Length}    ; {Comment(upload.Name)}"));
                Line(Invariant($"        .faraddr Blob_audio_up{i}"));
            }
        }
        else
        {
            Line("AssetAudio:                     ; no sound driver: start the IPL ROM itself (no answer)");
            Line("        .faraddr NoAudio");
            Line("AssetAudioUploads:");
            Line("        .word 0");
            Line("NoAudio:");
            Line("        .word 0, $FFC0");
        }
        var songImages = assets.Audio?.SongImages ?? [];
        Line(Invariant($"AssetSongAddress: .word ${assets.Audio?.Plan.SongAddress ?? 0:X4}   ; ARAM address of the song being played"));
        Line("AssetSongs:                     ; count, then far address and size per song");
        Line(Invariant($"        .word {songImages.Count}"));
        for (var i = 0; i < songImages.Count; i++)
        {
            Line(Invariant($"        .faraddr Blob_song{i}"));
            Line(Invariant($"        .word {songImages[i].Length}"));
        }
        Line("AssetSystemSounds:              ; cursor, confirm, cancel ($FF = none)");
        Line("        .byte " + string.Join(", ", assets.SystemSounds.Select(n => Invariant($"${n:X2}"))));
        var db = assets.Database;
        Line("AssetDatabase:                  ; actors, items, counts, start gold, start party");
        Line(db.ActorCount > 0 ? "        .faraddr Blob_db_actors" : "        .faraddr 0");
        Line(db.ItemCount > 0 ? "        .faraddr Blob_db_items" : "        .faraddr 0");
        Line(Invariant($"        .word {db.ActorCount}, {db.ItemCount}"));
        Line(Invariant($"        .dword {db.StartGold}"));
        Line("        .byte " + string.Join(", ", Enumerable.Range(0, DatabaseData.MaxPartySize)
            .Select(i => (i < db.StartParty.Count ? db.StartParty[i] : 0).ToString(CultureInfo.InvariantCulture))));
        Line("AssetLevelTables:               ; far address of each actor's level table");
        for (var i = 0; i < db.Levels.Count; i++)
        {
            Line(Invariant($"        .faraddr Blob_{CompiledDatabase.LevelBlob(i)}"));
        }
        var menuAssets = assets.Menu;
        Line("AssetMenu:                      ; strips, count, digits, palettes, strips of terms, item names, descriptions");
        Line(Invariant($"        .addr MenuStrips, {menuAssets.Strips.Count}"));
        Line("        .faraddr Blob_menu_digits");
        Line("        .addr MenuPalettes, MenuTerms, MenuItemNames, MenuItemDescriptions, MenuLayouts, MenuMapNames, MenuNames, MenuCommands");
        Line("        .addr MenuSkillNames, MenuSkillDescriptions, MenuStateNames");
        Line("MenuStrips:                     ; far address, cells (+ $80: RFLZ-compressed)");
        for (var i = 0; i < menuAssets.Strips.Count; i++)
        {
            Line(Invariant($"        .faraddr Blob_{Menus.CompiledMenu.StripBlob(i)}"));
            var flag = Menus.CompiledMenu.IsCompressed(menuAssets.Strips[i]) ? Menus.CompiledMenu.CompressedFlag : 0;
            Line(Invariant($"        .byte {menuAssets.Strips[i].Cells | flag}             ; {Comment(menuAssets.Strips[i].Text)}"));
        }
        Line("MenuPalettes:                   ; BG3 palettes 2 and 3");
        Line("        .word " + string.Join(", ", menuAssets.Palettes.Select(c => Invariant($"${c:X4}"))));
        Line("MenuTerms:");
        Line(Words(menuAssets.TermStrips));
        Line("MenuItemNames:");
        Line(Words(menuAssets.ItemNameStrips));
        Line("MenuItemDescriptions:");
        Line(Words(menuAssets.ItemDescriptionStrips));
        Line("MenuMapNames:");
        Line(Words(menuAssets.MapNameStrips));
        Line("MenuSkillNames:");
        Line(Words(menuAssets.SkillNameStrips));
        Line("MenuSkillDescriptions:");
        Line(Words(menuAssets.SkillDescriptionStrips));
        Line("MenuStateNames:");
        Line(Words(menuAssets.StateNameStrips));
        Line("MenuNames:                      ; count, then per name: address of the text ($00-terminated), strip");
        Line(Invariant($"        .word {menuAssets.NameStrips.Count}"));
        for (var i = 0; i < menuAssets.NameStrips.Count; i++)
        {
            Line(Invariant($"        .addr MenuName{i}"));
            Line(Invariant($"        .word {menuAssets.NameStrips[i].Strip}"));
        }
        for (var i = 0; i < menuAssets.NameStrips.Count; i++)
        {
            var bytes = System.Text.Encoding.Latin1.GetBytes(menuAssets.NameStrips[i].Name);
            Line(Invariant($"MenuName{i}:   .byte {string.Join(", ", bytes.Append((byte)0))}"));
        }
        Line("MenuCommands:                   ; count, then the main menu's commands (0 items, 1 equipment, 2 status, 3 save, 4 quit)");
        Line(Invariant($"        .word {menuAssets.Commands.Count}"));
        Line(Words(menuAssets.Commands.Select(c => (int)c)));
        Line("MenuLayouts:                    ; main, items, equipment, status, shop, save, title, quit, game over, skills (MenuLayouts.cs)");
        Line("        .addr " + string.Join(", ", Enumerable.Range(0, menuAssets.Layouts.Count).Select(i => Invariant($"MenuLayout{i}"))));
        for (var i = 0; i < menuAssets.Layouts.Count; i++)
        {
            Line(Invariant($"MenuLayout{i}:"));
            Line("        .byte " + string.Join(", ", menuAssets.Layouts[i].Select(b => b.ToString(CultureInfo.InvariantCulture))));
        }
        var save = assets.Save;
        Line("AssetSave:                      ; layout hash, data size, copy size (0 = no saving), range count, files, ranges (SaveLayout.cs)");
        Line(Invariant($"        .dword ${save?.Hash ?? 0:X8}"));
        Line(Invariant($"        .word {save?.DataSize ?? 0}, {save?.CopySize ?? 0}, {save?.Ranges.Count ?? 0}, {save?.Files ?? 1}"));
        foreach (var range in save?.Ranges ?? [])
        {
            Line(Invariant($"        .faraddr {range.Symbol} + {range.Offset}"));
            Line(Invariant($"        .word {range.Length}"));
        }
        var titleAssets = assets.Title;
        Line("AssetTitle:                     ; picture (0 = none, 2 = skip the title), tiles: far address and bytes, tilemap, palettes; song");
        if (titleAssets.Picture is { } picture)
        {
            Line("        .word 1");
            Line("        .faraddr Blob_title_chr");
            Line(Invariant($"        .word {picture.Chr.Length}"));
            Line("        .faraddr Blob_title_map, Blob_title_palettes");
        }
        else
        {
            Line(titleAssets.Skip ? "        .word 2" : "        .word 0");
            Line("        .faraddr 0");
            Line("        .word 0");
            Line("        .faraddr 0, 0");
        }
        Line(Invariant($"        .word {titleAssets.Song}, {menuAssets.TitleRow}"));
        WriteHud(assets, Line);
        WriteBattle(assets.Battle, Line, Size);
        Line("AssetAnimations:                ; far address of each animation's cell blocks (0 = not built)");
        var built = assets.Animations.ToDictionary(a => a.Id);
        var animationCount = assets.Database.AnimationCount;
        Line(animationCount == 0 ? "        ; (none)" : "        .faraddr " + string.Join(", ",
            Enumerable.Range(1, animationCount).Select(id => built.ContainsKey(id) ? Invariant($"Blob_anim{id}_cells") : "0")));        Line("AssetVmCost:                    ; VmCosts.EngineTable (units of 16 master clocks)");
        var costs = VmCosts.EngineTable();
        Line("        .word " + string.Join(", ", Enumerable.Range(0, costs.Length / 2)
            .Select(i => (costs[i * 2] | costs[i * 2 + 1] << 8).ToString(CultureInfo.InvariantCulture))));

        var path = Path.Combine(directory, "assets.s");
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    /// <summary>AssetBattle: backgrounds, songs, sprites and the troops (BattleCompiler.cs, assets.inc).</summary>
    private static void WriteBattle(Battle.CompiledBattle? battle, Action<string> Line, Func<string, int> size)
    {
        Line("AssetBattle:                    ; backgrounds, count; songs (battle, victory); sprites, bytes, palette; troops");
        Line("        .addr BattleBackgrounds");
        Line(Invariant($"        .word {battle?.Backgrounds.Count ?? 0}"));
        Line(Invariant($"        .word {battle?.Song ?? NoSound}, {battle?.VictorySong ?? NoSound}"));
        if (battle is null)
        {
            Line("        .faraddr 0");
            Line("        .word 0");
            Line("        .faraddr 0");
            Line("        .word 0");
            Line("        .addr 0");
            Line("BattleBackgrounds:");
            return;
        }
        Line("        .faraddr Blob_battle_sprites");
        Line(Invariant($"        .word {size("battle_sprites")}"));
        Line("        .faraddr Blob_battle_sprite_palette");
        Line(Invariant($"        .word {battle.Troops.Count}"));
        Line("        .addr BattleTroops");
        Line("BattleBackgrounds:              ; per background: tiles, bytes, tilemap, palettes");
        for (var i = 0; i < battle.Backgrounds.Count; i++)
        {
            Line(Invariant($"        .faraddr Blob_battle_bg{i}_chr"));
            Line(Invariant($"        .word {battle.Backgrounds[i].Graphics.Chr.Length}"));
            Line(Invariant($"        .faraddr Blob_battle_bg{i}_map, Blob_battle_bg{i}_palettes   ; {Comment(battle.Backgrounds[i].Path)}"));
        }
        Line("BattleTroops:");
        Line(battle.Troops.Count == 0 ? "        ; (none)" : "        .addr " + string.Join(", ", battle.Troops.Select(t => Invariant($"BattleTroop{t.Id}"))));
        foreach (var troop in battle.Troops)
        {
            Line(Invariant($"BattleTroop{troop.Id}:                ; tiles, bytes, tilemap, palettes, enemies; per enemy: id, x, y, w, h, name"));
            Line(Invariant($"        .faraddr Blob_troop{troop.Id}_chr"));
            Line(Invariant($"        .word {troop.Graphics.Chr.Length}"));
            Line(Invariant($"        .faraddr Blob_troop{troop.Id}_map, Blob_troop{troop.Id}_palettes"));
            Line(Invariant($"        .word {troop.Slots.Count}"));
            for (var i = 0; i < troop.Slots.Count; i++)
            {
                var slot = troop.Slots[i];
                Line(Invariant($"        .word {slot.Enemy}"));
                Line(Invariant($"        .byte {slot.X}, {slot.Y}, {slot.W}, {slot.H}"));
                Line(Invariant($"        .addr BattleTroop{troop.Id}Name{i}"));
            }
            for (var i = 0; i < troop.Slots.Count; i++)
            {
                Line(Invariant($"BattleTroop{troop.Id}Name{i}: .byte {string.Join(", ", Battle.BattleCompiler.NameBytes(troop.Slots[i].Name))}   ; {Comment(troop.Slots[i].Name)}"));
            }
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>A .word line (or a comment for an empty list).</summary>
    private static string Words(IEnumerable<int> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? "        ; (none)" : "        .word " + string.Join(", ", list.Select(v => v.ToString(CultureInfo.InvariantCulture)));
    }

    private static string Comment(string text) =>
        new(text.Select(c => c is < ' ' or '"' or > '~' ? '?' : c).ToArray());

    private static RgbaImage? LoadImage(ProjectFolder folder, string relativePath, string what, ICollection<string> errors)
    {
        var path = folder.Resolve(relativePath);
        if (!File.Exists(path))
        {
            errors.Add($"Image for {what} not found: {relativePath}");
            return null;
        }
        try
        {
            return Png.Load(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            errors.Add($"Image for {what} ({relativePath}) cannot be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// AssetHud (assets.inc HUD_*): flags, the window's place and size, its tilemap rows and the
    /// terms' tiles, then per line the value and the byte offset of its digits in the rows.
    /// </summary>
    private static void WriteHud(CompiledAssets assets, Action<string> line)
    {
        var settings = assets.HudSettings;
        var hud = assets.Hud;
        var flags = (hud is null ? 0 : 1) | (settings.MapName ? 2 : 0) | (settings.Frame ? 4 : 0) | (settings.Hidden ? 8 : 0);
        line("AssetHud:                       ; flags (1 lines, 2 map name, 4 frame, 8 hidden), x, y, w, h, lines; rows, labels, label bytes; lines (value, offset)");
        line(Invariant($"        .byte {flags}, {hud?.X ?? 0}, {hud?.Y ?? 0}, {hud?.Width ?? 0}, {hud?.Height ?? 0}, {hud?.Lines.Count ?? 0}"));
        line(hud is null ? "        .faraddr 0" : "        .faraddr Blob_hud_rows");
        line(hud is { LabelTiles.Length: > 0 } ? "        .faraddr Blob_hud_labels" : "        .faraddr 0");
        line(Invariant($"        .word {hud?.LabelTiles.Length ?? 0}"));
        for (var i = 0; i < 3; i++)
        {
            var (value, offset) = hud is not null && i < hud.Lines.Count ? ((int)hud.Lines[i].Value, hud.Lines[i].Offset) : (0, 0);
            line(Invariant($"        .byte {value}"));
            line(Invariant($"        .word {offset}"));
        }
    }

}
