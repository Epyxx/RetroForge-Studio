// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using RetroForge.App.Rendering;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>
/// The battle events dialog of a troop: its pages with their conditions and commands. It edits
/// copies; the database page turns the result into one undo step.
/// </summary>
public sealed class TroopEventsViewModel : ViewModelBase
{
    private readonly List<TroopPage> _pages;
    private readonly EventEditorContext _context;
    private int _selected = -1;
    private TroopPageViewModel? _page;
    private bool _relabeling;

    public TroopEventsViewModel(ProjectFolder folder, int troopId, Troop troop, CharsetCache charsets, Action<string> log)
    {
        _pages = [.. (troop.Pages ?? []).Select(ProjectJson.Clone)];
        _context = new EventEditorContext(folder, string.Empty, new GameMap(string.Empty, string.Empty, 16, 14), charsets, log) { Troop = troop };
        DialogTitle = Invariant($"Battle events – troop {troopId:D3} '{troop.Name}'");
        NewPageCommand = new RelayCommand(() => AddPage(new TroopPage()), () => _pages.Count < TroopPage.MaxPages);
        CopyPageCommand = new RelayCommand(() => AddPage(ProjectJson.Clone(_pages[_selected])), () => _page is not null && _pages.Count < TroopPage.MaxPages);
        DeletePageCommand = new RelayCommand(DeletePage, () => _page is not null);
        RebuildLabels();
        SelectedPageIndex = _pages.Count > 0 ? 0 : -1;
    }

    public string DialogTitle { get; }

    public IEventEditorDialogs? Dialogs { get; set; }

    public EventEditorContext Context => _context;

    public ObservableCollection<string> PageLabels { get; } = [];

    public RelayCommand NewPageCommand { get; }
    public RelayCommand CopyPageCommand { get; }
    public RelayCommand DeletePageCommand { get; }

    public bool HasPage => _page is not null;

    public string Hint =>
        "At the start of every turn, before the party chooses, each page whose conditions all hold runs its commands " +
        "(a page without conditions: every turn), in page order. After a page the battle may be over.";

    public int SelectedPageIndex
    {
        get => _selected;
        set
        {
            if ((value == _selected && _page is not null) || (_relabeling && value < 0))
            {
                return;                                 // (the list clears its selection while a label changes)
            }
            _selected = value >= 0 && value < _pages.Count ? value : -1;
            _page = _selected >= 0 ? new TroopPageViewModel(this, _context, _pages[_selected], RebuildLabelsKeep) : null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Page));
            OnPropertyChanged(nameof(HasPage));
            CopyPageCommand.RaiseCanExecuteChanged();
            DeletePageCommand.RaiseCanExecuteChanged();
        }
    }

    public TroopPageViewModel? Page => _page;

    /// <summary>The pages the dialog ends with (null for none).</summary>
    public List<TroopPage>? Result() => _pages.Count == 0 ? null : _pages;

    /// <summary>Adds a page after the selected one (tests and the buttons).</summary>
    public void AddPage(TroopPage page)
    {
        var at = _selected + 1;
        _pages.Insert(at, page);
        RebuildLabels();
        _selected = -1;
        SelectedPageIndex = at;
        NewPageCommand.RaiseCanExecuteChanged();
    }

    private void DeletePage()
    {
        if (_selected < 0)
        {
            return;
        }
        var at = _selected;
        _pages.RemoveAt(at);
        RebuildLabels();
        _selected = -1;
        SelectedPageIndex = Math.Min(at, _pages.Count - 1);
        NewPageCommand.RaiseCanExecuteChanged();
    }

    private void RebuildLabels()
    {
        PageLabels.Clear();
        for (var i = 0; i < _pages.Count; i++)
        {
            PageLabels.Add(Invariant($"Page {i + 1}: {TroopPageViewModel.Conditions(_context, _pages[i])}"));
        }
    }

    /// <summary>Updates the labels after a condition changed and keeps the selection.</summary>
    private void RebuildLabelsKeep()
    {
        _relabeling = true;
        for (var i = 0; i < _pages.Count; i++)
        {
            var label = Invariant($"Page {i + 1}: {TroopPageViewModel.Conditions(_context, _pages[i])}");
            if (PageLabels[i] != label)
            {
                PageLabels[i] = label;
            }
        }
        _relabeling = false;
        OnPropertyChanged(nameof(SelectedPageIndex));
    }
}

/// <summary>A battle event page: its conditions (turn, an enemy's HP, a switch) and its commands.</summary>
public sealed class TroopPageViewModel : ViewModelBase
{
    private readonly TroopPage _page;
    private readonly Action _changed;
    private int _turnA;
    private int _slot;
    private int _percent;
    private int _switch;

    public TroopPageViewModel(TroopEventsViewModel owner, EventEditorContext context, TroopPage page, Action changed)
    {
        (_page, _changed) = (page, changed);
        _turnA = page.TurnA > 0 ? page.TurnA : 1;
        _slot = page.EnemySlot > 0 ? page.EnemySlot : 1;
        _percent = page.EnemySlot > 0 ? page.EnemyHpPercent : 50;
        _switch = page.Switch > 0 ? page.Switch : 1;
        Switches = context.Switches(_switch);
        Enemies = [.. context.Battlers(new BattlerRef(BattlerSide.Enemies, _slot))
            .Where(c => c.Value is { Side: BattlerSide.Enemies, Slot: > 0 })
            .Select(c => new Choice<int>(c.Value.Slot, c.Label))];
        List = new CommandListEditor(context, page.Commands, () => owner.Dialogs);
    }

    public CommandListEditor List { get; }

    /// <summary>"turn 2 + 3n, Slime A HP ≤ 50 %, switch [0001]" or "every turn".</summary>
    public static string Conditions(EventEditorContext context, TroopPage page)
    {
        var parts = new List<string>();
        if (page.TurnA > 0)
        {
            parts.Add(page.TurnB > 0 ? Invariant($"turn {page.TurnA} + {page.TurnB}n") : Invariant($"turn {page.TurnA}"));
        }
        if (page.EnemySlot > 0)
        {
            parts.Add(Invariant($"enemy {page.EnemySlot} HP ≤ {page.EnemyHpPercent} %"));
        }
        if (page.Switch > 0)
        {
            parts.Add($"switch [{context.Describer.Switch(page.Switch)}] ON");
        }
        return parts.Count == 0 ? "every turn" : string.Join(", ", parts);
    }

    public bool HasTurn
    {
        get => _page.TurnA > 0;
        set
        {
            _page.TurnA = value ? _turnA : 0;
            if (!value)
            {
                _page.TurnB = 0;
            }
            Changed();
        }
    }

    /// <summary>Changing a value turns its condition on (writing back the same value does not).</summary>
    public decimal TurnA
    {
        get => _turnA;
        set
        {
            var turn = Math.Clamp((int)value, 1, TroopPage.MaxTurn);
            if (turn != _turnA)
            {
                _turnA = turn;
                HasTurn = true;
            }
        }
    }

    public decimal TurnB
    {
        get => _page.TurnB;
        set
        {
            var every = Math.Clamp((int)value, 0, TroopPage.MaxTurn);
            if (every != _page.TurnB)
            {
                _page.TurnB = every;
                HasTurn = true;
            }
        }
    }

    public static int MaxTurn => TroopPage.MaxTurn;

    public IReadOnlyList<Choice<int>> Enemies { get; }

    public bool HasEnemyHp
    {
        get => _page.EnemySlot > 0;
        set
        {
            (_page.EnemySlot, _page.EnemyHpPercent) = value ? (_slot, _percent) : (0, 0);
            Changed();
        }
    }

    public Choice<int>? Enemy
    {
        get => Enemies.FirstOrDefault(c => c.Value == _slot);
        set
        {
            if (value is not null && value.Value != _slot)
            {
                _slot = value.Value;
                HasEnemyHp = true;
            }
        }
    }

    public decimal Percent
    {
        get => _percent;
        set
        {
            var percent = Math.Clamp((int)value, 0, 100);
            if (percent != _percent)
            {
                _percent = percent;
                HasEnemyHp = true;
            }
        }
    }

    public IReadOnlyList<Choice<int>> Switches { get; }

    public bool HasSwitch
    {
        get => _page.Switch > 0;
        set
        {
            _page.Switch = value ? _switch : 0;
            Changed();
        }
    }

    public Choice<int>? Switch
    {
        get => Switches.FirstOrDefault(c => c.Value == _switch);
        set
        {
            if (value is not null && value.Value != _switch)
            {
                _switch = value.Value;
                HasSwitch = true;
            }
        }
    }

    private void Changed()
    {
        foreach (var name in new[] { nameof(HasTurn), nameof(TurnA), nameof(TurnB), nameof(HasEnemyHp), nameof(Enemy), nameof(Percent), nameof(HasSwitch), nameof(Switch) })
        {
            OnPropertyChanged(name);
        }
        _changed();
    }
}
