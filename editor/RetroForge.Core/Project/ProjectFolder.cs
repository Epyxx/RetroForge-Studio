// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using RetroForge.Core.Imaging;

namespace RetroForge.Core.Project;

/// <summary>
/// A project on disk: the .rfproj file plus data/tilesets/*.json, data/maps/*.json,
/// data/system.json, data/audio.json, data/database.json, data/songs/*.mml and data/sfx/*.mml.
/// Loads and saves everything together.
/// </summary>
public sealed class ProjectFolder
{
    public const string TilesetFolder = "data/tilesets";
    public const string MapFolder = "data/maps";
    public const string SystemFile = "data/system.json";
    public const string AudioFile = "data/audio.json";
    public const string DatabaseFile = "data/database.json";
    public const string SongFolder = "data/songs";
    public const string SoundEffectFolder = "data/sfx";
    public const string SongExtension = ".mml";

    private static JsonSerializerOptions Options => ProjectJson.Options;

    public ProjectFolder(string projectFile, RfProject project)
    {
        ProjectFile = Path.GetFullPath(projectFile);
        Project = project;
    }

    public string ProjectFile { get; private set; }
    public string Root => Path.GetDirectoryName(ProjectFile)!;
    public RfProject Project { get; }
    public SortedDictionary<string, Tileset> Tilesets { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, GameMap> Maps { get; } = new(StringComparer.Ordinal);

    /// <summary>Switch and variable names (data/system.json).</summary>
    public SystemData System { get; set; } = new();

    /// <summary>Instruments and sound settings (data/audio.json).</summary>
    public AudioData Audio { get; set; } = new();

    /// <summary>Actors, skills, items, states, enemies, troops, the start party and the terms (data/database.json).</summary>
    public DatabaseData Database { get; set; } = new();

    /// <summary>Songs as MML text (data/songs/&lt;key&gt;.mml).</summary>
    public SortedDictionary<string, string> Songs { get; } = new(StringComparer.Ordinal);

    /// <summary>Sound effects as MML text with up to two tracks (data/sfx/&lt;key&gt;.mml).</summary>
    public SortedDictionary<string, string> SoundEffects { get; } = new(StringComparer.Ordinal);

    /// <summary>Absolute path of a project-relative path.</summary>
    public string Resolve(string relativePath) =>
        Path.GetFullPath(Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    public static ProjectFolder Load(string projectFile)
    {
        var folder = new ProjectFolder(projectFile, ProjectSerializer.Load(projectFile));
        foreach (var file in EnumerateJson(Path.Combine(folder.Root, TilesetFolder)))
        {
            var tileset = JsonSerializer.Deserialize<Tileset>(File.ReadAllText(file), Options)
                ?? throw new InvalidDataException($"{file} is empty.");
            folder.Tilesets[Path.GetFileNameWithoutExtension(file)] = tileset;
        }
        foreach (var file in EnumerateJson(Path.Combine(folder.Root, MapFolder)))
        {
            var map = DeserializeMap(File.ReadAllText(file), file);
            folder.Maps[Path.GetFileNameWithoutExtension(file)] = map;
        }
        var system = Path.Combine(folder.Root, SystemFile);
        if (File.Exists(system))
        {
            folder.System = JsonSerializer.Deserialize<SystemData>(File.ReadAllText(system), Options) ?? new SystemData();
        }
        var audio = Path.Combine(folder.Root, AudioFile);
        if (File.Exists(audio))
        {
            folder.Audio = JsonSerializer.Deserialize<AudioData>(File.ReadAllText(audio), Options) ?? new AudioData();
        }
        var database = Path.Combine(folder.Root, DatabaseFile);
        if (File.Exists(database))
        {
            var data = JsonSerializer.Deserialize<DatabaseData>(File.ReadAllText(database), Options) ?? new DatabaseData();
            data.Terms ??= new Terms();
            folder.Database = data;
        }
        LoadTexts(Path.Combine(folder.Root, SongFolder), folder.Songs);
        LoadTexts(Path.Combine(folder.Root, SoundEffectFolder), folder.SoundEffects);
        return folder;
    }

    /// <summary>
    /// Writes the project file and all tilesets and maps. JSON files of tilesets and maps
    /// that were removed from the project are deleted.
    /// </summary>
    public void Save(string? projectFile = null)
    {
        if (projectFile is not null)
        {
            ProjectFile = Path.GetFullPath(projectFile);
        }
        ProjectSerializer.Save(Project, ProjectFile);
        WriteAll(TilesetFolder, Tilesets, t => JsonSerializer.Serialize(t, Options));
        WriteAll(MapFolder, Maps, SerializeMap);
        if (System.Switches.Count > 0 || System.Variables.Count > 0 || File.Exists(Path.Combine(Root, SystemFile)))
        {
            File.WriteAllText(Path.Combine(Root, SystemFile), JsonSerializer.Serialize(System, Options) + "\n");
        }
        if (Audio.Instruments.Count > 0 || Audio.EchoDelay != 0 || File.Exists(Path.Combine(Root, AudioFile)))
        {
            File.WriteAllText(Path.Combine(Root, AudioFile), JsonSerializer.Serialize(Audio, Options) + "\n");
        }
        var databaseJson = JsonSerializer.Serialize(Database, Options);
        if (databaseJson != JsonSerializer.Serialize(new DatabaseData(), Options) || File.Exists(Path.Combine(Root, DatabaseFile)))
        {
            Directory.CreateDirectory(Path.Combine(Root, "data"));
            File.WriteAllText(Path.Combine(Root, DatabaseFile), databaseJson + "\n");
        }
        SaveTexts(Path.Combine(Root, SongFolder), Songs);
        SaveTexts(Path.Combine(Root, SoundEffectFolder), SoundEffects);
    }

    private static void LoadTexts(string directory, SortedDictionary<string, string> texts)
    {
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.GetFiles(directory, "*" + SongExtension).Order(StringComparer.Ordinal))
            {
                texts[Path.GetFileNameWithoutExtension(file)] = File.ReadAllText(file);
            }
        }
    }

    /// <summary>Writes one .mml file per entry and deletes .mml files of removed entries.</summary>
    private static void SaveTexts(string directory, SortedDictionary<string, string> texts)
    {
        if (texts.Count == 0 && !Directory.Exists(directory))
        {
            return;
        }
        Directory.CreateDirectory(directory);
        foreach (var (key, text) in texts)
        {
            File.WriteAllText(Path.Combine(directory, key + SongExtension), text.EndsWith('\n') ? text : text + "\n");
        }
        foreach (var stale in Directory.GetFiles(directory, "*" + SongExtension))
        {
            if (!texts.ContainsKey(Path.GetFileNameWithoutExtension(stale)))
            {
                File.Delete(stale);
            }
        }
    }

    /// <summary>First free map key of the form map001, map002, ...</summary>
    public string NextMapKey()
    {
        for (var n = 1; ; n++)
        {
            var key = $"map{n:D3}";
            if (!Maps.ContainsKey(key))
            {
                return key;
            }
        }
    }

    /// <summary>
    /// Copies a PNG into assets/graphics/ (with a unique file name) and adds a tileset for it.
    /// Returns the new tileset key. The image must have been checked by the caller.
    /// </summary>
    public string ImportTileset(string pngPath, string name)
    {
        var key = UniqueKey(Slug(name), Tilesets.ContainsKey);
        Tilesets[key] = new Tileset { Name = name, Image = ImportImage(pngPath) };
        return key;
    }

    /// <summary>
    /// Copies a PNG into assets/graphics/ and returns its project-relative path. A file with
    /// the same name and other content is kept; the copy then gets a numbered name.
    /// </summary>
    public string ImportImage(string pngPath) => ImportFile(pngPath, "graphics", ".png");

    /// <summary>Copies a WAV file into assets/audio/ (like <see cref="ImportImage"/>) and returns its project-relative path.</summary>
    public string ImportSound(string wavPath) => ImportFile(wavPath, "audio", ".wav");

    private string ImportFile(string sourcePath, string assetFolder, string extension)
    {
        var directory = Path.Combine(Root, "assets", assetFolder);
        Directory.CreateDirectory(directory);
        var fileBase = Slug(Path.GetFileNameWithoutExtension(sourcePath));
        var source = File.ReadAllBytes(sourcePath);
        var file = UniqueKey(fileBase, candidate =>
        {
            var existing = Path.Combine(directory, candidate + extension);
            return File.Exists(existing) && !File.ReadAllBytes(existing).AsSpan().SequenceEqual(source);
        }) + extension;
        File.WriteAllBytes(Path.Combine(directory, file), source);
        return $"assets/{assetFolder}/{file}";
    }

    /// <summary>Project-relative paths of all PNG files under assets/ with the given size, sorted.</summary>
    public List<string> FindImages(int width, int height) => FindImages((w, h) => w == width && h == height);

    /// <summary>PNG files below assets/ whose size passes <paramref name="fits"/>, as project paths.</summary>
    public List<string> FindImages(Func<int, int, bool> fits)
    {
        var assets = Path.Combine(Root, "assets");
        if (!Directory.Exists(assets))
        {
            return [];
        }
        return Directory.EnumerateFiles(assets, "*.png", SearchOption.AllDirectories)
            .Where(file =>
            {
                try
                {
                    return Png.ReadSize(file) is var (width, height) && fits(width, height);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    return false;
                }
            })
            .Select(file => Path.GetRelativePath(Root, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Lower-case letters, digits and underscores; never empty.</summary>
    public static string Slug(string text)
    {
        var chars = text.Trim().ToLowerInvariant()
            .Select(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? c : '_')
            .ToArray();
        var slug = new string(chars).Trim('_');
        while (slug.Contains("__", StringComparison.Ordinal))
        {
            slug = slug.Replace("__", "_", StringComparison.Ordinal);
        }
        return slug.Length == 0 ? "item" : slug;
    }

    private static string UniqueKey(string baseKey, Func<string, bool> taken)
    {
        if (!taken(baseKey))
        {
            return baseKey;
        }
        for (var n = 2; ; n++)
        {
            var key = $"{baseKey}_{n}";
            if (!taken(key))
            {
                return key;
            }
        }
    }

    public static string SerializeMap(GameMap map)
    {
        var dto = new MapFile
        {
            Name = map.Name,
            Tileset = map.Tileset,
            Width = map.Width,
            Height = map.Height,
            Lower = ToRows(map, map.Lower),
            Upper = ToRows(map, map.Upper),
            Events = map.Events.Count > 0 ? map.Events : null,
            Music = map.Music.Mode == MapMusicMode.Keep ? null : map.Music,
            Battle = map.Battle.IsDefault ? null : map.Battle,
            Tint = map.Tint is { IsNone: false } ? map.Tint : null,
            Weather = map.Weather is { IsNone: false } ? map.Weather : null,
        };
        return JsonSerializer.Serialize(dto, Options) + "\n";
    }

    public static GameMap DeserializeMap(string json, string source = "map")
    {
        var dto = JsonSerializer.Deserialize<MapFile>(json, Options)
            ?? throw new InvalidDataException($"{source} is empty.");
        var map = new GameMap(dto.Name, dto.Tileset, dto.Width, dto.Height);
        FromRows(dto.Lower, map, map.Lower, source);
        FromRows(dto.Upper, map, map.Upper, source);
        map.Events = dto.Events ?? [];
        map.Music = dto.Music ?? new MapMusic();
        map.Battle = dto.Battle ?? new MapBattle();
        map.Tint = dto.Tint;
        map.Weather = dto.Weather;
        return map;
    }

    private void WriteAll<T>(string folder, SortedDictionary<string, T> items, Func<T, string> serialize)
    {
        var directory = Path.Combine(Root, folder);
        Directory.CreateDirectory(directory);
        foreach (var (name, item) in items)
        {
            var text = serialize(item);
            File.WriteAllText(Path.Combine(directory, name + ".json"), text.EndsWith('\n') ? text : text + "\n");
        }
        foreach (var stale in Directory.GetFiles(directory, "*.json"))
        {
            if (!items.ContainsKey(Path.GetFileNameWithoutExtension(stale)))
            {
                File.Delete(stale);
            }
        }
    }

    private static IEnumerable<string> EnumerateJson(string directory) =>
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal)
            : [];

    private static List<string> ToRows(GameMap map, byte[] cells) =>
        Enumerable.Range(0, map.Height)
            .Select(y => Convert.ToHexString(cells, y * map.Width, map.Width))
            .ToList();

    private static void FromRows(List<string>? rows, GameMap map, byte[] cells, string source)
    {
        if (rows is null)
        {
            return;
        }
        if (rows.Count != map.Height)
        {
            throw new InvalidDataException($"{source}: expected {map.Height} rows, found {rows.Count}.");
        }
        for (var y = 0; y < map.Height; y++)
        {
            var bytes = Convert.FromHexString(rows[y]);
            if (bytes.Length != map.Width)
            {
                throw new InvalidDataException($"{source}: row {y} has {bytes.Length} cells instead of {map.Width}.");
            }
            bytes.CopyTo(cells, y * map.Width);
        }
    }

    private sealed class MapFile
    {
        public string Name { get; set; } = "Map";
        public string Tileset { get; set; } = string.Empty;
        public int Width { get; set; }
        public int Height { get; set; }
        public List<string>? Lower { get; set; }
        public List<string>? Upper { get; set; }
        public List<MapEvent>? Events { get; set; }
        public MapMusic? Music { get; set; }
        public MapBattle? Battle { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ScreenTint? Tint { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MapWeather? Weather { get; set; }
    }
}
