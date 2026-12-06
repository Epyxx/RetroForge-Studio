// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using RetroForge.App.Rendering;
using RetroForge.Compiler.Graphics;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>
/// The "Database" tab: actors (levels, EXP and parameter curves, initial equipment, skills),
/// skills, items, states, enemies, troops, the party and gold of a new game, and the terms. Every change is one undo
/// step; typing into the same field merges into one step.
/// </summary>
public sealed partial class DatabaseViewModel : ViewModelBase, IDisposable
{
    public const double ChartWidth = 160;
    public const double ChartHeight = 40;

    private readonly ProjectFolder _folder;
    private readonly UndoStack _undo;
    private readonly CharsetCache _charsets;
    private readonly Action<string> _log;
    private DatabaseEdit? _lastEdit;
    private bool _loading;
    private int _page;
    private int _actor = -1;
    private int _item = -1;
    private string _problems = string.Empty;
    private List<Choice<string?>> _charsetChoices = [];

    public DatabaseViewModel(ProjectFolder folder, UndoStack undo, Action<string> log)
    {
        _folder = folder;
        _undo = undo;
        _log = log;
        _charsets = new CharsetCache(folder, log);
        TermRows = [.. RetroForge.Core.Project.Terms.Catalog.Select(t => new TermRow(this, t, () => Db.Terms))];
        AddActorCommand = new RelayCommand(() => Structural("new actor", () => _actor = DatabaseEditing.AddActor(_folder) - 1),
            () => Db.Actors.Count < DatabaseData.MaxActors);
        CopyActorCommand = new RelayCommand(() => Structural("copy actor", () => _actor = DatabaseEditing.CopyActor(_folder, _actor + 1) - 1),
            () => CurrentActor is not null && Db.Actors.Count < DatabaseData.MaxActors);
        RemoveActorCommand = new RelayCommand(() => Structural("remove actor", () => DatabaseEditing.RemoveActor(_folder, _actor + 1)),
            () => CurrentActor is not null);
        ActorUpCommand = new RelayCommand(() => Structural("move actor", () => MoveActor(-1)),
            () => _actor > 0 && CurrentActor is not null);
        ActorDownCommand = new RelayCommand(() => Structural("move actor", () => MoveActor(1)),
            () => _actor >= 0 && _actor < Db.Actors.Count - 1);
        AddItemCommand = new RelayCommand(() => Structural("new item", () => _item = DatabaseEditing.AddItem(_folder) - 1),
            () => Db.Items.Count < DatabaseData.MaxItems);
        CopyItemCommand = new RelayCommand(() => Structural("copy item", () => _item = DatabaseEditing.CopyItem(_folder, _item + 1) - 1),
            () => CurrentItem is not null && Db.Items.Count < DatabaseData.MaxItems);
        RemoveItemCommand = new RelayCommand(() => Structural("remove item", () => DatabaseEditing.RemoveItem(_folder, _item + 1)),
            () => CurrentItem is not null);
        ItemUpCommand = new RelayCommand(() => Structural("move item", () => MoveItem(-1)),
            () => _item > 0 && CurrentItem is not null);
        ItemDownCommand = new RelayCommand(() => Structural("move item", () => MoveItem(1)),
            () => _item >= 0 && _item < Db.Items.Count - 1);
        InitBattlePages();
        Refresh();
    }

    private void MoveActor(int step)
    {
        DatabaseEditing.MoveActor(_folder, _actor + 1, _actor + 1 + step);
        _actor += step;
    }

    private void MoveItem(int step)
    {
        DatabaseEditing.MoveItem(_folder, _item + 1, _item + 1 + step);
        _item += step;
    }

    private DatabaseData Db => _folder.Database;

    /// <summary>The sub-tab: 0 actors, 1 skills, 2 items, 3 states, 4 enemies, 5 troops, 6 new game, 7 terms.</summary>
    public int SelectedPage
    {
        get => _page;
        set => SetField(ref _page, value);
    }

    public RelayCommand AddActorCommand { get; }
    public RelayCommand CopyActorCommand { get; }
    public RelayCommand RemoveActorCommand { get; }
    public RelayCommand ActorUpCommand { get; }
    public RelayCommand ActorDownCommand { get; }
    public RelayCommand AddItemCommand { get; }
    public RelayCommand CopyItemCommand { get; }
    public RelayCommand RemoveItemCommand { get; }
    public RelayCommand ItemUpCommand { get; }
    public RelayCommand ItemDownCommand { get; }

    // --- actors ------------------------------------------------------------------------------

    public ObservableCollection<string> Actors { get; } = [];

    /// <summary>Position in the actor list (id − 1); a list that clears its selection while it is refilled is ignored.</summary>
    public int SelectedActor
    {
        get => _actor;
        set
        {
            if (!_loading && value >= 0 && value < Db.Actors.Count && value != _actor)
            {
                _actor = value;
                _lastEdit = null;
                ShowActor();
            }
        }
    }

    internal Actor? CurrentActor => Db.Actor(_actor + 1);

    public bool HasActor => CurrentActor is not null;

    private void EditActor(string what, Action<Actor> change)
    {
        if (CurrentActor is { } actor)
        {
            Change(Invariant($"{what} of actor {_actor + 1}"), () => change(actor));
        }
    }

    public string ActorName
    {
        get => CurrentActor?.Name ?? string.Empty;
        set
        {
            EditActor("name", a => a.Name = value);
            UpdateLabels();
        }
    }

    public IReadOnlyList<Choice<string?>> CharsetChoices => _charsetChoices;

    public Choice<string?>? ActorCharset
    {
        get => _charsetChoices.FirstOrDefault(c => c.Value == CurrentActor?.Charset);
        set
        {
            if (value is not null)
            {
                EditActor("charset", a => a.Charset = value.Value);
                OnPropertyChanged(nameof(ActorSprite));
            }
        }
    }

    public WriteableBitmap? ActorSprite => _charsets.Standing(CurrentActor?.Charset, Facing.Down);

    public decimal InitialLevel
    {
        get => CurrentActor?.InitialLevel ?? 1;
        set
        {
            EditActor("initial level", a => a.InitialLevel = (int)value);
            UpdateCurves();
        }
    }

    public decimal MaxLevel
    {
        get => CurrentActor?.MaxLevel ?? 50;
        set
        {
            EditActor("maximum level", a => a.MaxLevel = (int)value);
            UpdateCurves();
        }
    }

    public decimal ExpBase
    {
        get => CurrentActor?.Exp.Base ?? 30;
        set
        {
            EditActor("EXP base", a => a.Exp.Base = (int)value);
            UpdateCurves();
        }
    }

    public decimal ExpIncrease
    {
        get => CurrentActor?.Exp.Increase ?? 20;
        set
        {
            EditActor("EXP increase", a => a.Exp.Increase = (int)value);
            UpdateCurves();
        }
    }

    public string ExpInfo
    {
        get
        {
            if (CurrentActor is not { } a)
            {
                return string.Empty;
            }
            var max = Math.Clamp(a.MaxLevel, 1, Actor.LevelLimit);
            return Invariant($"Total EXP: level 2 {a.Exp.TotalFor(2):N0} · level 10 {a.Exp.TotalFor(10):N0} · level {max} {a.Exp.TotalFor(max):N0}");
        }
    }

    public IReadOnlyList<ParameterRow> Parameters { get; private set; } = [];

    public IReadOnlyList<EquipmentRow> Equipment { get; private set; } = [];

    public IReadOnlyList<LevelRow> LevelTable { get; private set; } = [];

    public string LevelTableHeader =>
        $"Level   {"EXP",9}  {Db.Terms.MaxHp,7} {Db.Terms.MaxMp,7} {Db.Terms.Attack,7} {Db.Terms.Defense,7} {Db.Terms.Mind,7} {Db.Terms.Agility,7}";

    internal void EditCurve(Parameter parameter, string what, Action<ParameterCurve> change)
    {
        EditActor($"{Db.Terms[parameter]} {what}", a => change(a.Parameters[parameter]));
        UpdateCurves();
    }

    internal IList<Point> ChartPoints(Parameter parameter)
    {
        if (CurrentActor is not { } actor)
        {
            return [];
        }
        var max = Math.Clamp(actor.MaxLevel, 1, Actor.LevelLimit);
        var limit = ActorParameters.Limit(parameter);
        var top = Math.Max(1, Math.Min(limit, Math.Max(actor.Parameters[parameter].Start, actor.Parameters[parameter].End)));
        return [.. Enumerable.Range(1, max).Select(level =>
        {
            var x = max == 1 ? 0 : (level - 1) * ChartWidth / (max - 1);
            var y = ChartHeight * (1 - Math.Clamp(actor.ParameterAt(parameter, level) / (double)top, 0, 1));
            return new Point(x, y);
        })];
    }

    internal void EditEquipment(EquipSlot slot, int itemId) =>
        EditActor($"initial {Db.Terms[slot].ToLowerInvariant()}", a => a.Equipment[slot] = itemId);

    /// <summary>"(none)" and the items of a slot that the current actor can equip.</summary>
    internal List<Choice<int>> EquipmentChoices(EquipSlot slot)
    {
        var id = _actor + 1;
        var current = CurrentActor?.Equipment[slot] ?? 0;
        return
        [
            new Choice<int>(0, "(none)"),
            .. Db.Items.Select((item, n) => (item, id: n + 1))
                .Where(e => e.item.Slot == slot && (e.item.EquippableBy?.Contains(id) == true || e.id == current))
                .Select(e => new Choice<int>(e.id, Invariant($"{e.id:D3}: {e.item.Name}"))),
        ];
    }

    private void ShowActor()
    {
        Parameters = CurrentActor is null ? [] : [.. Enum.GetValues<Parameter>().Select(p => new ParameterRow(this, p, Db.Terms[p]))];
        Equipment = CurrentActor is null ? [] : [.. Enum.GetValues<EquipSlot>().Select(s => new EquipmentRow(this, s, Db.Terms[s]))];
        foreach (var name in new[]
        {
            nameof(SelectedActor), nameof(HasActor), nameof(ActorName), nameof(ActorCharset), nameof(ActorSprite),
            nameof(InitialLevel), nameof(MaxLevel), nameof(ExpBase), nameof(ExpIncrease), nameof(Parameters), nameof(Equipment),
            nameof(LevelTableHeader),
        })
        {
            OnPropertyChanged(name);
        }
        UpdateCurves();
        ShowActorSkills();
        RaiseCommands();
    }

    private void UpdateCurves()
    {
        foreach (var row in Parameters)
        {
            row.Update();
        }
        if (CurrentActor is { } actor)
        {
            var max = Math.Clamp(actor.MaxLevel, 1, Actor.LevelLimit);
            LevelTable = [.. Enumerable.Range(1, max).Select(level => new LevelRow(level == actor.InitialLevel,
                Invariant($"{level,5}   {actor.Exp.TotalFor(level),9:N0}  ") +
                string.Concat(Enum.GetValues<Parameter>().Select(p => Invariant($"{actor.ParameterAt(p, level),7} ")))))];
        }
        else
        {
            LevelTable = [];
        }
        OnPropertyChanged(nameof(LevelTable));
        OnPropertyChanged(nameof(ExpInfo));
    }

    // --- items -------------------------------------------------------------------------------

    public ObservableCollection<string> Items { get; } = [];

    public int SelectedItem
    {
        get => _item;
        set
        {
            if (!_loading && value >= 0 && value < Db.Items.Count && value != _item)
            {
                _item = value;
                _lastEdit = null;
                ShowItem();
            }
        }
    }

    internal Item? CurrentItem => Db.Item(_item + 1);

    public bool HasItem => CurrentItem is not null;

    private void EditItem(string what, Action<Item> change)
    {
        if (CurrentItem is { } item)
        {
            Change(Invariant($"{what} of item {_item + 1}"), () => change(item));
        }
    }

    public string ItemName
    {
        get => CurrentItem?.Name ?? string.Empty;
        set
        {
            EditItem("name", i => i.Name = value);
            UpdateLabels();
        }
    }

    public string Description
    {
        get => CurrentItem?.Description ?? string.Empty;
        set
        {
            EditItem("description", i => i.Description = value);
            OnPropertyChanged(nameof(DescriptionInfo));
        }
    }

    public string DescriptionInfo => Invariant($"{Description.Length}/{DatabaseValidator.MaxDescriptionLength} characters");

    public IReadOnlyList<Choice<ItemKind>> Kinds { get; } =
    [
        new(ItemKind.Common, "Common (no effect)"), new(ItemKind.Medicine, "Medicine (restores HP/MP)"),
        new(ItemKind.Key, "Key item (cannot be sold)"), new(ItemKind.Switch, "Switch item (turns a switch on)"),
        new(ItemKind.Weapon, "Weapon"), new(ItemKind.Shield, "Shield"), new(ItemKind.Helmet, "Helmet"),
        new(ItemKind.Armor, "Armor"), new(ItemKind.Accessory, "Accessory"),
    ];

    public Choice<ItemKind>? KindChoice
    {
        get => Kinds.FirstOrDefault(k => k.Value == CurrentItem?.Kind);
        set
        {
            if (value is not null && CurrentItem is { } item && item.Kind != value.Value)
            {
                Change(Invariant($"kind of item {_item + 1}"), () => DatabaseEditing.SetKind(_folder, _item + 1, value.Value));
                ShowItem();
            }
        }
    }

    public bool IsMedicine => CurrentItem?.Kind == ItemKind.Medicine;
    public bool IsSwitchItem => CurrentItem?.Kind == ItemKind.Switch;
    public bool IsUsable => IsMedicine || IsSwitchItem;
    public bool IsEquipment => CurrentItem?.IsEquipment == true;
    public bool HasPrice => CurrentItem is { Kind: not ItemKind.Key };

    public decimal Price
    {
        get => CurrentItem?.Price ?? 0;
        set
        {
            EditItem("price", i => i.Price = (int)value);
            OnPropertyChanged(nameof(PriceInfo));
        }
    }

    public string PriceInfo => CurrentItem is { } item
        ? item.SellPrice > 0 ? Invariant($"sells for {item.SellPrice:N0} {Db.Terms.Currency}") : "cannot be sold"
        : string.Empty;

    public decimal Hp { get => CurrentItem?.Hp ?? 0; set => EditItem("HP", i => i.Hp = (int)value); }
    public decimal HpPercent { get => CurrentItem?.HpPercent ?? 0; set => EditItem("HP percent", i => i.HpPercent = (int)value); }
    public decimal Mp { get => CurrentItem?.Mp ?? 0; set => EditItem("MP", i => i.Mp = (int)value); }
    public decimal MpPercent { get => CurrentItem?.MpPercent ?? 0; set => EditItem("MP percent", i => i.MpPercent = (int)value); }

    public IReadOnlyList<Choice<ItemTarget>> Targets { get; } = [new(ItemTarget.One, "One member"), new(ItemTarget.All, "The whole party")];

    public Choice<ItemTarget>? TargetChoice
    {
        get => Targets.FirstOrDefault(t => t.Value == (CurrentItem?.Target ?? ItemTarget.One));
        set
        {
            if (value is not null)
            {
                EditItem("target", i => i.Target = value.Value);
            }
        }
    }

    public bool Reusable { get => CurrentItem?.Reusable ?? false; set => EditItem("reusable", i => i.Reusable = value); }

    public IReadOnlyList<Choice<int>> Switches { get; private set; } = [];

    public Choice<int>? SwitchChoice
    {
        get => Switches.FirstOrDefault(s => s.Value == (CurrentItem?.Switch ?? 0));
        set
        {
            if (value is not null)
            {
                EditItem("switch", i => i.Switch = value.Value);
            }
        }
    }

    public decimal Attack { get => CurrentItem?.Attack ?? 0; set => EditItem("attack bonus", i => i.Attack = (int)value); }
    public decimal Defense { get => CurrentItem?.Defense ?? 0; set => EditItem("defense bonus", i => i.Defense = (int)value); }
    public decimal Mind { get => CurrentItem?.Mind ?? 0; set => EditItem("mind bonus", i => i.Mind = (int)value); }
    public decimal Agility { get => CurrentItem?.Agility ?? 0; set => EditItem("agility bonus", i => i.Agility = (int)value); }

    public string AttackLabel => Db.Terms.Attack;
    public string DefenseLabel => Db.Terms.Defense;
    public string MindLabel => Db.Terms.Mind;
    public string AgilityLabel => Db.Terms.Agility;

    public IReadOnlyList<EquippableRow> Equippable { get; private set; } = [];

    internal bool CanEquip(int actorId) => CurrentItem?.EquippableBy?.Contains(actorId) == true;

    internal void SetEquippable(int actorId, bool allowed)
    {
        if (CurrentItem is not null && CanEquip(actorId) != allowed)
        {
            Change(Invariant($"\"equippable by\" of item {_item + 1}"), () => DatabaseEditing.SetEquippable(_folder, _item + 1, actorId, allowed));
        }
    }

    private void ShowItem()
    {
        Switches = [new Choice<int>(0, "(choose a switch)"),
            .. Enumerable.Range(1, NameLists.ShownCount(_folder.System.Switches, SystemData.MaxSwitches, CurrentItem?.Switch ?? 0))
                .Select(id => new Choice<int>(id, NameLists.Label(_folder.System.Switches, id)))];
        Equippable = CurrentItem is { IsEquipment: true }
            ? [.. Db.Actors.Select((a, n) => new EquippableRow(this, n + 1, Invariant($"{n + 1:D3}: {a.Name}")))]
            : [];
        foreach (var name in new[]
        {
            nameof(SelectedItem), nameof(HasItem), nameof(ItemName), nameof(Description), nameof(DescriptionInfo), nameof(KindChoice),
            nameof(IsMedicine), nameof(IsSwitchItem), nameof(IsUsable), nameof(IsEquipment), nameof(HasPrice), nameof(Price), nameof(PriceInfo),
            nameof(ItemAnimationChoice), nameof(HasItemAnimation),
            nameof(Hp), nameof(HpPercent), nameof(Mp), nameof(MpPercent), nameof(TargetChoice), nameof(Reusable), nameof(Switches),
            nameof(SwitchChoice), nameof(Attack), nameof(Defense), nameof(Mind), nameof(Agility), nameof(AttackLabel),
            nameof(DefenseLabel), nameof(MindLabel), nameof(AgilityLabel), nameof(Equippable),
        })
        {
            OnPropertyChanged(name);
        }
        RaiseCommands();
    }

    // --- new game ----------------------------------------------------------------------------

    public IReadOnlyList<StartMemberRow> StartParty { get; private set; } = [];

    internal IReadOnlyList<Choice<int>> ActorChoices { get; private set; } = [];

    internal int StartMember(int slot) => slot < Db.StartParty.Count ? Db.StartParty[slot] : 0;

    /// <summary>Sets one of the four start party places; the party list keeps no gaps.</summary>
    internal void SetStartMember(int slot, int actorId)
    {
        if (StartMember(slot) == actorId)
        {
            return;
        }
        Change(Invariant($"start party member {slot + 1}"), () =>
        {
            var members = Enumerable.Range(0, DatabaseData.MaxPartySize).Select(StartMember).ToArray();
            members[slot] = actorId;
            Db.StartParty = [.. members.Where(m => m != 0)];
        });
        foreach (var row in StartParty)
        {
            row.Update();
        }
    }

    public decimal StartGold
    {
        get => Db.StartGold;
        set => Change("start gold", () => Db.StartGold = (int)value);
    }

    public string CurrencyInfo => Db.Terms.Currency;

    // --- terms -------------------------------------------------------------------------------

    public IReadOnlyList<TermRow> TermRows { get; }

    internal void SetTerm(TermInfo term, string value)
    {
        Change($"term \"{term.Label}\"", () => term.Set(Db.Terms, value));
        OnPropertyChanged(nameof(CurrencyInfo));
        OnPropertyChanged(nameof(PriceInfo));
    }

    // --- problems ----------------------------------------------------------------------------

    public string Problems
    {
        get => _problems;
        private set
        {
            if (SetField(ref _problems, value))
            {
                OnPropertyChanged(nameof(HasProblems));
            }
        }
    }

    public bool HasProblems => Problems.Length > 0;

    private void Validate() =>
        Problems = string.Join("\n", DatabaseValidator.Validate(_folder).Select(p => (p.IsWarning ? "warning: " : string.Empty) + p.Message));

    // --- refresh -----------------------------------------------------------------------------

    /// <summary>Reloads lists and forms from the project (after undo/redo or loading).</summary>
    public void Refresh()
    {
        _loading = true;
        _actor = Math.Min(Math.Max(_actor, Db.Actors.Count > 0 ? 0 : -1), Db.Actors.Count - 1);
        _item = Math.Min(Math.Max(_item, Db.Items.Count > 0 ? 0 : -1), Db.Items.Count - 1);
        RefreshBattlePages();
        List<Choice<string?>> charsets = [new Choice<string?>(null, "(none)"), .. CharsetPaths().Select(p => new Choice<string?>(p, p))];
        if (!charsets.SequenceEqual(_charsetChoices))        // a new list while the selection changes can lose the selection
        {
            _charsetChoices = charsets;
            OnPropertyChanged(nameof(CharsetChoices));
        }
        UpdateLabels();
        ActorChoices = [new Choice<int>(0, "(none)"), .. Db.Actors.Select((a, n) => new Choice<int>(n + 1, Invariant($"{n + 1:D3}: {a.Name}")))];
        StartParty = [.. Enumerable.Range(0, DatabaseData.MaxPartySize).Select(slot => new StartMemberRow(this, slot))];
        OnPropertyChanged(nameof(StartParty));
        OnPropertyChanged(nameof(StartGold));
        OnPropertyChanged(nameof(CurrencyInfo));
        foreach (var row in TermRows)
        {
            row.Update();
        }
        _loading = false;
        ShowActor();
        ShowItem();
        ShowBattlePages();
        Validate();
    }

    private List<string> CharsetPaths()
    {
        var paths = _folder.FindImages(CharsetConverter.ImageWidth, CharsetConverter.ImageHeight);
        foreach (var path in Db.Actors.Select(a => a.Charset).OfType<string>().Where(p => !paths.Contains(p)))
        {
            paths.Add(path);
        }
        return paths;
    }

    private void UpdateLabels()
    {
        Replace(Actors, Db.Actors.Select((a, n) => Invariant($"{n + 1:D3}: {a.Name}")));
        Replace(Items, Db.Items.Select((i, n) => Invariant($"{n + 1:D3}: {i.Name}")));
        UpdateBattleLabels();
        OnPropertyChanged(nameof(SelectedActor));
        OnPropertyChanged(nameof(SelectedItem));
    }

    internal void Replace(ObservableCollection<string> target, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (target.Count == list.Count)
        {
            for (var i = 0; i < list.Count; i++)                // renaming one entry keeps the selection
            {
                if (target[i] != list[i])
                {
                    var loading = _loading;
                    _loading = true;
                    target[i] = list[i];
                    _loading = loading;
                }
            }
            return;
        }
        var wasLoading = _loading;
        _loading = true;
        target.Clear();
        foreach (var item in list)
        {
            target.Add(item);
        }
        _loading = wasLoading;
    }

    private void RaiseCommands()
    {
        foreach (var command in new[]
        {
            AddActorCommand, CopyActorCommand, RemoveActorCommand, ActorUpCommand, ActorDownCommand,
            AddItemCommand, CopyItemCommand, RemoveItemCommand, ItemUpCommand, ItemDownCommand,
        })
        {
            command.RaiseCanExecuteChanged();
        }
        RaiseBattleCommands();
    }

    // --- changes and undo --------------------------------------------------------------------

    private sealed class DatabaseEdit(string description, string before, string after, Action<string> restore) : IEdit
    {
        public string Description => description;
        public string After { get; set; } = after;
        public void Undo() => restore(before);
        public void Redo() => restore(After);
    }

    private string Capture() => JsonSerializer.Serialize(_folder.Database, ProjectJson.Options);

    private void Restore(string state) =>
        _folder.Database = JsonSerializer.Deserialize<DatabaseData>(state, ProjectJson.Options) ?? new DatabaseData();

    /// <summary>Applies a change as one undo step; the same change right after merges into it.</summary>
    private void Change(string description, Action change)
    {
        if (_loading)
        {
            return;
        }
        var before = Capture();
        change();
        var after = Capture();
        if (before == after)
        {
            return;                                     // bindings that write back the same value
        }
        if (_undo.Top == _lastEdit && _lastEdit is not null && _lastEdit.Description == description && _undo.IsDirty)
        {
            _lastEdit.After = after;
        }
        else
        {
            _lastEdit = new DatabaseEdit(description, before, after, Restore);
            _undo.Push(_lastEdit);
        }
        Validate();
    }

    /// <summary>A change that adds, removes or moves entries: one undo step, then everything is reloaded.</summary>
    internal void Structural(string description, Action change)
    {
        _lastEdit = null;
        var before = Capture();
        change();
        _undo.Push(new DatabaseEdit(description, before, Capture(), Restore));
        Refresh();
    }

    /// <summary>For the smoke test: adds an item and a skill, edits them, undoes everything and checks the database is as before.</summary>
    public bool SelfTest()
    {
        var before = Capture();
        AddItemCommand.Execute(null);
        var id = _item + 1;
        ItemName = "Tonic";
        ItemName = "Tonic X";
        KindChoice = Kinds.First(k => k.Value == ItemKind.Medicine);
        Hp = 50;
        var merged = _undo.UndoDescription == Invariant($"HP of item {id}");
        _undo.Undo();
        _undo.Undo();
        _undo.Undo();
        var oneNameStep = _undo.UndoDescription == "new item";
        _undo.Undo();
        Refresh();
        var itemsUndone = Capture() == before;

        SkillList.AddCommand.Execute(null);                 // a skill through the list buttons, renamed, of another kind
        var skill = SkillList.Id;
        SkillName = "Spark";
        SkillName = "Sparks";
        SkillKindChoice = SkillKinds.First(k => k.Value == SkillKind.Recovery);
        var kindStep = _undo.UndoDescription == Invariant($"kind of skill {skill}") && CurrentSkill?.Use == SkillUse.Battle;
        _undo.Undo();
        var nameStep = _undo.UndoDescription == Invariant($"name of skill {skill}");
        _undo.Undo();
        _undo.Undo();
        Refresh();
        return merged && oneNameStep && itemsUndone && kindStep && nameStep && Capture() == before;
    }

    public void Dispose() => _charsets.Dispose();
}

/// <summary>One parameter curve of the current actor with its chart.</summary>
public sealed class ParameterRow(DatabaseViewModel owner, Parameter parameter, string name) : ViewModelBase
{
    public string Name => name;

    public decimal Minimum => ActorParameters.Minimum(parameter);

    public decimal Maximum => ActorParameters.Limit(parameter);

    private ParameterCurve Curve => owner.CurrentActor?.Parameters[parameter] ?? new ParameterCurve();

    public decimal Start
    {
        get => Curve.Start;
        set => owner.EditCurve(parameter, "at level 1", c => c.Start = (int)value);
    }

    public decimal End
    {
        get => Curve.End;
        set => owner.EditCurve(parameter, "at the maximum level", c => c.End = (int)value);
    }

    public decimal Growth
    {
        get => Curve.Growth;
        set => owner.EditCurve(parameter, "growth", c => c.Growth = (int)value);
    }

    public IList<Point> Points => owner.ChartPoints(parameter);

    public void Update()
    {
        OnPropertyChanged(nameof(Start));
        OnPropertyChanged(nameof(End));
        OnPropertyChanged(nameof(Growth));
        OnPropertyChanged(nameof(Points));
    }
}

/// <summary>One slot of the current actor's initial equipment.</summary>
public sealed class EquipmentRow : ViewModelBase
{
    private readonly DatabaseViewModel _owner;
    private readonly EquipSlot _slot;

    public EquipmentRow(DatabaseViewModel owner, EquipSlot slot, string name)
    {
        (_owner, _slot, Name) = (owner, slot, name);
        Choices = owner.EquipmentChoices(slot);
    }

    public string Name { get; }

    public IReadOnlyList<Choice<int>> Choices { get; }

    public Choice<int>? Selected
    {
        get => Choices.FirstOrDefault(c => c.Value == (_owner.CurrentActor?.Equipment[_slot] ?? 0));
        set
        {
            if (value is not null)
            {
                _owner.EditEquipment(_slot, value.Value);
            }
        }
    }
}

/// <summary>One line of the level table.</summary>
public sealed record LevelRow(bool IsInitial, string Text);

/// <summary>Whether one actor can equip the current item.</summary>
public sealed class EquippableRow(DatabaseViewModel owner, int actorId, string label) : ViewModelBase
{
    public string Label => label;

    public bool IsChecked
    {
        get => owner.CanEquip(actorId);
        set => owner.SetEquippable(actorId, value);
    }
}

/// <summary>One of the four places of the start party.</summary>
public sealed class StartMemberRow(DatabaseViewModel owner, int slot) : ViewModelBase
{
    public string Label => Invariant($"Member {slot + 1}");

    public IReadOnlyList<Choice<int>> Choices => owner.ActorChoices;

    public Choice<int>? Selected
    {
        get => Choices.FirstOrDefault(c => c.Value == owner.StartMember(slot));
        set
        {
            if (value is not null)
            {
                owner.SetStartMember(slot, value.Value);
            }
        }
    }

    public void Update() => OnPropertyChanged(nameof(Selected));
}

/// <summary>One editable term.</summary>
public sealed class TermRow(DatabaseViewModel owner, TermInfo term, Func<Terms> terms) : ViewModelBase
{
    public string Group => term.Group;

    public string Label => term.Label;

    public int MaxLength => term.MaxLength;

    /// <summary>Lines and messages get a wider box than words.</summary>
    public double BoxWidth => term.Kind is TermKind.Line or TermKind.Message or TermKind.Battle ? 460 : 240;

    public string Text
    {
        get => term.Get(terms());
        set => owner.SetTerm(term, value);
    }

    public void Update() => OnPropertyChanged(nameof(Text));
}
