// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using RetroForge.Compiler.Graphics;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>Dialogs the event dialog opens on top of itself; implemented by its window.</summary>
public interface IEventEditorDialogs
{
    Task<CommandKind?> PickCommandAsync();

    Task<bool> EditCommandAsync(CommandEditorViewModel editor);

    Task<string?> PickPngAsync(string title);
}

/// <summary>
/// The event dialog: name, position and pages. It edits a copy of the
/// event; the map editor turns the result into one undo step.
/// </summary>
public sealed class EventEditorViewModel : ViewModelBase
{
    private readonly MapEvent _event;
    private readonly EventEditorContext _context;
    private int _selectedPage = -1;
    private EventPageViewModel? _page;

    public EventEditorViewModel(EventEditorContext context, MapEvent source, bool isNew)
    {
        _context = context;
        _event = ProjectJson.Clone(source);
        if (_event.Pages.Count == 0)
        {
            _event.Pages.Add(new EventPage());
        }
        context.CurrentEventId = _event.Id;
        DialogTitle = isNew
            ? Invariant($"New event {_event.Id:D4} – {context.MapKey} '{context.Map.Name}'")
            : Invariant($"Event {_event.Id:D4} – {context.MapKey} '{context.Map.Name}'");
        NewPageCommand = new RelayCommand(() => AddPage(new EventPage()), () => _event.Pages.Count < MapEvent.MaxPages);
        CopyPageCommand = new RelayCommand(() => EventClipboard.Page = ProjectJson.Clone(_event.Pages[_selectedPage]));
        PastePageCommand = new RelayCommand(
            () => AddPage(ProjectJson.Clone(EventClipboard.Page!)),
            () => EventClipboard.Page is not null && _event.Pages.Count < MapEvent.MaxPages);
        DeletePageCommand = new RelayCommand(DeletePage, () => _event.Pages.Count > 1);
        RebuildTabs();
        SelectedPageIndex = 0;
    }

    public IEventEditorDialogs? Dialogs { get; set; }
    public EventEditorContext Context => _context;
    public string DialogTitle { get; }

    public RelayCommand NewPageCommand { get; }
    public RelayCommand CopyPageCommand { get; }
    public RelayCommand PastePageCommand { get; }
    public RelayCommand DeletePageCommand { get; }

    /// <summary>The edited copy.</summary>
    public MapEvent Result => _event;

    public string Name
    {
        get => _event.Name;
        set
        {
            _event.Name = value;
            OnPropertyChanged();
            Validate();
        }
    }

    public decimal X
    {
        get => _event.X;
        set
        {
            _event.X = (int)value;
            OnPropertyChanged();
            Validate();
        }
    }

    public decimal Y
    {
        get => _event.Y;
        set
        {
            _event.Y = (int)value;
            OnPropertyChanged();
            Validate();
        }
    }

    public decimal MaxX => _context.Map.Width - 1;
    public decimal MaxY => _context.Map.Height - 1;

    public ObservableCollection<string> PageTabs { get; } = [];

    public int SelectedPageIndex
    {
        get => _selectedPage;
        set
        {
            if (value < 0 || value >= _event.Pages.Count || value == _selectedPage)
            {
                return;
            }
            _selectedPage = value;
            Page = new EventPageViewModel(this, _context, _event.Pages[value]);
            OnPropertyChanged();
        }
    }

    public EventPageViewModel? Page
    {
        get => _page;
        private set => SetField(ref _page, value);
    }

    public string PagesHint =>
        "The game uses the last page whose conditions hold. A page without conditions is always active.";

    public string? Problem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_event.Name))
            {
                return "The event needs a name.";
            }
            if (!_context.Map.Contains(_event.X, _event.Y))
            {
                return Invariant($"({_event.X}, {_event.Y}) is outside the map.");
            }
            var other = _context.Map.Events.FirstOrDefault(e => e.Id != _event.Id && e.X == _event.X && e.Y == _event.Y);
            if (other is not null)
            {
                return Invariant($"Event {other.Id:D4} '{other.Name}' is already on ({_event.X}, {_event.Y}).");
            }
            return null;
        }
    }

    public bool IsValid => Problem is null;

    private void AddPage(EventPage page)
    {
        if (_event.Pages.Count >= MapEvent.MaxPages)
        {
            return;
        }
        _event.Pages.Insert(_selectedPage + 1, page);
        RebuildTabs();
        var index = _selectedPage + 1;
        _selectedPage = -1;
        SelectedPageIndex = index;
    }

    private void DeletePage()
    {
        if (_event.Pages.Count <= 1)
        {
            return;
        }
        var index = _selectedPage;
        _event.Pages.RemoveAt(index);
        RebuildTabs();
        _selectedPage = -1;
        SelectedPageIndex = Math.Min(index, _event.Pages.Count - 1);
    }

    private void RebuildTabs()
    {
        PageTabs.Clear();
        for (var i = 0; i < _event.Pages.Count; i++)
        {
            PageTabs.Add(Invariant($"Page {i + 1}"));
        }
        foreach (var command in new[] { NewPageCommand, PastePageCommand, DeletePageCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private void Validate()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(IsValid));
    }
}

/// <summary>One line of the command list.</summary>
public sealed class CommandRowViewModel(CommandRow row)
{
    private static readonly IBrush BranchBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x8F, 0xB8, 0xFF));
    private static readonly IBrush CommentBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x7F, 0xC8, 0x7F));
    private static readonly IBrush InsertBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush TextBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));

    public CommandRow Row => row;
    public string Text => row.Text;
    public Thickness Indent => new(row.Depth * 22, 0, 0, 0);

    public IBrush Foreground => row.Kind switch
    {
        CommandRowKind.Branch or CommandRowKind.End => BranchBrush,
        CommandRowKind.Insert => InsertBrush,
        _ when row.Command is Comment => CommentBrush,
        _ => TextBrush,
    };
}

/// <summary>One page of the event: conditions, graphic, behaviour and commands.</summary>
public sealed class EventPageViewModel : ViewModelBase
{
    private readonly EventEditorViewModel _owner;
    private readonly EventEditorContext _context;
    private readonly EventPage _page;
    private int _switch1;
    private int _switch2;
    private int _variable;
    private string _self;
    private int _selectedRow = -1;
    private List<Choice<string?>> _charsets;

    public EventPageViewModel(EventEditorViewModel owner, EventEditorContext context, EventPage page)
    {
        _owner = owner;
        _context = context;
        _page = page;
        var conditions = page.Conditions;
        _switch1 = conditions.Switch ?? 1;
        _switch2 = conditions.Switch2 ?? 1;
        _variable = conditions.Variable ?? 1;
        _self = conditions.SelfSwitch ?? "A";
        Switches = context.Switches(Math.Max(_switch1, _switch2));
        Variables = context.Variables(_variable);
        _charsets = context.CharsetChoices(page.Charset);

        ImportCharsetCommand = new RelayCommand(ImportCharsetAsync);
        EditRouteCommand = new RelayCommand(EditRouteAsync, () => _page.Movement == EventMovement.Route);
        InsertCommand = new RelayCommand(InsertAsync);
        EditCommand = new RelayCommand(EditAsync, () => SelectedRow?.Row.Command is { } c && CommandList.HasParameters(c));
        DeleteCommand = new RelayCommand(Delete, () => SelectedRow?.Row.Command is not null);
        MoveUpCommand = new RelayCommand(() => Move(-1), () => SelectedRow?.Row is { Owner: not null, OwnerIndex: > 0 });
        MoveDownCommand = new RelayCommand(() => Move(1),
            () => SelectedRow?.Row is { Owner: { } list } row && row.OwnerIndex < list.Count - 1);
        CopyCommand = new RelayCommand(Copy, () => SelectedRow?.Row.Command is not null);
        PasteCommand = new RelayCommand(Paste, () => EventClipboard.Command is not null && SelectedRow is not null);
        RefreshRows(null);
    }

    public EventPage Page => _page;

    // --- Conditions --------------------------------------------------------------------------

    public IReadOnlyList<Choice<int>> Switches { get; }
    public IReadOnlyList<Choice<int>> Variables { get; }
    public IReadOnlyList<Choice<string>> SelfSwitches => CommandEditors.SelfSwitches;

    public bool HasSwitch
    {
        get => _page.Conditions.Switch is not null;
        set
        {
            _page.Conditions.Switch = value ? _switch1 : null;
            OnPropertyChanged();
        }
    }

    public Choice<int>? Switch
    {
        get => Switches.FirstOrDefault(c => c.Value == _switch1);
        set
        {
            if (value is not null)
            {
                _switch1 = value.Value;
                HasSwitch = true;
            }
        }
    }

    public bool HasSwitch2
    {
        get => _page.Conditions.Switch2 is not null;
        set
        {
            _page.Conditions.Switch2 = value ? _switch2 : null;
            OnPropertyChanged();
        }
    }

    public Choice<int>? Switch2
    {
        get => Switches.FirstOrDefault(c => c.Value == _switch2);
        set
        {
            if (value is not null)
            {
                _switch2 = value.Value;
                HasSwitch2 = true;
            }
        }
    }

    public bool HasVariable
    {
        get => _page.Conditions.Variable is not null;
        set
        {
            _page.Conditions.Variable = value ? _variable : null;
            OnPropertyChanged();
        }
    }

    public Choice<int>? Variable
    {
        get => Variables.FirstOrDefault(c => c.Value == _variable);
        set
        {
            if (value is not null)
            {
                _variable = value.Value;
                HasVariable = true;
            }
        }
    }

    public decimal VariableAtLeast
    {
        get => _page.Conditions.VariableAtLeast;
        set => _page.Conditions.VariableAtLeast = (int)value;
    }

    public bool HasSelfSwitch
    {
        get => _page.Conditions.SelfSwitch is not null;
        set
        {
            _page.Conditions.SelfSwitch = value ? _self : null;
            OnPropertyChanged();
        }
    }

    public Choice<string>? SelfSwitch
    {
        get => SelfSwitches.FirstOrDefault(c => c.Value == _self);
        set
        {
            if (value is not null)
            {
                _self = value.Value;
                HasSelfSwitch = true;
            }
        }
    }

    // --- Graphic -------------------------------------------------------------------------------

    public IReadOnlyList<Choice<string?>> Charsets => _charsets;
    public IReadOnlyList<Choice<Facing>> Facings => CommandEditors.Facings;
    public RelayCommand ImportCharsetCommand { get; }

    public Choice<string?>? Charset
    {
        get => _charsets.FirstOrDefault(c => c.Value == _page.Charset);
        set
        {
            if (value is not null && value.Value != _page.Charset)
            {
                _page.Charset = value.Value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Preview));
            }
        }
    }

    public Choice<Facing>? Facing
    {
        get => Facings.FirstOrDefault(c => c.Value == _page.Facing);
        set
        {
            if (value is not null && value.Value != _page.Facing)
            {
                _page.Facing = value.Value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Preview));
            }
        }
    }

    public WriteableBitmap? Preview => _context.Charsets.Standing(_page.Charset, _page.Facing);

    // --- Behaviour ------------------------------------------------------------------------------

    public static IReadOnlyList<Choice<EventTrigger>> Triggers { get; } =
    [
        new(EventTrigger.Action, "Action button (A in front of it)"),
        new(EventTrigger.Touch, "Player touch"),
        new(EventTrigger.Autorun, "Autorun (the player waits)"),
        new(EventTrigger.Parallel, "Parallel process"),
    ];

    public static IReadOnlyList<Choice<EventPriority>> Priorities { get; } =
    [
        new(EventPriority.Below, "Below the player (walk over it)"),
        new(EventPriority.Same, "Same as the player (blocks)"),
        new(EventPriority.Above, "Above the player (walk under it)"),
    ];

    public static IReadOnlyList<Choice<EventMovement>> Movements { get; } =
    [
        new(EventMovement.Fixed, "Fixed"),
        new(EventMovement.Random, "Random"),
        new(EventMovement.Route, "Route (repeated)"),
    ];

    public IReadOnlyList<Choice<EventTrigger>> TriggerChoices => Triggers;
    public IReadOnlyList<Choice<EventPriority>> PriorityChoices => Priorities;
    public IReadOnlyList<Choice<EventMovement>> MovementChoices => Movements;

    public Choice<EventTrigger>? Trigger
    {
        get => Triggers.FirstOrDefault(c => c.Value == _page.Trigger);
        set => _page.Trigger = value?.Value ?? _page.Trigger;
    }

    public Choice<EventPriority>? Priority
    {
        get => Priorities.FirstOrDefault(c => c.Value == _page.Priority);
        set => _page.Priority = value?.Value ?? _page.Priority;
    }

    public Choice<EventMovement>? Movement
    {
        get => Movements.FirstOrDefault(c => c.Value == _page.Movement);
        set
        {
            if (value is not null && value.Value != _page.Movement)
            {
                _page.Movement = value.Value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RouteText));
                OnPropertyChanged(nameof(IsRandom));
                EditRouteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public IReadOnlyList<Choice<MoveSpeed>> SpeedChoices => SettingChoices.Speeds;
    public IReadOnlyList<Choice<int>> FrequencyChoices => SettingChoices.Frequencies;

    /// <summary>Speed of the page's random movement and route.</summary>
    public Choice<MoveSpeed>? Speed
    {
        get => SettingChoices.Speeds.FirstOrDefault(c => c.Value == _page.Speed);
        set => _page.Speed = value?.Value ?? _page.Speed;
    }

    /// <summary>How often random movement takes a step.</summary>
    public Choice<int>? Frequency
    {
        get => SettingChoices.Frequencies.FirstOrDefault(c => c.Value == _page.Frequency);
        set => _page.Frequency = value?.Value ?? _page.Frequency;
    }

    /// <summary>The frequency applies to random movement only.</summary>
    public bool IsRandom => _page.Movement == EventMovement.Random;

    public RelayCommand EditRouteCommand { get; }

    public string RouteText => _page.Movement == EventMovement.Route
        ? "Route: " + CommandDescriber.Steps(_page.Route ?? [])
        : string.Empty;

    // --- Commands --------------------------------------------------------------------------------

    public ObservableCollection<CommandRowViewModel> Rows { get; } = [];

    public RelayCommand InsertCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand PasteCommand { get; }

    public int SelectedRowIndex
    {
        get => _selectedRow;
        set
        {
            if (SetField(ref _selectedRow, value))
            {
                foreach (var command in new[] { EditCommand, DeleteCommand, MoveUpCommand, MoveDownCommand, CopyCommand, PasteCommand })
                {
                    command.RaiseCanExecuteChanged();
                }
            }
        }
    }

    public CommandRowViewModel? SelectedRow =>
        _selectedRow >= 0 && _selectedRow < Rows.Count ? Rows[_selectedRow] : null;

    /// <summary>Double-click or Enter: edit the command, or insert one on an empty line.</summary>
    public Task ActivateAsync() =>
        SelectedRow?.Row.Command is { } command && CommandList.HasParameters(command) ? EditAsync() : InsertAsync();

    /// <summary>Adds a command at the selected line without a dialog (tests and the smoke test).</summary>
    public void InsertDirect(EventCommand command)
    {
        var at = SelectedRow?.Row ?? Rows[^1].Row;
        CommandList.Insert(at, [command]);
        RefreshRows(at);
    }

    private async Task InsertAsync()
    {
        if (_owner.Dialogs is not { } dialogs || await dialogs.PickCommandAsync() is not { } kind)
        {
            return;
        }
        var command = CommandCatalog.Create(kind, _context);
        if (CommandEditors.For(command, _context) is { } editor)
        {
            if (!await dialogs.EditCommandAsync(editor))
            {
                return;
            }
            command = editor.Build();
        }
        InsertDirect(command);
    }

    private async Task EditAsync()
    {
        if (_owner.Dialogs is not { } dialogs || SelectedRow?.Row is not { Command: { } command } row ||
            CommandEditors.For(command, _context) is not { } editor || !await dialogs.EditCommandAsync(editor))
        {
            return;
        }
        var updated = editor.Build();
        CommandList.Replace(row, updated);
        RefreshRows(row with { Command = updated });
    }

    private void Delete()
    {
        if (SelectedRow?.Row is { Owner: { } list } row && CommandList.Delete(row))
        {
            // select what follows the deleted command (or the empty line of its list)
            var next = row.OwnerIndex < list.Count ? list[row.OwnerIndex] : null;
            RefreshRows(new CommandRow(0, string.Empty, next is null ? CommandRowKind.Insert : CommandRowKind.Command,
                next, list, row.OwnerIndex, list, row.OwnerIndex));
        }
    }

    private void Move(int delta)
    {
        if (SelectedRow?.Row is { } row && CommandList.Move(row, delta))
        {
            RefreshRows(row with { Kind = CommandRowKind.Command });
        }
    }

    private void Copy()
    {
        if (SelectedRow?.Row.Command is { } command)
        {
            EventClipboard.Command = ProjectJson.Clone(command);
            PasteCommand.RaiseCanExecuteChanged();
        }
    }

    private void Paste()
    {
        if (EventClipboard.Command is { } command)
        {
            InsertDirect(ProjectJson.Clone(command));
        }
    }

    private async Task ImportCharsetAsync()
    {
        if (_owner.Dialogs is not { } dialogs ||
            await dialogs.PickPngAsync("Import charset (PNG, 48×128: 3 frames × 4 directions of 16×32)") is not { } path)
        {
            return;
        }
        try
        {
            var image = Png.Load(path);
            var errors = new List<string>();
            if (CharsetConverter.Convert(image, errors) is null)
            {
                _context.Log($"Charset {Path.GetFileName(path)} was not imported: {string.Join(" ", errors)}");
                return;
            }
            var relative = _context.Folder.ImportImage(path);
            _context.Charsets.Forget(relative);
            _charsets = _context.CharsetChoices(relative);
            OnPropertyChanged(nameof(Charsets));
            _page.Charset = null;
            Charset = _charsets.First(c => c.Value == relative);
            _context.Log($"Imported charset {relative}.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _context.Log($"error: charset {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    private async Task EditRouteAsync()
    {
        if (_owner.Dialogs is not { } dialogs)
        {
            return;
        }
        var editor = new MoveRouteEditorViewModel(_context, _page.Route ?? [], null);
        if (await dialogs.EditCommandAsync(editor))
        {
            _page.Route = editor.StepList;
            OnPropertyChanged(nameof(RouteText));
        }
    }

    /// <summary>
    /// Rebuilds the rows and selects the row that matches <paramref name="keep"/> (same kind,
    /// command and list), so repeated inserts keep their order.
    /// </summary>
    private void RefreshRows(CommandRow? keep)
    {
        var rows = CommandList.Rows(_page.Commands, _context.Describer);
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(new CommandRowViewModel(row));
        }
        var index = keep is null ? -1 : rows.FindIndex(r =>
            r.Kind == keep.Kind && ReferenceEquals(r.Command, keep.Command) &&
            (keep.Command is not null || ReferenceEquals(r.InsertList, keep.InsertList)));
        if (index < 0 && keep?.Command is not null)
        {
            index = rows.FindIndex(r => ReferenceEquals(r.Command, keep.Command));
        }
        _selectedRow = -2;                              // force the change notification
        SelectedRowIndex = index >= 0 ? index : Math.Max(0, rows.Count - 1);
    }
}
