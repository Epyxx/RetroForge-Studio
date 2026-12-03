// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.App.ViewModels;

/// <summary>Dialogs the editor needs; implemented by the main window.</summary>
public interface IEditorDialogs
{
    Task<bool> EditMapPropertiesAsync(MapPropertiesViewModel model);

    Task<string?> PickPngAsync(string title);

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

/// <summary>Name, size (with resize anchor) and tileset of a new or existing map.</summary>
public sealed class MapPropertiesViewModel : ViewModelBase
{
    private string _name;
    private decimal _width;
    private decimal _height;
    private TilesetChoice? _tileset;
    private AnchorChoice _anchor;

    public MapPropertiesViewModel(string dialogTitle, string name, int width, int height,
        IReadOnlyList<TilesetChoice> tilesets, string? tilesetKey, bool isNewMap)
    {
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
