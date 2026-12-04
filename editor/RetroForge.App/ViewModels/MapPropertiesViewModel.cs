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

/// <summary>Name, size (with resize anchor), tileset and music of a new or existing map.</summary>
public sealed class MapPropertiesViewModel : ViewModelBase
{
    private string _name;
    private decimal _width;
    private decimal _height;
    private TilesetChoice? _tileset;
    private AnchorChoice _anchor;
    private MusicChoice _music;

    public MapPropertiesViewModel(string dialogTitle, string name, int width, int height,
        IReadOnlyList<TilesetChoice> tilesets, string? tilesetKey, bool isNewMap,
        MapMusic? music = null, IEnumerable<string>? songs = null)
    {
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
