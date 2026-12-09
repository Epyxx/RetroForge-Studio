// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using RetroForge.App.Rendering;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>The database pages for battles: skills, states, enemies, troops and the skills actors learn.</summary>
public sealed partial class DatabaseViewModel
{
    /// <summary>The troop preview: the battle area above the party's window.</summary>
    public const int PreviewWidth = Troop.AreaColumns * 8, PreviewHeight = Troop.AreaRows * 8;

    private readonly Dictionary<string, RgbaImage?> _pictures = new(StringComparer.Ordinal);
    private List<Choice<string?>> _battlerChoices = [];

    public EntryList SkillList { get; private set; } = null!;
    public EntryList StateList { get; private set; } = null!;
    public EntryList EnemyList { get; private set; } = null!;
    public EntryList TroopList { get; private set; } = null!;

    internal bool Loading => _loading;

    internal void ResetMerge() => _lastEdit = null;

    /// <summary>"001: Fire" for every skill (and "(none)" first when asked).</summary>
    internal IReadOnlyList<Choice<int>> SkillChoices { get; private set; } = [];

    internal IReadOnlyList<Choice<int>> EnemyChoices { get; private set; } = [];

    private void InitBattlePages()
    {
        SkillList = new EntryList(this, "skill", DatabaseData.MaxSkills, () => Db.Skills.Count, () => DatabaseEditing.AddSkill(_folder),
            id => DatabaseEditing.CopySkill(_folder, id), id => DatabaseEditing.RemoveSkill(_folder, id),
            (from, to) => DatabaseEditing.MoveSkill(_folder, from, to), ShowSkill);
        StateList = new EntryList(this, "state", DatabaseData.MaxStates, () => Db.States.Count, () => DatabaseEditing.AddState(_folder),
            id => DatabaseEditing.CopyState(_folder, id), id => DatabaseEditing.RemoveState(_folder, id),
            (from, to) => DatabaseEditing.MoveState(_folder, from, to), ShowState);
        EnemyList = new EntryList(this, "enemy", DatabaseData.MaxEnemies, () => Db.Enemies.Count, () => DatabaseEditing.AddEnemy(_folder),
            id => DatabaseEditing.CopyEnemy(_folder, id), id => DatabaseEditing.RemoveEnemy(_folder, id),
            (from, to) => DatabaseEditing.MoveEnemy(_folder, from, to), ShowEnemy);
        TroopList = new EntryList(this, "troop", DatabaseData.MaxTroops, () => Db.Troops.Count, () => DatabaseEditing.AddTroop(_folder),
            id => DatabaseEditing.CopyTroop(_folder, id), id => DatabaseEditing.RemoveTroop(_folder, id),
            (from, to) => DatabaseEditing.MoveTroop(_folder, from, to), ShowTroop);
        AddLearnedSkillCommand = new RelayCommand(AddLearnedSkill, () => CurrentActor is not null && Db.Skills.Count > 0);
        AddActionCommand = new RelayCommand(AddAction, () => CurrentEnemy is { } e && e.Actions.Count < Enemy.MaxActions);
        AddMemberCommand = new RelayCommand(AddMember, () => CurrentTroop is { } t && t.Members.Count < Troop.MaxMembers && Db.Enemies.Count > 0);
        ArrangeCommand = new RelayCommand(Arrange, () => CurrentTroop is { Members.Count: > 0 });
        InitAnimationPage();
    }

    private void RefreshBattlePages()
    {
        SkillList.Clamp();
        StateList.Clamp();
        EnemyList.Clamp();
        TroopList.Clamp();
        _pictures.Clear();
        RefreshAnimationPage();
        List<Choice<string?>> battlers = [new Choice<string?>(null, "(none)"),
            .. BattlerPaths().Select(p => new Choice<string?>(p, p))];
        if (!battlers.SequenceEqual(_battlerChoices))
        {
            _battlerChoices = battlers;
            OnPropertyChanged(nameof(BattlerChoices));
        }
    }

    private void ShowBattlePages()
    {
        ShowSkill();
        ShowState();
        ShowEnemy();
        ShowTroop();
        ShowActorSkills();
        ShowAnimation();
    }

    private void UpdateBattleLabels()
    {
        Replace(SkillList.Labels, Db.Skills.Select((s, n) => Invariant($"{n + 1:D3}: {s.Name}")));
        Replace(StateList.Labels, Db.States.Select((s, n) => Invariant($"{n + 1:D3}: {s.Name}")));
        Replace(EnemyList.Labels, Db.Enemies.Select((e, n) => Invariant($"{n + 1:D3}: {e.Name}")));
        Replace(TroopList.Labels, Db.Troops.Select((t, n) => Invariant($"{n + 1:D3}: {t.Name}")));
        SkillChoices = [.. Db.Skills.Select((s, n) => new Choice<int>(n + 1, Invariant($"{n + 1:D3}: {s.Name}")))];
        EnemyChoices = [.. Db.Enemies.Select((e, n) => new Choice<int>(n + 1, Invariant($"{n + 1:D3}: {e.Name}")))];
        foreach (var list in new[] { SkillList, StateList, EnemyList, TroopList })
        {
            list.Raise();
        }
        UpdateAnimationLabels();
    }

    private void RaiseBattleCommands()
    {
        foreach (var list in new[] { SkillList, StateList, EnemyList, TroopList })
        {
            list.Raise();
        }
        foreach (var command in new[] { AddLearnedSkillCommand, AddActionCommand, AddMemberCommand, ArrangeCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private void Notify(params string[] names)
    {
        foreach (var name in names)
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>A picture of the project (cached until the next refresh), or null.</summary>
    internal RgbaImage? Picture(string? path)
    {
        if (path is not { Length: > 0 })
        {
            return null;
        }
        if (!_pictures.TryGetValue(path, out var image))
        {
            try
            {
                image = Png.Load(_folder.Resolve(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                image = null;
            }
            _pictures[path] = image;
        }
        return image;
    }

    private List<string> BattlerPaths()
    {
        var paths = _folder.FindImages((w, h) => w % 8 == 0 && h % 8 == 0 && w <= Enemy.MaxBattlerWidth && h <= Enemy.MaxBattlerHeight
            && (w, h) != (16, 16));                         // single metatiles and charset frames are not battlers
        foreach (var path in Db.Enemies.Select(e => e.Battler).OfType<string>().Where(p => !paths.Contains(p)))
        {
            paths.Add(path);
        }
        return paths;
    }

    // --- actors: skills learned --------------------------------------------------------------

    public RelayCommand AddLearnedSkillCommand { get; private set; } = null!;

    public IReadOnlyList<LearnedSkillRow> LearnedSkills { get; private set; } = [];

    public decimal ActorCritical
    {
        get => CurrentActor?.CriticalRate ?? 0;
        set => EditActor("critical hit chance", a => a.CriticalRate = (int)value);
    }

    internal void EditLearned(int index, string what, Action<LearnedSkill> change) =>
        EditActor($"learned skill {index + 1} {what}", a => change(a.Skills![index]));

    private void AddLearnedSkill()
    {
        EditActor("learned skills", a => (a.Skills ??= []).Add(new LearnedSkill { Level = a.InitialLevel, Skill = 1 }));
        ShowActorSkills();
    }

    internal void RemoveLearned(int index)
    {
        EditActor("learned skills", a =>
        {
            a.Skills!.RemoveAt(index);
            if (a.Skills.Count == 0)
            {
                a.Skills = null;
            }
        });
        ShowActorSkills();
    }

    private void ShowActorSkills()
    {
        LearnedSkills = [.. Enumerable.Range(0, CurrentActor?.Skills?.Count ?? 0).Select(i => new LearnedSkillRow(this, i))];
        Notify(nameof(LearnedSkills), nameof(ActorCritical));
        AddLearnedSkillCommand.RaiseCanExecuteChanged();
    }

    internal LearnedSkill? Learned(int index) => CurrentActor?.Skills is { } list && index < list.Count ? list[index] : null;

    // --- skills ------------------------------------------------------------------------------

    internal Skill? CurrentSkill => Db.Skill(SkillList.Id);

    public bool HasSkill => CurrentSkill is not null;

    private void EditSkill(string what, Action<Skill> change)
    {
        if (CurrentSkill is { } skill)
        {
            Change(Invariant($"{what} of skill {SkillList.Id}"), () => change(skill));
        }
    }

    public string SkillName
    {
        get => CurrentSkill?.Name ?? string.Empty;
        set
        {
            EditSkill("name", s => s.Name = value);
            UpdateLabels();
        }
    }

    public string SkillDescription
    {
        get => CurrentSkill?.Description ?? string.Empty;
        set
        {
            EditSkill("description", s => s.Description = value);
            OnPropertyChanged(nameof(SkillDescriptionInfo));
        }
    }

    public string SkillDescriptionInfo => Invariant($"{SkillDescription.Length}/{DatabaseValidator.MaxDescriptionLength} characters");

    public IReadOnlyList<Choice<SkillKind>> SkillKinds { get; } =
    [
        new(SkillKind.Damage, "Damage (HP or MP)"), new(SkillKind.Recovery, "Recovery (HP or MP)"),
        new(SkillKind.States, "States only"), new(SkillKind.Switch, "Switch (turns a switch on)"),
    ];

    public Choice<SkillKind>? SkillKindChoice
    {
        get => SkillKinds.FirstOrDefault(k => k.Value == CurrentSkill?.Kind);
        set
        {
            if (value is not null && CurrentSkill is { } skill && skill.Kind != value.Value)
            {
                Change(Invariant($"kind of skill {SkillList.Id}"), () => DatabaseEditing.SetSkillKind(_folder, SkillList.Id, value.Value));
                ShowSkill();
            }
        }
    }

    public IReadOnlyList<Choice<SkillTarget>> SkillTargets { get; } =
    [
        new(SkillTarget.Enemy, "One enemy"), new(SkillTarget.AllEnemies, "All enemies"), new(SkillTarget.Ally, "One ally"),
        new(SkillTarget.AllAllies, "All allies"), new(SkillTarget.User, "The user"),
    ];

    public Choice<SkillTarget>? SkillTargetChoice
    {
        get => SkillTargets.FirstOrDefault(t => t.Value == CurrentSkill?.Target);
        set
        {
            if (value is not null)
            {
                EditSkill("target", s => s.Target = value.Value);
            }
        }
    }

    public IReadOnlyList<Choice<SkillUse>> SkillUses { get; } =
    [
        new(SkillUse.Battle, "In battle"), new(SkillUse.Menu, "In the menu"), new(SkillUse.Both, "In battle and in the menu"),
    ];

    public Choice<SkillUse>? SkillUseChoice
    {
        get => SkillUses.FirstOrDefault(u => u.Value == CurrentSkill?.Use);
        set
        {
            if (value is not null)
            {
                EditSkill("use", s => s.Use = value.Value);
            }
        }
    }

    public IReadOnlyList<Choice<SkillStat>> SkillStats => [new(SkillStat.Hp, Db.Terms.Hp), new(SkillStat.Mp, Db.Terms.Mp)];

    public Choice<SkillStat>? SkillStatChoice
    {
        get => SkillStats.FirstOrDefault(s => s.Value == (CurrentSkill?.Stat ?? SkillStat.Hp));
        set
        {
            if (value is not null)
            {
                EditSkill("value", s => s.Stat = value.Value);
            }
        }
    }

    public decimal SkillMpCost { get => CurrentSkill?.MpCost ?? 0; set => EditSkill("MP cost", s => s.MpCost = (int)value); }
    public decimal SkillPower { get => CurrentSkill?.Power ?? 0; set => EditSkill("power", s => s.Power = (int)value); }
    public decimal SkillAttackInfluence { get => CurrentSkill?.AttackInfluence ?? 0; set => EditSkill("attack influence", s => s.AttackInfluence = (int)value); }
    public decimal SkillMindInfluence { get => CurrentSkill?.MindInfluence ?? 0; set => EditSkill("mind influence", s => s.MindInfluence = (int)value); }
    public decimal SkillVariance { get => CurrentSkill?.Variance ?? 0; set => EditSkill("variance", s => s.Variance = (int)value); }
    public decimal SkillHitRate { get => CurrentSkill?.HitRate ?? 100; set => EditSkill("hit rate", s => s.HitRate = (int)value); }

    public bool IsAmountSkill => CurrentSkill?.Kind is SkillKind.Damage or SkillKind.Recovery;
    public bool IsSwitchSkill => CurrentSkill?.Kind == SkillKind.Switch;
    public bool HasSkillStates => CurrentSkill is { Kind: not SkillKind.Switch };

    public IReadOnlyList<Choice<int>> SkillSwitches { get; private set; } = [];

    public Choice<int>? SkillSwitchChoice
    {
        get => SkillSwitches.FirstOrDefault(s => s.Value == (CurrentSkill?.Switch ?? 0));
        set
        {
            if (value is not null)
            {
                EditSkill("switch", s => s.Switch = value.Value);
            }
        }
    }

    public IReadOnlyList<SkillStateRow> SkillStateRows { get; private set; } = [];

    internal bool SkillChangesState(int stateId, bool adds) =>
        (adds ? CurrentSkill?.AddStates : CurrentSkill?.RemoveStates)?.Contains(stateId) == true;

    internal void SetSkillState(int stateId, bool adds, bool on)
    {
        if (SkillChangesState(stateId, adds) == on)
        {
            return;
        }
        EditSkill(adds ? "added states" : "removed states", s =>
        {
            var list = (adds ? s.AddStates : s.RemoveStates) ?? [];
            list.Remove(stateId);
            if (on)
            {
                list.Add(stateId);
                list.Sort();
            }
            if (adds)
            {
                s.AddStates = list.Count > 0 ? list : null;
            }
            else
            {
                s.RemoveStates = list.Count > 0 ? list : null;
            }
        });
    }

    private void ShowSkill()
    {
        SkillSwitches = [new Choice<int>(0, "(choose a switch)"),
            .. Enumerable.Range(1, NameLists.ShownCount(_folder.System.Switches, SystemData.MaxSwitches, CurrentSkill?.Switch ?? 0))
                .Select(id => new Choice<int>(id, NameLists.Label(_folder.System.Switches, id)))];
        SkillStateRows = CurrentSkill is null ? [] : [.. Db.States.Select((s, n) => new SkillStateRow(this, n + 1, Invariant($"{n + 1:D3}: {s.Name}")))];
        Notify(nameof(HasSkill), nameof(SkillName), nameof(SkillDescription), nameof(SkillDescriptionInfo), nameof(SkillKindChoice),
            nameof(SkillTargetChoice), nameof(SkillUseChoice), nameof(SkillStats), nameof(SkillStatChoice), nameof(SkillMpCost),
            nameof(SkillPower), nameof(SkillAttackInfluence), nameof(SkillMindInfluence), nameof(SkillVariance), nameof(SkillHitRate),
            nameof(IsAmountSkill), nameof(IsSwitchSkill), nameof(HasSkillStates), nameof(SkillSwitches), nameof(SkillSwitchChoice),
            nameof(SkillStateRows), nameof(HasStatesToChange), nameof(SkillAnimationChoice));
        SkillList.Raise();
    }

    public bool HasStatesToChange => Db.States.Count > 0;

    // --- states ------------------------------------------------------------------------------

    internal State? CurrentState => Db.State(StateList.Id);

    public bool HasState => CurrentState is not null;

    private void EditState(string what, Action<State> change)
    {
        if (CurrentState is { } state)
        {
            Change(Invariant($"{what} of state {StateList.Id}"), () => change(state));
        }
    }

    public string StateName
    {
        get => CurrentState?.Name ?? string.Empty;
        set
        {
            EditState("name", s => s.Name = value);
            UpdateLabels();
        }
    }

    public decimal StatePriority { get => CurrentState?.Priority ?? 0; set => EditState("priority", s => s.Priority = (int)value); }

    public IReadOnlyList<Choice<StateRestriction>> StateRestrictions { get; } =
        [new(StateRestriction.None, "None"), new(StateRestriction.CannotAct, "Cannot act (skips its turns)")];

    public Choice<StateRestriction>? StateRestrictionChoice
    {
        get => StateRestrictions.FirstOrDefault(r => r.Value == CurrentState?.Restriction);
        set
        {
            if (value is not null)
            {
                EditState("restriction", s => s.Restriction = value.Value);
            }
        }
    }

    public decimal StateAttack { get => CurrentState?.AttackPercent ?? 100; set => EditState("attack", s => s.AttackPercent = (int)value); }
    public decimal StateDefense { get => CurrentState?.DefensePercent ?? 100; set => EditState("defense", s => s.DefensePercent = (int)value); }
    public decimal StateMind { get => CurrentState?.MindPercent ?? 100; set => EditState("mind", s => s.MindPercent = (int)value); }
    public decimal StateAgility { get => CurrentState?.AgilityPercent ?? 100; set => EditState("agility", s => s.AgilityPercent = (int)value); }
    public decimal StateHpPerTurn { get => CurrentState?.HpPerTurn ?? 0; set => EditState("HP per turn", s => s.HpPerTurn = (int)value); }
    public decimal StateHpOnMap { get => CurrentState?.HpOnMap ?? 0; set => EditState("HP on the map", s => s.HpOnMap = (int)value); }
    public decimal StateSteps { get => CurrentState?.Steps ?? 0; set => EditState("steps", s => s.Steps = (int)value); }
    public decimal StateRecoveryTurns { get => CurrentState?.RecoveryTurns ?? 0; set => EditState("recovery turns", s => s.RecoveryTurns = (int)value); }
    public decimal StateRecoveryChance { get => CurrentState?.RecoveryChance ?? 0; set => EditState("recovery chance", s => s.RecoveryChance = (int)value); }
    public decimal StateDamageRecovery { get => CurrentState?.DamageRecovery ?? 0; set => EditState("recovery on a hit", s => s.DamageRecovery = (int)value); }
    public bool StateAfterBattle { get => CurrentState?.AfterBattle ?? false; set => EditState("after battle", s => s.AfterBattle = value); }
    public string StateActorMessage { get => CurrentState?.ActorMessage ?? string.Empty; set => EditState("actor message", s => s.ActorMessage = value); }
    public string StateEnemyMessage { get => CurrentState?.EnemyMessage ?? string.Empty; set => EditState("enemy message", s => s.EnemyMessage = value); }
    public string StateRecoveredMessage { get => CurrentState?.RecoveredMessage ?? string.Empty; set => EditState("recovery message", s => s.RecoveredMessage = value); }

    private void ShowState()
    {
        Notify(nameof(HasState), nameof(StateName), nameof(StatePriority), nameof(StateRestrictionChoice), nameof(StateAttack),
            nameof(StateDefense), nameof(StateMind), nameof(StateAgility), nameof(StateHpPerTurn), nameof(StateHpOnMap), nameof(StateSteps),
            nameof(StateRecoveryTurns), nameof(StateRecoveryChance), nameof(StateDamageRecovery), nameof(StateAfterBattle),
            nameof(StateActorMessage), nameof(StateEnemyMessage), nameof(StateRecoveredMessage));
        StateList.Raise();
    }

    // --- enemies -----------------------------------------------------------------------------

    internal Enemy? CurrentEnemy => Db.Enemy(EnemyList.Id);

    public bool HasEnemy => CurrentEnemy is not null;

    private void EditEnemy(string what, Action<Enemy> change)
    {
        if (CurrentEnemy is { } enemy)
        {
            Change(Invariant($"{what} of enemy {EnemyList.Id}"), () => change(enemy));
            OnPropertyChanged(nameof(PreviewRows));
        }
    }

    // --- damage preview ---------------------------------------------------------------------

    private int _previewActor = 1;
    private int _previewLevel = 1;

    public IReadOnlyList<Choice<int>> PreviewActors =>
        [.. Db.Actors.Select((a, n) => new Choice<int>(n + 1, Invariant($"{n + 1:D3}: {a.Name}")))];

    public Choice<int>? PreviewActor
    {
        get => PreviewActors.FirstOrDefault(c => c.Value == _previewActor);
        set
        {
            if (value is not null && value.Value != _previewActor)
            {
                _previewActor = value.Value;
                _previewLevel = Db.Actor(_previewActor)?.InitialLevel ?? 1;
                Notify(nameof(PreviewLevel), nameof(PreviewMaxLevel), nameof(PreviewRows));
            }
        }
    }

    public decimal PreviewLevel
    {
        get => _previewLevel;
        set
        {
            _previewLevel = Math.Max(1, (int)value);
            OnPropertyChanged(nameof(PreviewRows));
        }
    }

    public int PreviewMaxLevel => Math.Clamp(Db.Actor(_previewActor)?.MaxLevel ?? 1, 1, Actor.LevelLimit);

    /// <summary>The actor's attack and skills against the selected enemy and back (BattleModel's rules as ranges).</summary>
    public IReadOnlyList<string> PreviewRows
    {
        get
        {
            if (CurrentEnemy is null || Db.Actor(_previewActor) is null)
            {
                return ["Choose an actor (Actors page) to compare it with this enemy."];
            }
            try
            {
                return [.. DamagePreview.Lines(Db, _previewActor, _previewLevel, EnemyList.Id).Select(Describe)];
            }
            catch (ArgumentException ex)
            {
                return [ex.Message];
            }
        }
    }

    private static string Describe(PreviewLine line)
    {
        var what = line.Recovery ? "recovers" : line.Stat == SkillStat.Mp ? "MP damage" : "damage";
        var range = line.Min == line.Max ? Invariant($"{line.Min}") : Invariant($"{line.Min}-{line.Max}");
        var text = Invariant($"{line.Action}: {line.HitPercent} % hit, {what} {range}");
        if (line.CriticalPercent > 0)
        {
            text += Invariant($", {line.CriticalPercent} % critical (×2)");
        }
        if (line.HitsToDefeat is { } hits)
        {
            text += Invariant($", about {hits} {(hits == 1 ? "hit" : "hits")} to defeat");
        }
        return text;
    }

    public string EnemyName
    {
        get => CurrentEnemy?.Name ?? string.Empty;
        set
        {
            EditEnemy("name", e => e.Name = value);
            UpdateLabels();
        }
    }

    public IReadOnlyList<Choice<string?>> BattlerChoices => _battlerChoices;

    public Choice<string?>? EnemyBattlerChoice
    {
        get => _battlerChoices.FirstOrDefault(c => c.Value == CurrentEnemy?.Battler);
        set
        {
            if (value is not null && CurrentEnemy is { } enemy && enemy.Battler != value.Value)
            {
                EditEnemy("battler", e => e.Battler = value.Value);
                Notify(nameof(EnemyBattlerImage), nameof(EnemyBattlerInfo), nameof(EnemyBattlerWidth), nameof(EnemyBattlerHeight));
            }
        }
    }

    public WriteableBitmap? EnemyBattlerImage => Picture(CurrentEnemy?.Battler) is { } image ? PixelImages.ToBitmap(image) : null;

    /// <summary>The battler preview at twice its size.</summary>
    public double EnemyBattlerWidth => 2 * (Picture(CurrentEnemy?.Battler)?.Width ?? 0);

    public double EnemyBattlerHeight => 2 * (Picture(CurrentEnemy?.Battler)?.Height ?? 0);

    public string EnemyBattlerInfo => Picture(CurrentEnemy?.Battler) is { } image
        ? Invariant($"{image.Width}×{image.Height} pixels ({image.Width / 8}×{image.Height / 8} cells); at most {Enemy.MaxBattlerWidth}×{Enemy.MaxBattlerHeight}")
        : Invariant($"PNG, sides in multiples of 8, at most {Enemy.MaxBattlerWidth}×{Enemy.MaxBattlerHeight} pixels");

    public decimal EnemyHp { get => CurrentEnemy?.Hp ?? 1; set => EditEnemy("HP", e => e.Hp = (int)value); }
    public decimal EnemyMp { get => CurrentEnemy?.Mp ?? 0; set => EditEnemy("MP", e => e.Mp = (int)value); }
    public decimal EnemyAttack { get => CurrentEnemy?.Attack ?? 0; set => EditEnemy("attack", e => e.Attack = (int)value); }
    public decimal EnemyDefense { get => CurrentEnemy?.Defense ?? 0; set => EditEnemy("defense", e => e.Defense = (int)value); }
    public decimal EnemyMind { get => CurrentEnemy?.Mind ?? 0; set => EditEnemy("mind", e => e.Mind = (int)value); }
    public decimal EnemyAgility { get => CurrentEnemy?.Agility ?? 0; set => EditEnemy("agility", e => e.Agility = (int)value); }
    public decimal EnemyCritical { get => CurrentEnemy?.CriticalRate ?? 0; set => EditEnemy("critical hit chance", e => e.CriticalRate = (int)value); }
    public decimal EnemyExp { get => CurrentEnemy?.Exp ?? 0; set => EditEnemy("EXP", e => e.Exp = (int)value); }
    public decimal EnemyGold { get => CurrentEnemy?.Gold ?? 0; set => EditEnemy("gold", e => e.Gold = (int)value); }
    public decimal EnemyDropChance { get => CurrentEnemy?.DropChance ?? 0; set => EditEnemy("drop chance", e => e.DropChance = (int)value); }

    public string MaxHpLabel => Db.Terms.MaxHp;
    public string MaxMpLabel => Db.Terms.MaxMp;
    public string ExpLabel => Db.Terms.Exp;

    public IReadOnlyList<Choice<int>> DropChoices { get; private set; } = [];

    public Choice<int>? EnemyDropChoice
    {
        get => DropChoices.FirstOrDefault(c => c.Value == (CurrentEnemy?.DropItem ?? 0));
        set
        {
            if (value is not null)
            {
                EditEnemy("dropped item", e => e.DropItem = value.Value);
            }
        }
    }

    public IReadOnlyList<EnemyActionRow> EnemyActions { get; private set; } = [];

    public RelayCommand AddActionCommand { get; private set; } = null!;

    internal EnemyAction? Action(int index) => CurrentEnemy?.Actions is { } list && index < list.Count ? list[index] : null;

    internal void EditAction(int index, string what, Action<EnemyAction> change) =>
        EditEnemy($"action {index + 1} {what}", e => change(e.Actions[index]));

    private void AddAction()
    {
        EditEnemy("actions", e => e.Actions.Add(new EnemyAction()));
        ShowEnemyActions();
    }

    internal void RemoveAction(int index)
    {
        EditEnemy("actions", e => e.Actions.RemoveAt(index));
        ShowEnemyActions();
    }

    private void ShowEnemyActions()
    {
        EnemyActions = [.. Enumerable.Range(0, CurrentEnemy?.Actions.Count ?? 0).Select(i => new EnemyActionRow(this, i))];
        OnPropertyChanged(nameof(EnemyActions));
        AddActionCommand.RaiseCanExecuteChanged();
    }

    private void ShowEnemy()
    {
        DropChoices = [new Choice<int>(0, "(nothing)"), .. Db.Items.Select((i, n) => new Choice<int>(n + 1, Invariant($"{n + 1:D3}: {i.Name}")))];
        Notify(nameof(HasEnemy), nameof(EnemyName), nameof(EnemyBattlerChoice), nameof(EnemyBattlerImage), nameof(EnemyBattlerInfo),
            nameof(EnemyBattlerWidth), nameof(EnemyBattlerHeight),
            nameof(EnemyHp), nameof(EnemyMp), nameof(EnemyAttack), nameof(EnemyDefense), nameof(EnemyMind), nameof(EnemyAgility),
            nameof(EnemyCritical), nameof(EnemyExp), nameof(EnemyGold), nameof(DropChoices), nameof(EnemyDropChoice), nameof(EnemyDropChance),
            nameof(MaxHpLabel), nameof(MaxMpLabel), nameof(ExpLabel), nameof(PreviewActors), nameof(PreviewActor), nameof(PreviewLevel),
            nameof(PreviewMaxLevel), nameof(PreviewRows));
        ShowEnemyActions();
        EnemyList.Raise();
    }

    // --- troops ------------------------------------------------------------------------------

    internal Troop? CurrentTroop => Db.Troop(TroopList.Id);

    public bool HasTroop => CurrentTroop is not null;

    private void EditTroop(string what, Action<Troop> change)
    {
        if (CurrentTroop is { } troop)
        {
            Change(Invariant($"{what} of troop {TroopList.Id}"), () => change(troop));
        }
    }

    public string TroopName
    {
        get => CurrentTroop?.Name ?? string.Empty;
        set
        {
            EditTroop("name", t => t.Name = value);
            UpdateLabels();
        }
    }

    public IReadOnlyList<TroopMemberRow> TroopMembers { get; private set; } = [];

    public RelayCommand AddMemberCommand { get; private set; } = null!;

    public RelayCommand ArrangeCommand { get; private set; } = null!;

    public WriteableBitmap? TroopPreview { get; private set; }

    public string TroopInfo => Invariant(
        $"The battle area is {Troop.AreaColumns}×{Troop.AreaRows} cells ({PreviewWidth}×{PreviewHeight} pixels) above the party's window; positions are the battlers' top-left cells.");

    internal TroopMember? Member(int index) => CurrentTroop?.Members is { } list && index < list.Count ? list[index] : null;

    internal void EditMember(int index, string what, Action<TroopMember> change)
    {
        EditTroop($"member {index + 1} {what}", t => change(t.Members[index]));
        RenderTroop();
    }

    private void AddMember()
    {
        EditTroop("members", t =>
        {
            var right = t.Members.Count == 0 ? 0 : t.Members.Max(m => m.X + BattlerCells(m.Enemy).Columns);
            var (columns, rows) = BattlerCells(1);
            t.Members.Add(new TroopMember { Enemy = 1, X = Math.Min(right, Troop.AreaColumns - columns), Y = Math.Max(0, 15 - rows) });
        });
        ShowTroopMembers();
    }

    internal void RemoveMember(int index)
    {
        EditTroop("members", t => t.Members.RemoveAt(index));
        ShowTroopMembers();
    }

    /// <summary>Places the members side by side with even gaps, standing on row 15.</summary>
    private void Arrange()
    {
        EditTroop("arrangement", t =>
        {
            var sizes = t.Members.Select(m => BattlerCells(m.Enemy)).ToList();
            var gap = Math.Max(0, (Troop.AreaColumns - sizes.Sum(s => s.Columns)) / (sizes.Count + 1));
            var x = gap;
            for (var i = 0; i < t.Members.Count; i++)
            {
                t.Members[i].X = Math.Clamp(x, 0, Troop.AreaColumns - sizes[i].Columns);
                t.Members[i].Y = Math.Max(0, 15 - sizes[i].Rows);
                x += sizes[i].Columns + gap;
            }
        });
        ShowTroopMembers();
    }

    /// <summary>The size of an enemy's battler in cells (1×1 without a picture).</summary>
    internal (int Columns, int Rows) BattlerCells(int enemyId) =>
        Picture(Db.Enemy(enemyId)?.Battler) is { } image ? (Math.Max(1, image.Width / 8), Math.Max(1, image.Height / 8)) : (1, 1);

    private void ShowTroopMembers()
    {
        TroopMembers = [.. Enumerable.Range(0, CurrentTroop?.Members.Count ?? 0).Select(i => new TroopMemberRow(this, i))];
        OnPropertyChanged(nameof(TroopMembers));
        AddMemberCommand.RaiseCanExecuteChanged();
        ArrangeCommand.RaiseCanExecuteChanged();
        RenderTroop();
    }

    /// <summary>Draws the troop's battlers over a dark grid of the battle area.</summary>
    private void RenderTroop()
    {
        var pixels = new int[PreviewWidth * PreviewHeight];
        for (var y = 0; y < PreviewHeight; y++)
        {
            for (var x = 0; x < PreviewWidth; x++)
            {
                pixels[y * PreviewWidth + x] = x % 8 == 0 && y % 8 == 0 ? unchecked((int)0xFF3A3A4A) : unchecked((int)0xFF1C1C26);
            }
        }
        foreach (var member in CurrentTroop?.Members ?? [])
        {
            if (Picture(Db.Enemy(member.Enemy)?.Battler) is not { } image)
            {
                continue;
            }
            var snes = PixelImages.ToSnesPixels(image);       // the colors the console shows
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    var (px, py) = (member.X * 8 + x, member.Y * 8 + y);
                    var argb = snes[y * image.Width + x];
                    if ((uint)argb >> 24 != 0 && px >= 0 && py >= 0 && px < PreviewWidth && py < PreviewHeight)
                    {
                        pixels[py * PreviewWidth + px] = argb;
                    }
                }
            }
        }
        TroopPreview = PixelImages.ToBitmap(pixels, PreviewWidth, PreviewHeight);
        OnPropertyChanged(nameof(TroopPreview));
        OnPropertyChanged(nameof(TroopBudget));
    }

    private CompiledFont? _font;
    private bool _fontLoaded;

    /// <summary>The troop's share of the battle screen (tiles, palettes) and its battle events' bytes, or what keeps it from being built.</summary>
    public string TroopBudget
    {
        get
        {
            if (CurrentTroop is not { } troop || troop.Members.Count == 0)
            {
                return string.Empty;
            }
            if (!_fontLoaded)
            {
                _fontLoaded = true;
                try
                {
                    _font = CompiledFont.Convert(Png.Load(_folder.Resolve(_folder.Project.Text.Font)), []);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
                {
                    _font = null;
                }
            }
            var (budget, problems) = BattleCompiler.Budget(_folder, TroopList.Id, troop, _font);
            if (budget is null)
            {
                return "Budget: " + (problems.Count > 0 ? string.Join(" ", problems) : "the enemies' pictures cannot be built.");
            }
            var text = Invariant($"Budget: {budget.Tiles} of {BattleCompiler.TroopTiles} tiles, {budget.Palettes} of {BattleCompiler.TroopPalettes} palettes");
            text += budget.EventBytes > 0 ? Invariant($", battle events {budget.EventBytes:N0} bytes.") : ".";
            return problems.Count > 0 ? text + " " + string.Join(" ", problems) : text;
        }
    }

    /// <summary>Builds and starts a battle test (set by the main window).</summary>
    public Func<BattleTestSetup, Task>? RunBattleTest { get; set; }

    /// <summary>The battle test dialog for the selected troop, or null.</summary>
    public BattleTestViewModel? BattleTest() =>
        CurrentTroop is { } troop ? new BattleTestViewModel(_folder, TroopList.Id, troop, _lastTest) : null;

    private BattleTestSetup? _lastTest;

    /// <summary>Builds and starts the test the dialog ends with.</summary>
    public async Task StartBattleTestAsync(BattleTestViewModel model)
    {
        _lastTest = model.Setup;
        if (RunBattleTest is { } run)
        {
            await run(model.Setup);
        }
    }

    /// <summary>What the troop's battle events do, in one line.</summary>
    public string TroopEventsInfo => (CurrentTroop?.Pages?.Count ?? 0) switch
    {
        0 => "No battle events: the battle runs on its own.",
        1 => "1 page of battle events.",
        var n => Invariant($"{n} pages of battle events."),
    } + " Pages run at the start of a turn while their conditions hold.";

    /// <summary>The dialog of the selected troop's battle events (a copy of its pages), or null.</summary>
    public TroopEventsViewModel? TroopEvents() =>
        CurrentTroop is { } troop ? new TroopEventsViewModel(_folder, TroopList.Id, troop, _charsets, _log) : null;

    /// <summary>The pages the dialog ends with, as one undo step.</summary>
    public void ApplyTroopEvents(TroopEventsViewModel model)
    {
        EditTroop("battle events", t => t.Pages = model.Result());
        Notify(nameof(TroopEventsInfo));
    }

    private void ShowTroop()
    {
        Notify(nameof(HasTroop), nameof(TroopName), nameof(TroopInfo), nameof(TroopEventsInfo), nameof(TroopBudget));
        ShowTroopMembers();
        TroopList.Raise();
    }
}

/// <summary>The list of one kind of entries on a database page with its New/Copy/Del/▲/▼ buttons.</summary>
public sealed class EntryList : ViewModelBase
{
    private readonly DatabaseViewModel _owner;
    private readonly Func<int> _count;
    private readonly Action _show;
    private int _selected = -1;

    public EntryList(DatabaseViewModel owner, string noun, int max, Func<int> count, Func<int> add, Func<int, int> copy,
        Action<int> remove, Action<int, int> move, Action show)
    {
        (_owner, _count, _show) = (owner, count, show);
        AddCommand = new RelayCommand(() => owner.Structural($"new {noun}", () => _selected = add() - 1), () => count() < max);
        CopyCommand = new RelayCommand(() => owner.Structural($"copy {noun}", () => _selected = copy(Id) - 1), () => HasEntry && count() < max);
        RemoveCommand = new RelayCommand(() => owner.Structural($"remove {noun}", () => remove(Id)), () => HasEntry);
        UpCommand = new RelayCommand(() => owner.Structural($"move {noun}", () =>
        {
            move(Id, Id - 1);
            _selected--;
        }), () => _selected > 0 && HasEntry);
        DownCommand = new RelayCommand(() => owner.Structural($"move {noun}", () =>
        {
            move(Id, Id + 1);
            _selected++;
        }), () => _selected >= 0 && _selected < count() - 1);
    }

    public ObservableCollection<string> Labels { get; } = [];

    /// <summary>Position in the list (id − 1); a list that clears its selection while it is refilled is ignored.</summary>
    public int Selected
    {
        get => _selected;
        set
        {
            if (!_owner.Loading && value >= 0 && value < _count() && value != _selected)
            {
                _selected = value;
                _owner.ResetMerge();
                _show();
            }
        }
    }

    public int Id => _selected + 1;

    public bool HasEntry => _selected >= 0 && _selected < _count();

    public RelayCommand AddCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }

    internal void Clamp() => _selected = Math.Min(Math.Max(_selected, _count() > 0 ? 0 : -1), _count() - 1);

    internal void Raise()
    {
        OnPropertyChanged(nameof(Selected));
        foreach (var command in new[] { AddCommand, CopyCommand, RemoveCommand, UpCommand, DownCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }
}

/// <summary>A skill the current actor learns at a level.</summary>
public sealed class LearnedSkillRow(DatabaseViewModel owner, int index) : ViewModelBase
{
    public decimal Level
    {
        get => owner.Learned(index)?.Level ?? 1;
        set => owner.EditLearned(index, "level", l => l.Level = (int)value);
    }

    public IReadOnlyList<Choice<int>> Choices => owner.SkillChoices;

    public Choice<int>? Selected
    {
        get => Choices.FirstOrDefault(c => c.Value == owner.Learned(index)?.Skill);
        set
        {
            if (value is not null)
            {
                owner.EditLearned(index, "skill", l => l.Skill = value.Value);
            }
        }
    }

    public RelayCommand RemoveCommand => new(() => owner.RemoveLearned(index));
}

/// <summary>Whether the current skill adds or removes one state.</summary>
public sealed class SkillStateRow(DatabaseViewModel owner, int stateId, string label) : ViewModelBase
{
    public string Label => label;

    public bool Adds
    {
        get => owner.SkillChangesState(stateId, adds: true);
        set => owner.SetSkillState(stateId, adds: true, value);
    }

    public bool Removes
    {
        get => owner.SkillChangesState(stateId, adds: false);
        set => owner.SetSkillState(stateId, adds: false, value);
    }
}

/// <summary>One action of the current enemy.</summary>
public sealed class EnemyActionRow(DatabaseViewModel owner, int index) : ViewModelBase
{
    public string Label => Invariant($"{index + 1}.");

    private EnemyAction Action => owner.Action(index) ?? new EnemyAction();

    public static IReadOnlyList<Choice<EnemyActionKind>> Kinds { get; } =
    [
        new(EnemyActionKind.Attack, "Attack"), new(EnemyActionKind.Defend, "Defend"), new(EnemyActionKind.Skill, "Skill"),
        new(EnemyActionKind.Escape, "Run away"), new(EnemyActionKind.Wait, "Wait"),
    ];

    public Choice<EnemyActionKind>? KindChoice
    {
        get => Kinds.FirstOrDefault(k => k.Value == Action.Kind);
        set
        {
            if (value is not null && value.Value != Action.Kind)
            {
                owner.EditAction(index, "kind", a =>
                {
                    a.Kind = value.Value;
                    a.Skill = a.Kind == EnemyActionKind.Skill ? Math.Max(1, a.Skill) : 0;
                });
                Update();
            }
        }
    }

    public bool IsSkill => Action.Kind == EnemyActionKind.Skill;

    public IReadOnlyList<Choice<int>> Skills => owner.SkillChoices;

    public Choice<int>? SkillChoice
    {
        get => Skills.FirstOrDefault(s => s.Value == Action.Skill);
        set
        {
            if (value is not null)
            {
                owner.EditAction(index, "skill", a => a.Skill = value.Value);
            }
        }
    }

    public static IReadOnlyList<Choice<EnemyActionCondition>> Conditions { get; } =
    [
        new(EnemyActionCondition.Always, "Always"), new(EnemyActionCondition.Turns, "On turns"),
        new(EnemyActionCondition.HpBelow, "HP at most (%)"), new(EnemyActionCondition.Switch, "Switch is on"),
    ];

    public Choice<EnemyActionCondition>? ConditionChoice
    {
        get => Conditions.FirstOrDefault(c => c.Value == Action.Condition);
        set
        {
            if (value is not null && value.Value != Action.Condition)
            {
                owner.EditAction(index, "condition", a =>
                {
                    a.Condition = value.Value;
                    (a.ConditionA, a.ConditionB) = value.Value switch
                    {
                        EnemyActionCondition.Turns => (1, 1),
                        EnemyActionCondition.HpBelow => (50, 0),
                        EnemyActionCondition.Switch => (1, 0),
                        _ => (0, 0),
                    };
                });
                Update();
            }
        }
    }

    public bool HasA => Action.Condition != EnemyActionCondition.Always;

    public bool HasB => Action.Condition == EnemyActionCondition.Turns;

    public string ALabel => Action.Condition switch
    {
        EnemyActionCondition.Turns => "turn",
        EnemyActionCondition.HpBelow => "%",
        EnemyActionCondition.Switch => "switch",
        _ => string.Empty,
    };

    public decimal A
    {
        get => Action.ConditionA;
        set => owner.EditAction(index, "condition", a => a.ConditionA = (int)value);
    }

    public decimal B
    {
        get => Action.ConditionB;
        set => owner.EditAction(index, "condition", a => a.ConditionB = (int)value);
    }

    public decimal Rating
    {
        get => Action.Rating;
        set => owner.EditAction(index, "rating", a => a.Rating = (int)value);
    }

    public RelayCommand RemoveCommand => new(() => owner.RemoveAction(index));

    private void Update()
    {
        foreach (var name in new[] { nameof(KindChoice), nameof(IsSkill), nameof(SkillChoice), nameof(ConditionChoice), nameof(HasA), nameof(HasB), nameof(ALabel), nameof(A), nameof(B) })
        {
            OnPropertyChanged(name);
        }
    }
}

/// <summary>One enemy of the current troop and its position.</summary>
public sealed class TroopMemberRow(DatabaseViewModel owner, int index) : ViewModelBase
{
    public string Label => Invariant($"{index + 1}.");

    public IReadOnlyList<Choice<int>> Choices => owner.EnemyChoices;

    public Choice<int>? Selected
    {
        get => Choices.FirstOrDefault(c => c.Value == owner.Member(index)?.Enemy);
        set
        {
            if (value is not null)
            {
                owner.EditMember(index, "enemy", m => m.Enemy = value.Value);
            }
        }
    }

    public decimal X
    {
        get => owner.Member(index)?.X ?? 0;
        set => owner.EditMember(index, "column", m => m.X = (int)value);
    }

    public decimal Y
    {
        get => owner.Member(index)?.Y ?? 0;
        set => owner.EditMember(index, "row", m => m.Y = (int)value);
    }

    public RelayCommand RemoveCommand => new(() => owner.RemoveMember(index));
}
