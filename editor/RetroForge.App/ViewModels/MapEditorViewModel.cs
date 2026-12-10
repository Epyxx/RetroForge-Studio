// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media.Imaging;
using RetroForge.App.Rendering;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>What clicks in the palette and on the map change.</summary>
public enum EditMode
{
    Lower,
    Upper,
    Walls,
    Above,
    Events,
}

public enum MapTool
{
    Pencil,
    Rectangle,
    Fill,
    Eraser,
    Start,
}

/// <summary>An event in the event list of the current map.</summary>
public sealed record EventListItem(int Id, string Title)
{
    public override string ToString() => Title;
}

/// <summary>A map in the map list.</summary>
public sealed record MapListItem(string Key, string Title)
{
    public override string ToString() => Title;
}

/// <summary>A rectangle of metatiles selected in the palette (column, row, size).</summary>
public readonly record struct PaletteSelection(int Column, int Row, int Width, int Height);

/// <summary>
/// Map editor state: tileset palette, two map layers, drawing
/// tools, wall / above flags, start position and events. All changes go through the shared
/// undo stack.
/// </summary>
public sealed class MapEditorViewModel : ViewModelBase, IDisposable
{
    public const int Cell = Tileset.MetatileSize;
    private static readonly double[] ZoomLevels = [0.5, 1, 2, 3, 4];

    private readonly ProjectFolder _folder;
    private readonly UndoStack _undo;
    private readonly Action<string> _log;
    private readonly Func<IEditorDialogs?> _dialogs;
    private readonly CharsetCache _charsets;

    private string? _mapName;
    private EditMode _mode = EditMode.Lower;
    private MapTool _tool = MapTool.Pencil;
    private Brush _brush = Brush.Single(1);
    private PaletteSelection? _selection = new(0, 0, 1, 1);
    private double _zoom = 2;
    private bool _showGrid = true;
    private bool _showPassability;
    private (int X, int Y)? _hover;
    private Walls[]? _passability;

    private int? _selectedEventId;
    private (int X, int Y)? _selectedCell;
    private MapEvent? _dragged;
    private CompiledFont? _font;
    private bool _fontLoaded;
    private CpuEstimate? _cpu;
    private string _cpuInfo = string.Empty;
    private bool _showSpriteLoad;
    private int[]? _spriteLoad;

    private MapEdit? _stroke;
    private (int X, int Y) _strokeAnchor;
    private (int X, int Y)? _rectangleStart;

    public MapEditorViewModel(ProjectFolder folder, UndoStack undo, Action<string> log, Func<IEditorDialogs?> dialogs)
    {
        _folder = folder;
        _undo = undo;
        _log = log;
        _dialogs = dialogs;
        NewMapCommand = new RelayCommand(NewMapAsync);
        DuplicateMapCommand = new RelayCommand(DuplicateMap, () => Map is not null);
        MapPropertiesCommand = new RelayCommand(EditMapPropertiesAsync, () => Map is not null);
        DeleteMapCommand = new RelayCommand(DeleteMapAsync, () => Map is not null && _folder.Maps.Count > 1);
        ImportTilesetCommand = new RelayCommand(ImportTilesetAsync);
        NewEventCommand = new RelayCommand(NewEventAsync, () => Map is not null);
        EditEventCommand = new RelayCommand(() => EditEventAsync(SelectedEvent), () => SelectedEvent is not null);
        CopyEventCommand = new RelayCommand(CopyEvent, () => SelectedEvent is not null);
        PasteEventCommand = new RelayCommand(PasteEvent, () => Map is not null && EventClipboard.Event is not null);
        DeleteEventCommand = new RelayCommand(DeleteEvent, () => SelectedEvent is not null);
        NamesCommand = new RelayCommand(EditNamesAsync);
        _charsets = new CharsetCache(folder, log);
        RebuildMapList();
        SelectedMapName = DefaultMapKey();
    }

    /// <summary>Something visible changed: repaint the canvas and the palette.</summary>
    public event EventHandler? Invalidated;

    /// <summary>The map size or the zoom changed: measure again.</summary>
    public event EventHandler? LayoutChanged;

    // --- Map and tileset ------------------------------------------------------------------

    public RelayCommand NewMapCommand { get; }
    public RelayCommand DuplicateMapCommand { get; }
    public RelayCommand MapPropertiesCommand { get; }
    public RelayCommand DeleteMapCommand { get; }
    public RelayCommand ImportTilesetCommand { get; }

    public ObservableCollection<MapListItem> Maps { get; } = [];

    public MapListItem? SelectedMapItem
    {
        get => Maps.FirstOrDefault(m => m.Key == _mapName);
        set
        {
            if (value is not null)
            {
                SelectedMapName = value.Key;
            }
        }
    }

    public string? SelectedMapName
    {
        get => _mapName;
        set
        {
            if (value != _mapName)
            {
                _mapName = value;
                LoadMap();
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedMapItem));
            }
        }
    }

    public GameMap? Map { get; private set; }
    public Tileset? Tileset { get; private set; }
    public TilesetView? TilesetView { get; private set; }
    public MapRenderer? Renderer { get; private set; }

    public string MapInfo => Map is null
        ? "No map"
        : $"{Map.Name} – {Map.Width}×{Map.Height} cells, tileset '{Map.Tileset}' ({TilesetView?.MetatileCount ?? 0} metatiles)";

    // --- Modes and tools ------------------------------------------------------------------

    public EditMode Mode
    {
        get => _mode;
        set
        {
            if (SetField(ref _mode, value))
            {
                foreach (var name in new[]
                         {
                             nameof(IsLowerMode), nameof(IsUpperMode), nameof(IsWallsMode), nameof(IsAboveMode),
                             nameof(IsEventsMode), nameof(IsDrawingMode), nameof(PaletteHint),
                         })
                {
                    OnPropertyChanged(name);
                }
                _dragged = null;
                Invalidate();
            }
        }
    }

    public bool IsLowerMode { get => Mode == EditMode.Lower; set { if (value) Mode = EditMode.Lower; } }
    public bool IsUpperMode { get => Mode == EditMode.Upper; set { if (value) Mode = EditMode.Upper; } }
    public bool IsWallsMode { get => Mode == EditMode.Walls; set { if (value) Mode = EditMode.Walls; } }
    public bool IsAboveMode { get => Mode == EditMode.Above; set { if (value) Mode = EditMode.Above; } }
    public bool IsEventsMode { get => Mode == EditMode.Events; set { if (value) Mode = EditMode.Events; } }

    public bool IsDrawingMode => Mode is EditMode.Lower or EditMode.Upper;
    public int ActiveLayer => Mode == EditMode.Upper ? 1 : 0;

    public string PaletteHint => Mode switch
    {
        EditMode.Walls => "Click an edge of a metatile to block it, the center for a full wall.",
        EditMode.Above => "Click a metatile to draw it above the player (tree tops, roofs). Above tiles never block.",
        EditMode.Events => "Double-click a cell to create or edit an event. Drag events to move them; " +
                           "Delete removes the selected one, Ctrl+C / Ctrl+V copy it.",
        _ => "Drag to pick a brush. Right-click the map to pick up a metatile.",
    };

    public MapTool Tool
    {
        get => _tool;
        set
        {
            if (SetField(ref _tool, value))
            {
                foreach (var name in new[] { nameof(IsPencil), nameof(IsRectangle), nameof(IsFill), nameof(IsEraser), nameof(IsStart) })
                {
                    OnPropertyChanged(name);
                }
                _rectangleStart = null;
                Invalidate();
            }
        }
    }

    public bool IsPencil { get => Tool == MapTool.Pencil; set { if (value) Tool = MapTool.Pencil; } }
    public bool IsRectangle { get => Tool == MapTool.Rectangle; set { if (value) Tool = MapTool.Rectangle; } }
    public bool IsFill { get => Tool == MapTool.Fill; set { if (value) Tool = MapTool.Fill; } }
    public bool IsEraser { get => Tool == MapTool.Eraser; set { if (value) Tool = MapTool.Eraser; } }
    public bool IsStart { get => Tool == MapTool.Start; set { if (value) Tool = MapTool.Start; } }

    public Brush Brush => _brush;
    public PaletteSelection? Selection => _selection;

    public double Zoom
    {
        get => _zoom;
        set
        {
            if (SetField(ref _zoom, Math.Clamp(value, ZoomLevels[0], ZoomLevels[^1])))
            {
                OnPropertyChanged(nameof(ZoomText));
                LayoutChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
            }
        }
    }

    public string ZoomText => $"{Zoom * 100:0}%";

    public void ZoomIn() => Zoom = ZoomLevels.FirstOrDefault(z => z > Zoom, ZoomLevels[^1]);

    public void ZoomOut() => Zoom = ZoomLevels.LastOrDefault(z => z < Zoom, ZoomLevels[0]);

    public bool ShowGrid
    {
        get => _showGrid;
        set
        {
            if (SetField(ref _showGrid, value))
            {
                Invalidate();
            }
        }
    }

    public bool ShowPassability
    {
        get => _showPassability;
        set
        {
            if (SetField(ref _showPassability, value))
            {
                Invalidate();
            }
        }
    }

    /// <summary>Heatmap of sprites per scanline.</summary>
    public bool ShowSpriteLoad
    {
        get => _showSpriteLoad;
        set
        {
            if (SetField(ref _showSpriteLoad, value))
            {
                OnPropertyChanged(nameof(CursorText));
                Invalidate();
            }
        }
    }

    /// <summary>Characters per scanline for every cell, the player included (see <see cref="SpriteLoad"/>).</summary>
    public int[] SpriteLoadMap() => _spriteLoad ??= Map is null ? [] : SpriteLoad.Compute(Map);

    public string SpriteInfo
    {
        get
        {
            if (Map is null)
            {
                return string.Empty;
            }
            var (characters, x, y) = SpriteLoad.Peak(Map, SpriteLoadMap());
            var limit = SpriteLoad.MaxCharacters(Map);
            var weather = SpriteLoad.WeatherTiles(Map) + SpriteLoad.FaceTiles(Map) > 0 ? ", weather and message faces take the rest" : string.Empty;
            return characters > limit
                ? Invariant($"Sprites per line: up to {characters} characters near ({x}, {y}) – over the limit of {limit}{weather}!")
                : Invariant($"Sprites per line: up to {characters} of {limit} characters (incl. the player{weather})");
        }
    }

    public bool SpriteWarning => Map is not null && SpriteLoad.Peak(Map, SpriteLoadMap()).Characters > SpriteLoad.MaxCharacters(Map);

    /// <summary>Passability overlay on the map (always on while editing walls / above flags).</summary>
    public bool PassabilityVisible => ShowPassability || Mode is EditMode.Walls or EditMode.Above;

    // --- Start position ---------------------------------------------------------------------

    public IReadOnlyList<Facing> Facings { get; } = Enum.GetValues<Facing>();

    public Facing StartFacing
    {
        get => _folder.Project.Start.Facing;
        set
        {
            var start = _folder.Project.Start;
            if (value != start.Facing)
            {
                _undo.Do(new StartEdit(start, start.Map, start.X, start.Y, value));
                Refresh();
            }
        }
    }

    public StartSettings Start => _folder.Project.Start;

    public bool StartIsOnThisMap => Map is not null && Start.Map == _mapName;

    public WriteableBitmap? StartSprite => _charsets.Standing(_folder.Project.Player.Charset, Start.Facing);

    // --- Events ------------------------------------------------------------------------------

    public RelayCommand NewEventCommand { get; }
    public RelayCommand EditEventCommand { get; }
    public RelayCommand CopyEventCommand { get; }
    public RelayCommand PasteEventCommand { get; }
    public RelayCommand DeleteEventCommand { get; }
    public RelayCommand NamesCommand { get; }

    public ObservableCollection<EventListItem> Events { get; } = [];

    public EventListItem? SelectedEventItem
    {
        get => Events.FirstOrDefault(e => e.Id == _selectedEventId);
        set
        {
            if (value is not null && value.Id != _selectedEventId)
            {
                SelectEvent(Map?.Events.FirstOrDefault(e => e.Id == value.Id));
            }
        }
    }

    public MapEvent? SelectedEvent => Map?.Events.FirstOrDefault(e => e.Id == _selectedEventId);

    /// <summary>Cell for "New event" and "Paste": the last clicked cell.</summary>
    public (int X, int Y)? SelectedCell => _selectedCell;

    /// <summary>The event being dragged and the cell it would move to.</summary>
    public (MapEvent Event, int X, int Y)? DragPreview =>
        _dragged is { } e && _hover is { } h && (h.X, h.Y) != (e.X, e.Y) ? (e, h.X, h.Y) : null;

    /// <summary>Estimated CPU time per frame of the map.</summary>
    public string CpuInfo => _cpuInfo;

    public string CpuDetails => _cpu is null
        ? "The events of this map cannot be compiled; see the build log."
        : "Logic time per frame (NTSC, 60 frames per second), measured on the engine in Mesen 2:\n" +
          string.Join("\n", _cpu.Details()) +
          "\nAbove 100 % the game slows down on this map.";

    /// <summary>True from 90 % on: the map is close to slowing down.</summary>
    public bool CpuWarning => _cpu is not null && CpuEstimate.Percent(_cpu.WorstClocks) >= 90;

    public string EventsInfo => Map is null
        ? string.Empty
        : Invariant($"{Map.Events.Count} of {EventCompiler.MaxEventsPerMap} events on this map.");

    /// <summary>The standing frame shown for an event on the map (its first page with a graphic).</summary>
    public WriteableBitmap? EventSprite(MapEvent e) =>
        e.Pages.FirstOrDefault(p => p.Charset is not null) is { } page ? _charsets.Standing(page.Charset, page.Facing) : null;

    /// <summary>Puts a new event on a free cell without a dialog (smoke test); returns it or null.</summary>
    public MapEvent? CreateEventAt(int x, int y)
    {
        if (Map is null || !Map.Contains(x, y) || EventTools.At(Map, x, y) is not null)
        {
            return null;
        }
        var created = EventTools.Create(Map, x, y);
        CommitEvent(null, created, "new event");
        return created;
    }

    /// <summary>The event dialog's model for an event of the current map (or a new one).</summary>
    public EventEditorViewModel? EventEditor(MapEvent e, bool isNew) =>
        Map is null || _mapName is null
            ? null
            : new EventEditorViewModel(new EventEditorContext(_folder, _mapName, Map, _charsets, _log), e, isNew);

    /// <summary>Stores the result of an event dialog as one undo step.</summary>
    public void ApplyEventEditor(EventEditorViewModel editor, MapEvent? original)
    {
        var result = editor.Result;
        if (original is not null && Json(original) == Json(result))
        {
            return;
        }
        CommitEvent(original, result, original is null ? "new event" : Invariant($"edit event {result.Id:D4}"));
    }

    // --- Interaction state for the views -------------------------------------------------------

    public (int X, int Y)? Hover => _hover;

    /// <summary>Corners of the rectangle being dragged, if any.</summary>
    public (int X0, int Y0, int X1, int Y1)? RectanglePreview =>
        _rectangleStart is { } s && _hover is { } h ? (s.X, s.Y, h.X, h.Y) : null;

    public string CursorText
    {
        get
        {
            if (Map is null || _hover is not { } h || !Map.Contains(h.X, h.Y))
            {
                return string.Empty;
            }
            var lower = Map.Get(0, h.X, h.Y);
            var upper = Map.Get(1, h.X, h.Y);
            var walls = Tileset is null ? Walls.None : Passability.Of(Tileset, lower) | Passability.Of(Tileset, upper);
            var sprites = ShowSpriteLoad && SpriteLoadMap() is { Length: > 0 } load
                ? Invariant($"  sprites/line {load[h.Y * Map.Width + h.X]}/{SpriteLoad.MaxCharacters(Map)}")
                : string.Empty;
            return $"({h.X}, {h.Y})  lower {Describe(lower)}  upper {Describe(upper)}  walls {(walls == Walls.None ? "none" : walls.ToString())}{sprites}";
        }
    }

    public Walls[] PassabilityMap()
    {
        if (_passability is null && Map is not null && Tileset is not null)
        {
            _passability = Passability.Compute(Map, Tileset);
        }
        return _passability ?? [];
    }

    // --- Map input ---------------------------------------------------------------------------

    public void PointerPressed(int x, int y, bool rightButton, int clickCount = 1)
    {
        if (Map is null || !Map.Contains(x, y))
        {
            return;
        }
        if (IsEventsMode)
        {
            EventPointerPressed(x, y, rightButton, clickCount);
            return;
        }
        if (rightButton)
        {
            if (IsDrawingMode)
            {
                PickUp(Map.Get(ActiveLayer, x, y));
            }
            return;
        }
        if (Tool == MapTool.Start)
        {
            _undo.Do(new StartEdit(Start, _mapName, x, y, Start.Facing));
            _log($"Start position: {_mapName} ({x}, {y})");
            Refresh();
            return;
        }
        if (!IsDrawingMode)
        {
            return;
        }
        switch (Tool)
        {
            case MapTool.Pencil:
            case MapTool.Eraser:
                _stroke = new MapEdit(Map, Tool == MapTool.Eraser ? "erase" : "pencil");
                _strokeAnchor = (x, y);
                StrokeAt(x, y);
                break;
            case MapTool.Rectangle:
                _rectangleStart = (x, y);
                _hover = (x, y);
                Invalidate();
                break;
            case MapTool.Fill:
                Commit(new MapEdit(Map, "fill"), MapTools.Fill(Map, ActiveLayer, x, y, _brush));
                break;
        }
    }

    public void PointerMoved(int x, int y, bool leftButton)
    {
        if (Map is null)
        {
            return;
        }
        x = Math.Clamp(x, 0, Map.Width - 1);
        y = Math.Clamp(y, 0, Map.Height - 1);
        if (_hover != (x, y))
        {
            _hover = (x, y);
            OnPropertyChanged(nameof(CursorText));
            Invalidate();
        }
        if (leftButton && _stroke is not null)
        {
            StrokeAt(x, y);
        }
    }

    public void PointerReleased()
    {
        if (Map is null)
        {
            return;
        }
        if (_dragged is { } dragged)
        {
            _dragged = null;
            if (_hover is { } target && (target.X, target.Y) != (dragged.X, dragged.Y))
            {
                MoveEvent(dragged, target.X, target.Y);
            }
            Invalidate();
        }
        if (_stroke is not null)
        {
            if (!_stroke.IsEmpty)
            {
                _undo.Push(_stroke);
            }
            _stroke = null;
        }
        if (_rectangleStart is { } s && _hover is { } h)
        {
            _rectangleStart = null;
            Commit(new MapEdit(Map, "rectangle"), MapTools.Rectangle(Map, ActiveLayer, s.X, s.Y, h.X, h.Y, _brush));
        }
    }

    public void PointerExited()
    {
        if (_stroke is null && _rectangleStart is null && _dragged is null && _hover is not null)
        {
            _hover = null;
            OnPropertyChanged(nameof(CursorText));
            Invalidate();
        }
    }

    // --- Palette input -----------------------------------------------------------------------

    /// <summary>Picks the brush from a rectangle of metatiles (corners in any order).</summary>
    public void SelectPalette(int column0, int row0, int column1, int row1)
    {
        if (TilesetView is not { } view)
        {
            return;
        }
        var column = Math.Clamp(Math.Min(column0, column1), 0, view.Columns - 1);
        var row = Math.Clamp(Math.Min(row0, row1), 0, view.Rows - 1);
        var width = Math.Clamp(Math.Abs(column1 - column0) + 1, 1, view.Columns - column);
        var height = Math.Clamp(Math.Abs(row1 - row0) + 1, 1, view.Rows - row);
        _selection = new PaletteSelection(column, row, width, height);
        _brush = Brush.FromPalette(column, row, width, height, view.Columns, view.MetatileCount);
        if (Tool is MapTool.Eraser or MapTool.Start)
        {
            Tool = MapTool.Pencil;
        }
        Invalidate();
    }

    /// <summary>Walls mode: toggles one edge (or the full wall); Above mode: toggles the above flag.</summary>
    public void EditMetatile(int index, Walls edge)
    {
        if (Tileset is null || TilesetView is null || index < 0 || index >= TilesetView.MetatileCount)
        {
            return;
        }
        var walls = Tileset.Walls[index];
        var above = Tileset.Above[index];
        if (Mode == EditMode.Walls)
        {
            walls = edge == Walls.All ? (walls == Walls.All ? Walls.None : Walls.All) : walls ^ edge;
        }
        else if (Mode == EditMode.Above)
        {
            above = !above;
        }
        else
        {
            return;
        }
        _undo.Do(new TilesetEdit(Tileset, index, walls, above));
        _passability = null;
        Invalidate();
    }

    // --- Refresh after undo / redo / external changes --------------------------------------------

    public void Refresh()
    {
        RebuildMapList();
        if (_mapName is null || !_folder.Maps.ContainsKey(_mapName))
        {
            SelectedMapName = DefaultMapKey();
        }
        else if (!ReferenceEquals(_folder.Maps[_mapName], Map) || !_folder.Tilesets.ContainsKey(Map!.Tileset) ||
                 !ReferenceEquals(_folder.Tilesets[Map.Tileset], Tileset))
        {
            LoadMap();
        }
        Renderer?.RenderAll();
        _passability = null;
        RebuildEventList();
        OnPropertyChanged(nameof(StartFacing));
        OnPropertyChanged(nameof(CursorText));
        Invalidate();
    }

    public void Dispose()
    {
        Renderer?.Dispose();
        TilesetView?.Dispose();
        _charsets.Dispose();
    }

    // --- Maps and tilesets ------------------------------------------------------------------------

    private IEnumerable<TilesetChoice> TilesetChoices() =>
        _folder.Tilesets.Select(t => new TilesetChoice(t.Key, $"{t.Value.Name} ({t.Key})"));

    private async Task NewMapAsync()
    {
        if (_dialogs() is not { } dialogs)
        {
            return;
        }
        var model = new MapPropertiesViewModel("New map", "New map", 20, 15, [.. TilesetChoices()],
            Map?.Tileset ?? _folder.Tilesets.Keys.FirstOrDefault(), isNewMap: true, songs: _folder.Songs.Keys,
            troops: TroopNames(), pictures: Pictures());
        if (!await dialogs.EditMapPropertiesAsync(model) || model.SelectedTileset is not { } tileset)
        {
            return;
        }
        var key = _folder.NextMapKey();
        var map = new GameMap(model.Name.Trim(), tileset.Key, model.MapWidth, model.MapHeight) { Music = model.Music, Battle = model.Battle, Tint = model.Tint, Weather = model.Weather };
        Array.Fill(map.Lower, (byte)1);                 // first metatile of the tileset
        _undo.Do(new SetMapEdit(_folder, key, map, $"new map {key}"));
        RebuildMapList();
        SelectedMapName = key;
        _log($"New map {key} '{map.Name}' ({map.Width}×{map.Height}).");
    }

    private List<string> TroopNames() => [.. _folder.Database.Troops.Select(t => t.Name)];

    /// <summary>The project's pictures (assets/**/*.png), relative to the project folder.</summary>
    private List<string> Pictures()
    {
        var assets = Path.Combine(_folder.Root, "assets");
        return Directory.Exists(assets)
            ? [.. Directory.GetFiles(assets, "*.png", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(_folder.Root, f).Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal)]
            : [];
    }

    private void DuplicateMap()
    {
        if (Map is null)
        {
            return;
        }
        var key = _folder.NextMapKey();
        _undo.Do(new SetMapEdit(_folder, key, Map.Clone($"{Map.Name} (copy)"), $"duplicate map {_mapName}"));
        RebuildMapList();
        SelectedMapName = key;
    }

    private async Task EditMapPropertiesAsync()
    {
        if (_dialogs() is not { } dialogs || Map is not { } map || _mapName is not { } key)
        {
            return;
        }
        var model = new MapPropertiesViewModel($"Map properties – {key}", map.Name, map.Width, map.Height,
            [.. TilesetChoices()], map.Tileset, isNewMap: false, map.Music, _folder.Songs.Keys, map.Battle, TroopNames(), Pictures(), map.Tint, map.Weather);
        if (!await dialogs.EditMapPropertiesAsync(model) || model.SelectedTileset is not { } tileset)
        {
            return;
        }
        var resized = model.MapWidth != map.Width || model.MapHeight != map.Height;
        var name = model.Name.Trim();
        var music = model.Music;
        var battle = model.Battle;
        var tint = model.Tint;
        var sameTint = (tint?.Red, tint?.Green, tint?.Blue) == (map.Tint?.Red, map.Tint?.Green, map.Tint?.Blue)
                       || (tint is null && map.Tint is { IsNone: true });
        var weather = model.Weather;
        var sameWeather = (weather?.Kind ?? WeatherKind.None, weather?.Strength) == (map.Weather?.Kind ?? WeatherKind.None, map.Weather is { IsNone: false } ? map.Weather.Strength : null);
        var sameBattle = battle.EncounterSteps == map.Battle.EncounterSteps && battle.Troops.SequenceEqual(map.Battle.Troops) &&
                         battle.Background == map.Battle.Background;
        if (!resized && name == map.Name && tileset.Key == map.Tileset && music.Mode == map.Music.Mode && music.Song == map.Music.Song && sameBattle && sameTint && sameWeather)
        {
            return;
        }
        var anchor = model.SelectedAnchor;
        var updated = resized
            ? map.Resized(model.MapWidth, model.MapHeight, anchor.X, anchor.Y, fill: 1)
            : map.Clone();
        updated.Name = name;
        updated.Tileset = tileset.Key;
        updated.Music = music;
        updated.Battle = battle;
        updated.Tint = tint;
        updated.Weather = weather;

        var edits = new List<IEdit> { new SetMapEdit(_folder, key, updated, "map properties") };
        var start = Start;
        if (resized && start.Map == key)
        {
            // the start position moves with the map content
            var x = Math.Clamp(start.X + GameMap.ResizeOffset(map.Width, updated.Width, anchor.X), 0, updated.Width - 1);
            var y = Math.Clamp(start.Y + GameMap.ResizeOffset(map.Height, updated.Height, anchor.Y), 0, updated.Height - 1);
            edits.Add(new StartEdit(start, key, x, y, start.Facing));
        }
        _undo.Do(new CompositeEdit(resized ? $"resize map {key}" : "map properties", [.. edits]));
        Refresh();
    }

    private async Task DeleteMapAsync()
    {
        if (_dialogs() is not { } dialogs || Map is not { } map || _mapName is not { } key)
        {
            return;
        }
        if (Start.Map == key)
        {
            _log($"Map {key} holds the player's start position and cannot be deleted. " +
                 "Place the start on another map first (Start tool).");
            return;
        }
        if (!await dialogs.ConfirmAsync("Delete map", $"Delete map {key} '{map.Name}'? You can undo this until you close the project.", "Delete"))
        {
            return;
        }
        _undo.Do(new SetMapEdit(_folder, key, null, $"delete map {key}"));
        Refresh();
    }

    private async Task ImportTilesetAsync()
    {
        if (_dialogs() is not { } dialogs ||
            await dialogs.PickPngAsync("Import tileset image (PNG made of 16×16 metatiles)") is not { } path)
        {
            return;
        }
        RgbaImage image;
        try
        {
            image = Png.Load(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            _log($"error: {Path.GetFileName(path)} cannot be read: {ex.Message}");
            return;
        }
        var problems = new List<string>();
        var count = image.Width / Tileset.MetatileSize * (image.Height / Tileset.MetatileSize);
        if (image.Width % Tileset.MetatileSize != 0 || image.Height % Tileset.MetatileSize != 0 || count == 0)
        {
            problems.Add($"The image is {image.Width}×{image.Height} pixels; width and height must be multiples of 16 (one metatile).");
        }
        else if (count > Tileset.MaxMetatiles)
        {
            problems.Add($"The image has {count} metatiles; a tileset can have at most {Tileset.MaxMetatiles} (map cells are bytes).");
        }
        var graphics = problems.Count == 0
            ? BgTileConverter.Convert(image, AssetCompiler.FirstMapPalette, AssetCompiler.MaxMapPalettes, AssetCompiler.MaxMapTiles, problems)
            : null;
        if (graphics is null)
        {
            _log($"Tileset {Path.GetFileName(path)} was not imported:");
            foreach (var problem in problems)
            {
                _log("  " + problem);
            }
            return;
        }
        try
        {
            var key = _folder.ImportTileset(path, Path.GetFileNameWithoutExtension(path));
            var tileset = _folder.Tilesets[key];
            tileset.Resize(count);
            _undo.Push(new AddTilesetEdit(_folder, key, tileset));
            _log($"Imported tileset '{key}': {count} metatiles, {graphics.TileCount} unique 8×8 tiles, " +
                 $"{graphics.Palettes.Count} palette(s). Choose it for a map in Map properties.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"error: could not copy the image into the project: {ex.Message}");
        }
    }

    private void RebuildMapList()
    {
        var items = _folder.Maps
            .Select(m => new MapListItem(m.Key, $"{m.Key} · {m.Value.Name}{(m.Key == Start.Map ? "  ⚑" : string.Empty)}"))
            .ToList();
        if (!items.SequenceEqual(Maps))
        {
            Maps.Clear();
            foreach (var item in items)
            {
                Maps.Add(item);
            }
        }
        OnPropertyChanged(nameof(SelectedMapItem));
        DeleteMapCommand.RaiseCanExecuteChanged();
    }

    private string? DefaultMapKey()
    {
        var start = _folder.Project.Start.Map;
        return start is not null && _folder.Maps.ContainsKey(start) ? start : _folder.Maps.Keys.FirstOrDefault();
    }

    // --- Events --------------------------------------------------------------------------------

    private void EventPointerPressed(int x, int y, bool rightButton, int clickCount)
    {
        var e = EventTools.At(Map!, x, y);
        _selectedCell = (x, y);
        SelectEvent(e);
        if (rightButton)
        {
            return;
        }
        if (clickCount >= 2)
        {
            _dragged = null;
            _ = e is null ? NewEventAsync() : EditEventAsync(e);
            return;
        }
        _dragged = e;
    }

    private void SelectEvent(MapEvent? e)
    {
        _selectedEventId = e?.Id;
        if (e is not null)
        {
            _selectedCell = (e.X, e.Y);
        }
        OnPropertyChanged(nameof(SelectedEventItem));
        foreach (var command in new[] { EditEventCommand, CopyEventCommand, DeleteEventCommand })
        {
            command.RaiseCanExecuteChanged();
        }
        Invalidate();
    }

    private async Task NewEventAsync()
    {
        if (Map is null)
        {
            return;
        }
        var (x, y) = _selectedCell ?? (Start.Map == _mapName ? (Start.X, Start.Y) : (0, 0));
        if (EventTools.At(Map, x, y) is { } existing)
        {
            _log(Invariant($"Event {existing.Id:D4} '{existing.Name}' is already on ({x}, {y}). Click a free cell first."));
            return;
        }
        if (Map.Events.Count >= EventCompiler.MaxEventsPerMap)
        {
            _log(Invariant($"A map can have at most {EventCompiler.MaxEventsPerMap} events."));
            return;
        }
        if (_dialogs() is not { } dialogs || EventEditor(EventTools.Create(Map, x, y), isNew: true) is not { } editor ||
            !await dialogs.EditEventAsync(editor))
        {
            return;
        }
        ApplyEventEditor(editor, null);
    }

    private async Task EditEventAsync(MapEvent? e)
    {
        if (e is null || _dialogs() is not { } dialogs || EventEditor(e, isNew: false) is not { } editor ||
            !await dialogs.EditEventAsync(editor))
        {
            return;
        }
        // the dialog is modal, but undo history may have changed the map meanwhile
        if (Map is not null && Map.Events.Contains(e))
        {
            ApplyEventEditor(editor, e);
        }
    }

    private void CopyEvent()
    {
        if (SelectedEvent is { } e)
        {
            EventClipboard.Event = ProjectJson.Clone(e);
            PasteEventCommand.RaiseCanExecuteChanged();
            _log(Invariant($"Copied event {e.Id:D4} '{e.Name}'. Select a free cell and paste it (Ctrl+V)."));
        }
    }

    private void PasteEvent()
    {
        if (Map is null || EventClipboard.Event is not { } source || _selectedCell is not { } cell)
        {
            return;
        }
        if (EventTools.At(Map, cell.X, cell.Y) is not null)
        {
            _log("The selected cell already has an event. Click a free cell first.");
            return;
        }
        CommitEvent(null, EventTools.CopyTo(source, Map, cell.X, cell.Y), "paste event");
    }

    private void DeleteEvent()
    {
        if (Map is null || SelectedEvent is not { } e)
        {
            return;
        }
        _undo.Do(new SetEventsEdit(Map, EventTools.Remove(Map.Events, e), Invariant($"delete event {e.Id:D4}")));
        _selectedEventId = null;
        RebuildEventList();
        SelectEvent(null);
    }

    private void MoveEvent(MapEvent e, int x, int y)
    {
        if (Map is null || !Map.Contains(x, y))
        {
            return;
        }
        if (EventTools.At(Map, x, y) is { } other)
        {
            _log(Invariant($"Event {other.Id:D4} '{other.Name}' is already on ({x}, {y})."));
            return;
        }
        var moved = ProjectJson.Clone(e);
        (moved.X, moved.Y) = (x, y);
        CommitEvent(e, moved, Invariant($"move event {e.Id:D4}"));
    }

    private void CommitEvent(MapEvent? original, MapEvent updated, string description)
    {
        _undo.Do(new SetEventsEdit(Map!, EventTools.Replace(Map!.Events, original, updated), description));
        RebuildEventList();
        SelectEvent(updated);
    }

    private async Task EditNamesAsync()
    {
        if (_dialogs() is not { } dialogs)
        {
            return;
        }
        var model = new NamesViewModel(_folder.System);
        if (await dialogs.EditNamesAsync(model) && model.Changed(_folder.System))
        {
            _undo.Do(new SystemDataEdit(_folder, model.Build()));
            RebuildEventList();
        }
    }

    private void RebuildEventList()
    {
        var items = Map?.Events
            .OrderBy(e => e.Id)
            .Select(e => new EventListItem(e.Id, Invariant($"{e.Id:D4} · {e.Name}  ({e.X}, {e.Y})")))
            .ToList() ?? [];
        if (!items.SequenceEqual(Events))
        {
            Events.Clear();
            foreach (var item in items)
            {
                Events.Add(item);
            }
        }
        if (_selectedEventId is { } id && Map?.Events.All(e => e.Id != id) != false)
        {
            _selectedEventId = null;
        }
        OnPropertyChanged(nameof(SelectedEventItem));
        OnPropertyChanged(nameof(EventsInfo));
        UpdateCpuEstimate();
        foreach (var command in new[] { NewEventCommand, EditEventCommand, CopyEventCommand, PasteEventCommand, DeleteEventCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private static string Json(MapEvent e) => JsonSerializer.Serialize(e, ProjectJson.Options);

    private void UpdateCpuEstimate()
    {
        _spriteLoad = null;
        OnPropertyChanged(nameof(SpriteInfo));
        OnPropertyChanged(nameof(SpriteWarning));
        _cpu = null;
        _cpuInfo = string.Empty;
        if (Map is not null && _mapName is not null)
        {
            var errors = new List<string>();
            if (!_fontLoaded)
            {
                _fontLoaded = true;
                try
                {
                    _font = CompiledFont.Convert(Png.Load(_folder.Resolve(_folder.Project.Text.Font)), errors);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    _log($"warning: font {_folder.Project.Text.Font}: {ex.Message}");
                }
            }
            _cpu = _font is null ? null : CpuEstimator.ForMap(_folder, _mapName, errors, _font);
            _cpuInfo = _cpu?.Summary ?? "CPU: unknown (the events have errors, build to see them)";
        }
        OnPropertyChanged(nameof(CpuInfo));
        OnPropertyChanged(nameof(CpuDetails));
        OnPropertyChanged(nameof(CpuWarning));
    }

    // --- Helpers -------------------------------------------------------------------------------

    private void LoadMap()
    {
        Renderer?.Dispose();
        TilesetView?.Dispose();
        Renderer = null;
        TilesetView = null;
        Tileset = null;
        _passability = null;
        Map = _mapName is not null && _folder.Maps.TryGetValue(_mapName, out var map) ? map : null;
        if (Map is not null && _folder.Tilesets.TryGetValue(Map.Tileset, out var tileset))
        {
            try
            {
                TilesetView = new TilesetView(Png.Load(_folder.Resolve(tileset.Image)));
                tileset.Resize(TilesetView.MetatileCount);
                Tileset = tileset;
                Renderer = new MapRenderer(Map, TilesetView);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _log($"error: tileset image {tileset.Image}: {ex.Message}");
            }
        }
        else if (Map is not null)
        {
            _log($"error: map '{_mapName}' uses the unknown tileset '{Map.Tileset}'.");
        }
        OnPropertyChanged(nameof(MapInfo));
        OnPropertyChanged(nameof(StartIsOnThisMap));
        foreach (var command in new[] { DuplicateMapCommand, MapPropertiesCommand, DeleteMapCommand })
        {
            command.RaiseCanExecuteChanged();
        }
        _hover = null;
        _dragged = null;
        _selectedCell = null;
        _selectedEventId = null;
        RebuildEventList();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    private void StrokeAt(int x, int y)
    {
        var brush = Tool == MapTool.Eraser ? Brush.Empty : _brush;
        // snap to the brush grid of the stroke, so larger brushes tile seamlessly
        var sx = _strokeAnchor.X + (int)Math.Floor((x - _strokeAnchor.X) / (double)brush.Width) * brush.Width;
        var sy = _strokeAnchor.Y + (int)Math.Floor((y - _strokeAnchor.Y) / (double)brush.Height) * brush.Height;
        var applied = _stroke!.Apply(MapTools.Stamp(Map!, ActiveLayer, sx, sy, brush));
        if (applied.Count > 0)
        {
            Renderer?.Render(applied);
            _passability = null;
            Invalidate();
        }
    }

    private void Commit(MapEdit edit, List<CellChange> changes)
    {
        var applied = edit.Apply(changes);
        if (!edit.IsEmpty)
        {
            _undo.Push(edit);
        }
        Renderer?.Render(applied);
        _passability = null;
        Invalidate();
    }

    private void PickUp(byte value)
    {
        if (value == 0 || TilesetView is not { } view || value > view.MetatileCount)
        {
            Tool = MapTool.Eraser;
            return;
        }
        var index = value - 1;
        SelectPalette(index % view.Columns, index / view.Columns, index % view.Columns, index / view.Columns);
    }

    private string Describe(byte value) => value == 0 ? "–" : $"#{value - 1}";

    private void Invalidate()
    {
        OnPropertyChanged(nameof(PassabilityVisible));
        Invalidated?.Invoke(this, EventArgs.Empty);
    }
}
