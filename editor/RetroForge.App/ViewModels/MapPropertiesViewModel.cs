// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.App.ViewModels;

/// <summary>Dialogs the editor needs; implemented by the main window.</summary>
public interface IEditorDialogs
{
    Task<bool> EditMapPropertiesAsync(MapPropertiesViewModel model);

    Task<string?> PickPngAsync(string title);

    /// <summary>A file to open; <paramref name="patterns"/> like "*.wav".</summary>
    Task<string?> PickFileAsync(string title, string typeName, IReadOnlyList<string> patterns);

    /// <summary>Where to save a file of the given extension (".wav").</summary>
    Task<string?> PickSaveFileAsync(string title, string suggestedName, string typeName, string extension);

    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    Task<bool> EditEventAsync(EventEditorViewModel model);

    Task<bool> EditNamesAsync(NamesViewModel model);
}

public sealed record TilesetChoice(string Key, string Title)
{
    public override string ToString() => Title;
}

public sealed record AnchorChoice(int X, int Y, string Title)
{
    public override string ToString() => Title;
}

public sealed record MusicChoice(MapMusicMode Mode, string? Song, string Title)
{
    public override string ToString() => Title;
}

/// <summary>A troop the map's random encounters may bring.</summary>
public sealed class EncounterTroopRow(int id, string label, bool isChecked, Action changed) : ViewModelBase
{
    private bool _isChecked = isChecked;

    public int Id { get; } = id;

    public string Label { get; } = label;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
            {
                changed();
            }
        }
    }
}

/// <summary>Name, size (with resize anchor), tileset, music and battles of a new or existing map.</summary>
public sealed class MapPropertiesViewModel : ViewModelBase
{
    /// <summary>The background choice that means the game's (Game settings).</summary>
    public const string GameBackground = "(the game's battle background)";

    private string _name;
    private decimal _width;
    private decimal _height;
    private TilesetChoice? _tileset;
    private AnchorChoice _anchor;
    private MusicChoice _music;
    private decimal _encounterSteps;
    private decimal _tintRed, _tintGreen, _tintBlue;
    private WeatherKind _weatherKind;
    private decimal _weatherStrength;
    private string _background;

    public MapPropertiesViewModel(string dialogTitle, string name, int width, int height,
        IReadOnlyList<TilesetChoice> tilesets, string? tilesetKey, bool isNewMap,
        MapMusic? music = null, IEnumerable<string>? songs = null,
        MapBattle? battle = null, IReadOnlyList<string>? troops = null, IEnumerable<string>? pictures = null, ScreenTint? tint = null,
        MapWeather? weather = null)
    {
        (_tintRed, _tintGreen, _tintBlue) = (tint?.Red ?? 0, tint?.Green ?? 0, tint?.Blue ?? 0);
        (_weatherKind, _weatherStrength) = (weather?.Kind ?? WeatherKind.None, weather?.Strength ?? 2);
        battle ??= new MapBattle();
        _encounterSteps = battle.EncounterSteps;
        TroopRows = [.. (troops ?? []).Select((troop, i) => new EncounterTroopRow(i + 1, $"{i + 1:000}: {troop}", battle.Troops.Contains(i + 1), Validate))];
        BackgroundChoices = [GameBackground, .. pictures ?? []];
        if (battle.Background is { } picture && !BackgroundChoices.Contains(picture))
        {
            BackgroundChoices = [.. BackgroundChoices, picture];
        }
        _background = battle.Background ?? GameBackground;
        _keptTroops = [.. battle.Troops.Where(id => id < 1 || id > TroopRows.Count)];
        MusicChoices =
        [
            new(MapMusicMode.Keep, null, "(keep the music that plays)"),
            new(MapMusicMode.Stop, null, "(stop the music)"),
            .. (songs ?? []).Select(song => new MusicChoice(MapMusicMode.Play, song, song)),
        ];
        music ??= new MapMusic();
        _music = MusicChoices.FirstOrDefault(c => c.Mode == music.Mode && (c.Mode != MapMusicMode.Play || c.Song == music.Song))
                 ?? (music.Mode == MapMusicMode.Play
                     ? new MusicChoice(MapMusicMode.Play, music.Song, $"{music.Song} (missing)")
                     : MusicChoices[0]);
        DialogTitle = dialogTitle;
        _name = name;
        _width = width;
        _height = height;
        Tilesets = tilesets;
        _tileset = tilesets.FirstOrDefault(t => t.Key == tilesetKey) ?? tilesets.FirstOrDefault();
        IsNewMap = isNewMap;
        OriginalWidth = width;
        OriginalHeight = height;
        _anchor = Anchors[0];
    }

    public static IReadOnlyList<AnchorChoice> Anchors { get; } =
    [
        new(0, 0, "Top left"), new(1, 0, "Top"), new(2, 0, "Top right"),
        new(0, 1, "Left"), new(1, 1, "Center"), new(2, 1, "Right"),
        new(0, 2, "Bottom left"), new(1, 2, "Bottom"), new(2, 2, "Bottom right"),
    ];

    public string DialogTitle { get; }
    public bool IsNewMap { get; }
    public int OriginalWidth { get; }
    public int OriginalHeight { get; }
    public IReadOnlyList<TilesetChoice> Tilesets { get; }

    public IReadOnlyList<AnchorChoice> AnchorChoices => Anchors;

    public IReadOnlyList<MusicChoice> MusicChoices { get; }

    public MusicChoice SelectedMusic
    {
        get => _music;
        set => SetField(ref _music, value ?? _music);
    }

    /// <summary>The music setting the dialog ends with.</summary>
    public MapMusic Music => new() { Mode = _music.Mode, Song = _music.Mode == MapMusicMode.Play ? _music.Song : null };

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value))
            {
                Validate();
            }
        }
    }

    public decimal Width
    {
        get => _width;
        set
        {
            if (SetField(ref _width, value))
            {
                Validate();
            }
        }
    }

    public decimal Height
    {
        get => _height;
        set
        {
            if (SetField(ref _height, value))
            {
                Validate();
            }
        }
    }

    public TilesetChoice? SelectedTileset
    {
        get => _tileset;
        set
        {
            if (SetField(ref _tileset, value))
            {
                Validate();
            }
        }
    }

    public AnchorChoice SelectedAnchor
    {
        get => _anchor;
        set => SetField(ref _anchor, value ?? Anchors[0]);
    }

    /// <summary>The map's tint (−31..31 per channel; 0, 0, 0 = none).</summary>
    public decimal TintRed { get => _tintRed; set => SetField(ref _tintRed, value); }
    public decimal TintGreen { get => _tintGreen; set => SetField(ref _tintGreen, value); }
    public decimal TintBlue { get => _tintBlue; set => SetField(ref _tintBlue, value); }

    /// <summary>The tint the dialog ends with (null for none).</summary>
    public ScreenTint? Tint => _tintRed == 0 && _tintGreen == 0 && _tintBlue == 0
        ? null
        : new ScreenTint { Red = (int)_tintRed, Green = (int)_tintGreen, Blue = (int)_tintBlue };

    public static IReadOnlyList<Choice<WeatherKind>> WeatherKinds { get; } =
        [.. Enum.GetValues<WeatherKind>().Select(k => new Choice<WeatherKind>(k, k == WeatherKind.None ? "None" :
            char.ToUpperInvariant(Core.Editing.CommandDescriber.WeatherName(k)[0]) + Core.Editing.CommandDescriber.WeatherName(k)[1..]))];

    public IReadOnlyList<Choice<WeatherKind>> WeatherChoices => WeatherKinds;

    public Choice<WeatherKind>? WeatherKindChoice
    {
        get => WeatherKinds.FirstOrDefault(c => c.Value == _weatherKind);
        set
        {
            if (value is not null && SetField(ref _weatherKind, value.Value))
            {
                OnPropertyChanged(nameof(HasWeather));
            }
        }
    }

    public bool HasWeather => _weatherKind != WeatherKind.None;

    /// <summary>1-3: two, four or six particles per scanline.</summary>
    public decimal WeatherStrength { get => _weatherStrength; set => SetField(ref _weatherStrength, value); }

    /// <summary>The weather the dialog ends with (null for none).</summary>
    public MapWeather? Weather => _weatherKind == WeatherKind.None ? null : new MapWeather { Kind = _weatherKind, Strength = (int)_weatherStrength };

    /// <summary>Steps between random encounters (0 = none).</summary>
    public decimal EncounterSteps
    {
        get => _encounterSteps;
        set
        {
            if (SetField(ref _encounterSteps, value))
            {
                Validate();
            }
        }
    }

    /// <summary>Every troop of the database, checked if the map's encounters bring it.</summary>
    public IReadOnlyList<EncounterTroopRow> TroopRows { get; }

    public bool HasTroops => TroopRows.Count > 0;

    public IReadOnlyList<string> BackgroundChoices { get; }

    public string SelectedBackground
    {
        get => _background;
        set => SetField(ref _background, value ?? GameBackground);
    }

    /// <summary>Troops that no longer exist (kept as they are; the build names them).</summary>
    private readonly List<int> _keptTroops;

    /// <summary>The battle settings the dialog ends with.</summary>
    public MapBattle Battle => new()
    {
        EncounterSteps = (int)_encounterSteps,
        Troops = [.. TroopRows.Where(r => r.IsChecked).Select(r => r.Id), .. _keptTroops],
        Background = _background == GameBackground ? null : _background,
    };

    public int MapWidth => (int)_width;
    public int MapHeight => (int)_height;

    /// <summary>Shown for existing maps whose size changes.</summary>
    public bool ShowAnchor => !IsNewMap && (MapWidth != OriginalWidth || MapHeight != OriginalHeight);

    public string SizeInfo =>
        $"{MapWidth * MapHeight} of {GameMap.MaxCells} cells ({MapWidth * 16}×{MapHeight * 16} pixels, " +
        $"{MapWidth * MapHeight * 3 / 1024.0:0.#} KB in WRAM)";

    /// <summary>Why the values cannot be used, or null.</summary>
    public string? Problem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_name))
            {
                return "The map needs a name.";
            }
            if (MapWidth < 16 || MapHeight < 14)
            {
                return "A map must be at least 16×14 cells, the size of the screen.";
            }
            if (MapWidth > GameMap.MaxSide || MapHeight > GameMap.MaxSide)
            {
                return $"Width and height can be at most {GameMap.MaxSide} cells.";
            }
            if (MapWidth * MapHeight > GameMap.MaxCells)
            {
                return $"A map can have at most {GameMap.MaxCells} cells (e.g. 128×128): " +
                       "both layers and the collision layer must fit into 64 KB of WRAM.";
            }
            if (_tileset is null)
            {
                return "Choose a tileset (import one in the Tileset section first).";
            }
            var troops = TroopRows.Count(r => r.IsChecked);
            if (troops > MapBattle.MaxTroops)
            {
                return $"The encounters can bring at most {MapBattle.MaxTroops} troops ({troops} are checked).";
            }
            if (_encounterSteps > 0 && troops == 0)
            {
                return "Random encounters need at least one troop (or 0 steps for none).";
            }
            return null;
        }
    }

    public bool IsValid => Problem is null;

    private void Validate()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(SizeInfo));
        OnPropertyChanged(nameof(ShowAnchor));
    }
}
