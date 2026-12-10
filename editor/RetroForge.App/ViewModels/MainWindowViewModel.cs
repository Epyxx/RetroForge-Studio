// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using RetroForge.App.Rendering;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Emulation;
using RetroForge.Compiler.Rom;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.App.ViewModels;

/// <summary>A size choice for the cartridge combo boxes.</summary>
public sealed record SizeOption(int Kb, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Main window: project files, the map editor, game / cartridge settings with a live
/// ROM header preview, build and run.
/// </summary>
public sealed class MainWindowViewModel : ViewModelBase
{
    public const string StarterTemplate = "templates/starter/Starter.rfproj";

    private static readonly SizeOption[] RomSizeOptions =
        new[] { 256, 512, 1024, 1536, 2048, 3072, 4096 }
            .Select(kb => new SizeOption(kb, $"{kb} KiB ({kb / 128} Mbit)"))
            .ToArray();

    private static readonly SizeOption[] SramSizeOptions =
        new[] { 0, 2, 8, 32, 64, 128 }
            .Select(kb => new SizeOption(kb, kb == 0 ? "None" : $"{kb} KiB ({kb * 8} Kbit)"))
            .ToArray();

    private readonly StringBuilder _log = new();
    private readonly Toolchain? _toolchain;
    private readonly string? _toolchainError;
    private readonly string? _rootDirectory;
    private readonly UndoStack _undo = new();

    private ProjectFolder? _folder;
    private RfProject _project = new();       // placeholder while no project is open
    private MapEditorViewModel? _mapEditor;
    private AudioViewModel? _audio;
    private DatabaseViewModel? _database;
    private bool _settingsDirty;
    private bool _isBusy;
    private string _status = "Ready";
    private string? _lastRomPath;

    public MainWindowViewModel()
    {
        try
        {
            _toolchain = Toolchain.Locate();
            _rootDirectory = _toolchain.RootDirectory;
        }
        catch (InvalidOperationException ex)
        {
            _toolchainError = ex.Message;
            _rootDirectory = Toolchain.FindRoot(AppContext.BaseDirectory);
        }
        _undo.Changed += (_, _) => OnUndoChanged();

        NewCommand = new RelayCommand(NewProjectAsync, () => !IsBusy && _rootDirectory is not null);
        OpenCommand = new RelayCommand(OpenProjectAsync, () => !IsBusy);
        SaveCommand = new RelayCommand(SaveProject, () => !IsBusy && HasProject);
        UndoCommand = new RelayCommand(() => UndoRedo(redo: false), () => !IsBusy && _undo.CanUndo);
        RedoCommand = new RelayCommand(() => UndoRedo(redo: true), () => !IsBusy && _undo.CanRedo);
        BuildCommand = new RelayCommand(() => BuildAsync(run: false), () => !IsBusy && HasProject && _toolchain is not null);
        RunCommand = new RelayCommand(() => BuildAsync(run: true),
            () => !IsBusy && HasProject && _toolchain?.MesenPath is not null);
        ZoomInCommand = new RelayCommand(() => MapEditor?.ZoomIn());
        ZoomOutCommand = new RelayCommand(() => MapEditor?.ZoomOut());

        AppendLog("RetroForge Studio – map and event editor");
        AppendLog(_toolchain is null
            ? $"Toolchain: {_toolchainError}"
            : $"Toolchain: ca65 {_toolchain.Ca65Path}\n           Mesen {(_toolchain.MesenPath ?? "not found")}");
        AppendLog("Create a project from the starter template (File > New Project) or open one.");
        Refresh();
    }

    // --- Dialog hooks, provided by the view ---------------------------------------

    public Func<Task<string?>>? PickProjectToOpen { get; set; }

    /// <summary>Asks for the new project's name and parent folder; returns the chosen .rfproj path.</summary>
    public Func<string, Task<string?>>? PickNewProjectLocation { get; set; }

    /// <summary>Editor dialogs (map properties, file pickers, confirmations).</summary>
    public IEditorDialogs? Dialogs { get; set; }

    /// <summary>Unsaved changes: true = save, false = discard, null = cancel.</summary>
    public Func<Task<bool?>>? AskSaveChanges { get; set; }

    /// <summary>Lets the user save or discard unsaved changes; false if they cancelled.</summary>
    public async Task<bool> ConfirmCloseProjectAsync()
    {
        if (!IsDirty || AskSaveChanges is null)
        {
            return true;
        }
        switch (await AskSaveChanges())
        {
            case true:
                SaveProject();
                return !IsDirty;
            case false:
                return true;
            default:
                return false;
        }
    }

    // --- Commands ---------------------------------------------------------------------

    public RelayCommand NewCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand BuildCommand { get; }
    public RelayCommand RunCommand { get; }
    public RelayCommand ZoomInCommand { get; }
    public RelayCommand ZoomOutCommand { get; }

    // --- Choices ----------------------------------------------------------------------

    public IReadOnlyList<MapMode> MapModes { get; } = Enum.GetValues<MapMode>();
    public IReadOnlyList<Destination> Destinations { get; } = Enum.GetValues<Destination>();
    public IReadOnlyList<SizeOption> RomSizes => RomSizeOptions;
    public IReadOnlyList<SizeOption> SramSizes => SramSizeOptions;

    // --- Project ----------------------------------------------------------------------

    public bool HasProject => _folder is not null;

    /// <summary>The Audio tab.</summary>
    public AudioViewModel? Audio
    {
        get => _audio;
        private set
        {
            var old = _audio;
            if (SetField(ref _audio, value))
            {
                old?.Dispose();
            }
        }
    }

    /// <summary>The Database tab.</summary>
    public DatabaseViewModel? Database
    {
        get => _database;
        private set
        {
            var old = _database;
            if (SetField(ref _database, value))
            {
                old?.Dispose();
            }
        }
    }

    public MapEditorViewModel? MapEditor
    {
        get => _mapEditor;
        private set
        {
            var old = _mapEditor;
            if (SetField(ref _mapEditor, value))
            {
                old?.Dispose();
            }
        }
    }

    public string Name
    {
        get => _project.Name;
        set => Update(() => _project.Name = value);
    }

    public string Title
    {
        get => _project.Header.Title;
        set => Update(() => _project.Header.Title = value);
    }

    public string MakerCode
    {
        get => _project.Header.MakerCode;
        set => Update(() => _project.Header.MakerCode = value.ToUpperInvariant());
    }

    public string GameCode
    {
        get => _project.Header.GameCode;
        set => Update(() => _project.Header.GameCode = value.ToUpperInvariant());
    }

    public Destination Destination
    {
        get => _project.Header.Destination;
        set => Update(() => _project.Header.Destination = value);
    }

    public decimal Version
    {
        get => _project.Header.Version;
        set => Update(() => _project.Header.Version = (byte)Math.Clamp(value, 0, 255));
    }

    public MapMode MapMode
    {
        get => _project.Cartridge.MapMode;
        set => Update(() => _project.Cartridge.MapMode = value);
    }

    public bool FastRom
    {
        get => _project.Cartridge.FastRom;
        set => Update(() => _project.Cartridge.FastRom = value);
    }

    public SizeOption? RomSize
    {
        get => RomSizeOptions.FirstOrDefault(o => o.Kb == _project.Cartridge.RomSizeKb);
        set
        {
            if (value is not null)
            {
                Update(() => _project.Cartridge.RomSizeKb = value.Kb);
            }
        }
    }

    public SizeOption? SramSize
    {
        get => SramSizeOptions.FirstOrDefault(o => o.Kb == _project.Cartridge.SramSizeKb);
        set
        {
            if (value is not null)
            {
                Update(() => _project.Cartridge.SramSizeKb = value.Kb);
            }
        }
    }

    public bool Battery
    {
        get => _project.Cartridge.Battery;
        set => Update(() => _project.Cartridge.Battery = value);
    }

    private const string NoChoice = "(none)";

    /// <summary>"(none)" and every PNG in the project's assets folder.</summary>
    public IReadOnlyList<string> TitlePictures => _folder is null || !Directory.Exists(Path.Combine(_folder.Root, "assets"))
        ? [NoChoice]
        : [NoChoice, .. Directory.GetFiles(Path.Combine(_folder.Root, "assets"), "*.png", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_folder.Root, f).Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal)];

    public string TitlePicture
    {
        get => _project.TitleScreen.Picture ?? NoChoice;
        set => Update(() => _project.TitleScreen.Picture = value is null or NoChoice ? null : value);
    }

    /// <summary>"(none)" and the project's songs.</summary>
    public IReadOnlyList<string> TitleSongs => _folder is null ? [NoChoice] : [NoChoice, .. _folder.Songs.Keys];

    public bool SkipTitle
    {
        get => _project.TitleScreen.Skip;
        set => Update(() => _project.TitleScreen.Skip = value);
    }

    public string TitleMusic
    {
        get => _project.TitleScreen.Music ?? NoChoice;
        set => Update(() => _project.TitleScreen.Music = value is null or NoChoice ? null : value);
    }

    public string BattleBackground
    {
        get => _project.Battle.Background ?? NoChoice;
        set => Update(() => _project.Battle.Background = value is null or NoChoice ? null : value);
    }

    public string BattleMusic
    {
        get => _project.Battle.Music ?? NoChoice;
        set => Update(() => _project.Battle.Music = value is null or NoChoice ? null : value);
    }

    public string VictoryMusic
    {
        get => _project.Battle.VictoryMusic ?? NoChoice;
        set => Update(() => _project.Battle.VictoryMusic = value is null or NoChoice ? null : value);
    }

    public IReadOnlyList<Choice<WindowPosition>> WindowPositions => SettingChoices.Positions;

    /// <summary>Where the title's command window is.</summary>
    public Choice<WindowPosition>? TitleCommandPosition
    {
        get => SettingChoices.Positions.FirstOrDefault(c => c.Value == _project.TitleScreen.CommandPosition);
        set
        {
            if (value is not null && value.Value != _project.TitleScreen.CommandPosition)
            {
                Update(() => _project.TitleScreen.CommandPosition = value.Value);
            }
        }
    }

    public IReadOnlyList<Choice<MoveSpeed>> PlayerSpeeds => SettingChoices.Speeds;

    /// <summary>The player's speed at the start of a new game.</summary>
    public Choice<MoveSpeed>? PlayerSpeed
    {
        get => SettingChoices.Speeds.FirstOrDefault(c => c.Value == _project.Player.Speed);
        set
        {
            if (value is not null && value.Value != _project.Player.Speed)
            {
                Update(() => _project.Player.Speed = value.Value);
            }
        }
    }

    public static IReadOnlyList<Choice<HudCorner>> HudCorners { get; } =
    [
        new(HudCorner.TopLeft, "Top left"), new(HudCorner.TopRight, "Top right"),
        new(HudCorner.BottomLeft, "Bottom left"), new(HudCorner.BottomRight, "Bottom right"),
    ];

    public bool HudGold
    {
        get => _project.Hud.Gold;
        set => UpdateHud(() => _project.Hud.Gold = value);
    }

    public bool HudHp
    {
        get => _project.Hud.Hp;
        set => UpdateHud(() => _project.Hud.Hp = value);
    }

    public bool HudMp
    {
        get => _project.Hud.Mp;
        set => UpdateHud(() => _project.Hud.Mp = value);
    }

    public bool HudMapName
    {
        get => _project.Hud.MapName;
        set => UpdateHud(() => _project.Hud.MapName = value);
    }

    public bool HudFrame
    {
        get => _project.Hud.Frame;
        set => UpdateHud(() => _project.Hud.Frame = value);
    }

    public bool HudHidden
    {
        get => _project.Hud.Hidden;
        set => UpdateHud(() => _project.Hud.Hidden = value);
    }

    public Choice<HudCorner>? HudCornerChoice
    {
        get => HudCorners.FirstOrDefault(c => c.Value == _project.Hud.Corner);
        set
        {
            if (value is not null && value.Value != _project.Hud.Corner)
            {
                UpdateHud(() => _project.Hud.Corner = value.Value);
            }
        }
    }

    /// <summary>The HUD on a 256×224 screen with sample values, or null.</summary>
    public WriteableBitmap? HudPicture { get; private set; }

    /// <summary>Why there is no preview, or what it shows.</summary>
    public string HudInfo { get; private set; } = string.Empty;

    private void UpdateHud(Action change, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        Update(change, propertyName);
        RefreshHud();
    }

    /// <summary>Draws the HUD preview again (on loading and after a HUD setting changed).</summary>
    public void RefreshHud()
    {
        var errors = new List<string>();
        HudPicture = _folder is null || !_project.Hud.HasLines ? null : HudPreview.Render(_folder, errors);
        HudInfo = errors.Count > 0 ? string.Join("\n", errors)
            : !_project.Hud.HasLines ? "Without gold, HP or MP there is no HUD" + (_project.Hud.MapName ? ", only the map's name on entering a map." : ".")
            : "Sample values: 1234 gold, the leader with 45 of 52 HP and 12 of 20 MP. The labels are terms of the database.";
        OnPropertyChanged(nameof(HudPicture));
        OnPropertyChanged(nameof(HudInfo));
    }

    public decimal SaveFiles
    {
        get => _project.Menu.SaveFiles;
        set => Update(() => _project.Menu.SaveFiles = (int)Math.Clamp(value, MenuSettings.MinSaveFiles, MenuSettings.MaxSaveFiles));
    }

    /// <summary>Every main menu command: the shown ones in their order, then the hidden ones.</summary>
    public ObservableCollection<MenuCommandEntry> MenuCommands { get; } = [];

    private void LoadMenuCommands()
    {
        MenuCommands.Clear();
        var shown = _project.Menu.Commands.Where(Enum.IsDefined).Distinct().ToList();
        foreach (var command in shown.Concat(Enum.GetValues<MainMenuCommand>().Except(shown)))
        {
            MenuCommands.Add(new MenuCommandEntry(command, shown.Contains(command), this));
        }
    }

    /// <summary>The list changed: the project gets the shown commands in their order.</summary>
    internal void ApplyMenuCommands() =>
        Update(() => _project.Menu.Commands = [.. MenuCommands.Where(e => e.Shown).Select(e => e.Command)], nameof(MenuCommands));

    internal void MoveMenuCommand(MenuCommandEntry entry, int delta)
    {
        var index = MenuCommands.IndexOf(entry);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= MenuCommands.Count)
        {
            return;
        }
        MenuCommands.Move(index, target);
        ApplyMenuCommands();
    }

    // --- Derived state -----------------------------------------------------------------

    public bool IsDirty => _settingsDirty || _undo.IsDirty;

    public string WindowTitle =>
        $"RetroForge Studio – {(_folder is null ? "no project" : Path.GetFileName(_folder.ProjectFile))}{(IsDirty ? " *" : string.Empty)}";

    public string UndoText => _undo.UndoDescription is { } d ? $"Undo {d}" : "Undo";
    public string RedoText => _undo.RedoDescription is { } d ? $"Redo {d}" : "Redo";

    public string HeaderPreview { get; private set; } = string.Empty;

    public ObservableCollection<string> Problems { get; } = [];

    public bool HasProblems => Problems.Count > 0;

    public string BuildLogText => _log.ToString();

    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                RaiseCommandStates();
            }
        }
    }

    // --- Actions ------------------------------------------------------------------------

    /// <summary>
    /// --smoke-test mode: opens a project, checks that drawing and undo work on its
    /// start map (without saving) and builds it.
    /// </summary>
    public async Task<bool> LoadAndBuildAsync(string path)
    {
        if (!TryOpen(path))
        {
            return false;
        }
        var mapOk = SelfTestEditor();
        var audioOk = Audio?.SelfTest() == true && !_undo.IsDirty;
        var databaseOk = Database?.SelfTest() == true && !_undo.IsDirty;
        var editorOk = mapOk && audioOk && databaseOk;
        AppendLog(editorOk
            ? "Editor self-test: draw, undo, redo, map duplicate, event, song and database editing OK."
            : $"error: editor self-test failed ({(!mapOk ? "map editing" : !audioOk ? "song editing" : "database editing")}).");
        await BuildAsync(run: false);
        return editorOk && _lastRomPath is not null && Status.StartsWith("Built", StringComparison.Ordinal);
    }

    public bool TryOpen(string path)
    {
        try
        {
            Load(ProjectFolder.Load(path));
            AppendLog($"Opened {path}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or System.Text.Json.JsonException or ArgumentException)
        {
            AppendLog($"error: could not open {path}: {ex.Message}");
            return false;
        }
    }

    private async Task NewProjectAsync()
    {
        if (_rootDirectory is null || PickNewProjectLocation is null || !await ConfirmCloseProjectAsync() ||
            await PickNewProjectLocation("My Game" + ProjectSerializer.FileExtension) is not { } chosen)
        {
            return;
        }
        // <parent>/<Name>/<Name>.rfproj: every project gets its own folder
        var name = Path.GetFileNameWithoutExtension(chosen);
        var target = Path.Combine(Path.GetDirectoryName(chosen)!, name, name + ProjectSerializer.FileExtension);
        try
        {
            var template = Path.Combine(_rootDirectory, StarterTemplate.Replace('/', Path.DirectorySeparatorChar));
            Load(ProjectTemplate.Create(template, target, name));
            AppendLog($"Created {target} from the starter template.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppendLog($"error: could not create the project: {ex.Message}");
        }
    }

    private async Task OpenProjectAsync()
    {
        if (PickProjectToOpen is not null && await ConfirmCloseProjectAsync() && await PickProjectToOpen() is { } path)
        {
            TryOpen(path);
        }
    }

    private void SaveProject()
    {
        if (_folder is null)
        {
            return;
        }
        try
        {
            _folder.Save();
            _settingsDirty = false;
            _undo.MarkSaved();
            AppendLog($"Saved {_folder.ProjectFile}");
            Status = "Saved";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog($"error: could not save: {ex.Message}");
        }
    }

    private void UndoRedo(bool redo)
    {
        var edit = redo ? _undo.Redo() : _undo.Undo();
        if (edit is not null)
        {
            Status = $"{(redo ? "Redo" : "Undo")}: {edit.Description}";
            MapEditor?.Refresh();
            Audio?.Refresh();
            Database?.Refresh();
        }
    }

    private async Task BuildAsync(bool run)
    {
        if (_toolchain is null || _folder is null)
        {
            return;
        }
        IsBusy = true;
        Status = "Building...";
        AppendLog(string.Empty);
        var outputDirectory = Path.Combine(_folder.Root, "build");
        // build from a saved snapshot, so later edits cannot race with the build
        var snapshot = Snapshot(_folder);

        var result = await Task.Run(() => new BuildPipeline(_toolchain).Build(
            snapshot, outputDirectory, message => Dispatcher.UIThread.Post(() => AppendLog(message.ToString()))));

        if (result.Success)
        {
            _lastRomPath = result.RomPath;
            Status = $"Built {Path.GetFileName(result.RomPath)}";
            if (run)
            {
                try
                {
                    new MesenRunner(_toolchain).Launch(result.RomPath!);
                    AppendLog("Started Mesen 2 (randomized power-on state).");
                }
                catch (InvalidOperationException ex)
                {
                    AppendLog($"error: {ex.Message}");
                }
            }
        }
        else
        {
            Status = "Build failed";
        }
        IsBusy = false;
    }

    /// <summary>Builds a battle test (a changed copy of the project, into build/battle-test) and starts it in Mesen 2.</summary>
    public async Task BattleTestAsync(Compiler.Battle.BattleTestSetup setup)
    {
        if (_toolchain is null || _folder is null || IsBusy)
        {
            return;
        }
        IsBusy = true;
        Status = "Building the battle test...";
        AppendLog(string.Empty);
        var snapshot = Snapshot(_folder);
        Compiler.Battle.BattleTest.Apply(snapshot, setup);
        var outputDirectory = Path.Combine(_folder.Root, "build", "battle-test");
        var result = await Task.Run(() => new BuildPipeline(_toolchain).Build(
            snapshot, outputDirectory, message => Dispatcher.UIThread.Post(() => AppendLog(message.ToString()))));
        if (result.Success)
        {
            Status = $"Built the battle test {Path.GetFileName(result.RomPath)}";
            try
            {
                new MesenRunner(_toolchain).Launch(result.RomPath!);
                AppendLog("Started the battle test in Mesen 2.");
            }
            catch (InvalidOperationException ex)
            {
                AppendLog($"error: {ex.Message}");
            }
        }
        else
        {
            Status = "Battle test failed to build";
        }
        IsBusy = false;
    }

    /// <summary>Deep copy of the project data (images stay on disk and are read by the build).</summary>
    private static ProjectFolder Snapshot(ProjectFolder folder)
    {
        var copy = new ProjectFolder(folder.ProjectFile,
            ProjectSerializer.Deserialize(ProjectSerializer.Serialize(folder.Project)))
        {
            System = ProjectJson.Clone(folder.System),
            Audio = ProjectJson.Clone(folder.Audio),
            Database = ProjectJson.Clone(folder.Database),
        };
        foreach (var (key, text) in folder.Songs)
        {
            copy.Songs[key] = text;
        }
        foreach (var (key, text) in folder.SoundEffects)
        {
            copy.SoundEffects[key] = text;
        }
        foreach (var (key, map) in folder.Maps)
        {
            copy.Maps[key] = ProjectFolder.DeserializeMap(ProjectFolder.SerializeMap(map));
        }
        foreach (var (key, tileset) in folder.Tilesets)
        {
            copy.Tilesets[key] = new Tileset
            {
                Name = tileset.Name,
                Image = tileset.Image,
                Walls = [.. tileset.Walls],
                Above = [.. tileset.Above],
                Terrain = [.. tileset.Terrain],
            };
        }
        return copy;
    }

    /// <summary>Draws on the start map, undoes and redoes it, and restores the map.</summary>
    private bool SelfTestEditor()
    {
        if (MapEditor?.Map is not { } map)
        {
            return false;
        }
        var before = (byte[])map.Lower.Clone();
        MapEditor.Mode = EditMode.Lower;
        MapEditor.Tool = MapTool.Pencil;
        var value = (byte)(map.Lower[0] == 1 ? 2 : 1);
        MapEditor.SelectPalette(value - 1, 0, value - 1, 0);
        MapEditor.PointerMoved(0, 0, leftButton: false);
        MapEditor.PointerPressed(0, 0, rightButton: false);
        MapEditor.PointerReleased();
        var drawn = map.Lower[0] == value && _undo.CanUndo;
        UndoRedo(redo: false);
        var undone = map.Lower.SequenceEqual(before);
        UndoRedo(redo: true);
        var redone = map.Lower[0] == value;
        UndoRedo(redo: false);
        var drawingOk = drawn && undone && redone && map.Lower.SequenceEqual(before);

        // map management: duplicate, then undo
        var maps = MapEditor.Maps.Count;
        MapEditor.DuplicateMapCommand.Execute(null);
        var duplicated = MapEditor.Maps.Count == maps + 1 && MapEditor.SelectedMapName != _project.Start.Map;
        UndoRedo(redo: false);
        var restored = MapEditor.Maps.Count == maps && MapEditor.SelectedMapName == _project.Start.Map;
        return drawingOk && duplicated && restored && SelfTestEvents(map) && !_undo.IsDirty;
    }

    /// <summary>Creates an event, adds a command through the event dialog's model, undoes both.</summary>
    private bool SelfTestEvents(GameMap map)
    {
        var editor = MapEditor!;
        var count = map.Events.Count;
        editor.Mode = EditMode.Events;
        var cell = Enumerable.Range(0, map.Width * map.Height)
            .Select(i => (X: i % map.Width, Y: i / map.Width))
            .First(c => EventTools.At(map, c.X, c.Y) is null);
        if (editor.CreateEventAt(cell.X, cell.Y) is not { } created || editor.EventEditor(created, isNew: false) is not { } dialog)
        {
            return false;
        }
        dialog.Page!.InsertDirect(new ShowText { Text = "Smoke test" });
        dialog.Name = "Smoke test";
        editor.ApplyEventEditor(dialog, created);
        var edited = map.Events.Count == count + 1 &&
                     map.Events[^1] is { Name: "Smoke test", Pages: [{ Commands: [ShowText] }] } &&
                     editor.SelectedEvent == map.Events[^1];
        UndoRedo(redo: false);
        UndoRedo(redo: false);
        editor.Mode = EditMode.Lower;
        return edited && map.Events.Count == count && editor.SelectedEvent is null;
    }

    // --- Helpers ------------------------------------------------------------------------

    private void Load(ProjectFolder folder)
    {
        _folder = folder;
        _project = folder.Project;
        _settingsDirty = false;
        _undo.Clear();
        MapEditor = new MapEditorViewModel(folder, _undo, AppendLog, () => Dialogs);
        Audio = new AudioViewModel(folder, _undo, AppendLog, () => Dialogs,
            _rootDirectory is null ? null : Path.Combine(_rootDirectory, "engine", "spc", "driver.s"));
        Database = new DatabaseViewModel(folder, _undo, AppendLog) { RunBattleTest = BattleTestAsync };
        LoadMenuCommands();
        foreach (var property in new[]
                 {
                     nameof(Name), nameof(Title), nameof(MakerCode), nameof(GameCode), nameof(Destination),
                     nameof(Version), nameof(MapMode), nameof(FastRom), nameof(RomSize), nameof(SramSize),
                     nameof(Battery), nameof(HasProject), nameof(TitlePictures), nameof(TitlePicture),
                     nameof(TitleSongs), nameof(TitleMusic), nameof(SkipTitle), nameof(TitleCommandPosition), nameof(BattleBackground), nameof(BattleMusic), nameof(VictoryMusic),
                     nameof(PlayerSpeed), nameof(SaveFiles), nameof(HudGold), nameof(HudHp), nameof(HudMp),
                     nameof(HudMapName), nameof(HudFrame), nameof(HudHidden), nameof(HudCornerChoice),
                 })
        {
            OnPropertyChanged(property);
        }
        RefreshHud();
        RaiseCommandStates();
        Refresh();
    }

    private void Update(Action change, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        change();
        if (_folder is not null)
        {
            _settingsDirty = true;
        }
        OnPropertyChanged(propertyName);
        Refresh();
    }

    private void OnUndoChanged()
    {
        OnPropertyChanged(nameof(UndoText));
        OnPropertyChanged(nameof(RedoText));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(WindowTitle));
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
    }

    private void RaiseCommandStates()
    {
        foreach (var command in new[] { NewCommand, OpenCommand, SaveCommand, UndoCommand, RedoCommand, BuildCommand, RunCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Recomputes header preview and problems (hardware truth, live).</summary>
    private void Refresh()
    {
        var cart = _project.Cartridge;
        var header = RomHeader.FromProject(_project);
        HeaderPreview =
            $"$FFD5 map mode       ${header.MapModeByte:X2}\n" +
            $"$FFD6 cartridge type ${header.CartridgeType:X2}\n" +
            $"$FFD7 ROM size       ${header.RomSizeCode:X2}\n" +
            $"$FFD8 RAM size       ${header.RamSizeCode:X2}\n" +
            $"$FFD9 destination    ${header.DestinationCode:X2} ('{DestinationInfo.Letter(_project.Header.Destination)}', " +
            $"{(DestinationInfo.IsPal(_project.Header.Destination) ? "PAL 50 Hz" : "NTSC 60 Hz")})\n" +
            $"Header in ROM file at ${RomLayout.HeaderOffset(cart.MapMode):X6}";
        OnPropertyChanged(nameof(HeaderPreview));

        Problems.Clear();
        foreach (var problem in header.Validate())
        {
            Problems.Add(problem);
        }
        if (cart.MapMode != MapMode.LoRom)
        {
            Problems.Add($"{cart.MapMode} is planned but not implemented yet; Phase 1 builds LoROM only.");
        }
        if (cart.Battery && cart.SramSizeKb == 0)
        {
            Problems.Add("A battery requires SRAM.");
        }
        if (cart.MapMode == MapMode.Sa1 && cart.FastRom)
        {
            Problems.Add("SA-1 cartridges cannot use FastROM (S-CPU fixed at 2.68 MHz).");
        }
        var letter = DestinationInfo.Letter(_project.Header.Destination);
        if (_project.Header.GameCode.Length == 4 && _project.Header.GameCode[3] != letter)
        {
            Problems.Add($"Game code usually ends with '{letter}' for {_project.Header.Destination}.");
        }
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(WindowTitle));
    }

    private void AppendLog(string line)
    {
        _log.AppendLine(line);
        OnPropertyChanged(nameof(BuildLogText));
    }
}

/// <summary>A main menu command in the game settings: shown or not, moved up or down.</summary>
public sealed class MenuCommandEntry : ViewModelBase
{
    private readonly MainWindowViewModel _owner;
    private bool _shown;

    public MenuCommandEntry(MainMenuCommand command, bool shown, MainWindowViewModel owner)
    {
        Command = command;
        _shown = shown;
        _owner = owner;
        UpCommand = new RelayCommand(() => _owner.MoveMenuCommand(this, -1));
        DownCommand = new RelayCommand(() => _owner.MoveMenuCommand(this, 1));
    }

    public MainMenuCommand Command { get; }

    public string Label => Command switch
    {
        MainMenuCommand.Items => "Items",
        MainMenuCommand.Skills => "Skills",
        MainMenuCommand.Equipment => "Equipment",
        MainMenuCommand.Status => "Status",
        MainMenuCommand.Save => "Save",
        _ => "Quit (to the title)",
    };

    public bool Shown
    {
        get => _shown;
        set
        {
            if (SetField(ref _shown, value))
            {
                _owner.ApplyMenuCommands();
            }
        }
    }

    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }
}
