// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Menus;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>
/// The battle rules: the reference the engine's battles are checked against, action by action and
/// with the same random numbers. Integer arithmetic throughout; every division truncates, every
/// product fits 32 bits.
/// <list type="bullet">
/// <item><b>Turn</b>: an escape attempt if the party chose it (on failure the actors lose the turn);
/// defenders defend at once; every enemy that can act picks its action (troop order); every battler
/// with an action draws its speed, actors first; actions run by speed (ties: lower index first);
/// at the end of the turn states change HP and may wear off (actors, then enemies).</item>
/// <item><b>Speed</b>: Agility + a number below Agility / 4 + 1.</item>
/// <item><b>Attack</b>: hits with 90 % + (user's − target's Agility) / 4, within 50-100 %; a
/// critical hit (the user's chance) doubles the damage; damage = Attack / 2 − Defense / 4 (at least
/// 0) varied by ±20 %, doubled for a critical hit, halved for a defender, at least 1.</item>
/// <item><b>Skill</b>: costs its MP; per target it hits with its hit rate; amount = power + Attack ×
/// Attack influence / 20 + Mind × Mind influence / 40, for damage less the target's Defense ×
/// Attack influence / 40 + Mind × Mind influence / 80 (at least 0), varied by 5 % per variance
/// step; damage is halved for a defender; then the states are added and removed.</item>
/// <item><b>Variance</b> of an amount by s %: v = amount × s / 100; amount − v + a number below 2v + 1.</item>
/// <item><b>Item</b>: medicine restores its HP and MP (fixed + percent of the maximum); it is used up.</item>
/// <item><b>States</b>: parameters in percent; HP change per turn in percent of Max HP (at least 1;
/// damage leaves at least 1 HP); after its recovery turns a chance per turn to wear off; a chance to
/// end when hit; falling clears all states.</item>
/// <item><b>Enemies</b> pick among the actions whose condition holds (skills only with enough MP), by
/// rating: a number below the sum of the ratings; single targets are drawn among the present ones
/// when the action runs. A chosen target that is gone is replaced by the first present one.</item>
/// <item><b>Escape</b>: party Agility × 100 / (party + enemy Agility) %, averages of those present,
/// + 15 % per failed attempt.</item>
/// <item><b>Victory</b>: the EXP and gold of the defeated enemies (not those that ran away), every drop
/// with its chance (troop order); EXP to every actor still standing; fallen actors get 1 HP back
/// and states that end after battle are removed.</item>
/// <item><b>Battle events</b> (<see cref="StartTurn"/>): at the start of every turn each of the
/// troop's pages whose conditions hold (turn A or every B turns after it; the enemy present with
/// HP × 100 at most Max HP × percent; the switch on) runs its commands in page order: text,
/// switches, variables (16 bits; a random number is the minimum + a number below max − min + 1),
/// HP (recovery or damage like an action's, on the present targets in index order) and states
/// (with their messages), the end of the battle (an escape without its message). After a page the
/// battle may be over.</item>
/// </list>
/// </summary>
public sealed class BattleModel
{
    /// <summary>Battler index of the troop's first enemy.</summary>
    public const int FirstEnemy = 4;
    public const int MaxDamage = 9999;
    public const int EscapeStep = 15;

    private readonly GameState _state;
    private readonly DatabaseData _db;
    private readonly IBattleRandom _random;
    private readonly List<Battler> _actors = [];
    private readonly List<Battler> _enemies = [];
    private readonly List<TroopPage> _pages;
    private int _started;

    public BattleModel(GameState state, int troopId, IBattleRandom random, IEnumerable<int>? switches = null,
        IReadOnlyDictionary<int, int>? variables = null)
    {
        (_state, _db, _random) = (state, state.Database, random);
        Switches = [.. switches ?? []];
        Variables = variables is null ? [] : new Dictionary<int, int>(variables);
        var troop = _db.Troop(troopId) ?? throw new ArgumentOutOfRangeException(nameof(troopId));
        _pages = [.. (troop.Pages ?? []).Take(TroopPage.MaxPages)];
        for (var slot = 0; slot < state.Party.Count; slot++)
        {
            var id = state.Party[slot];
            var a = state.Actor(id);
            var record = _db.Actors[id - 1];
            var battler = new Battler(_db, slot, isActor: true, id, record.Name, a.Hp, a.Mp, state.MaxHp(id), state.MaxMp(id),
                [state.Parameter(id, Parameter.Attack), state.Parameter(id, Parameter.Defense), state.Parameter(id, Parameter.Mind),
                 state.Parameter(id, Parameter.Agility)], record.CriticalRate);
            foreach (var stateId in a.States)
            {
                battler.AddState(stateId);
            }
            _actors.Add(battler);
        }
        var letters = new Dictionary<int, int>();
        for (var i = 0; i < troop.Members.Count; i++)
        {
            var enemyId = troop.Members[i].Enemy;
            var enemy = _db.Enemy(enemyId) ?? throw new InvalidOperationException($"troop {troopId}: enemy {enemyId} does not exist");
            var name = enemy.Name;
            if (troop.Members.Count(m => m.Enemy == enemyId) > 1)         // "Slime A", "Slime B", ...
            {
                letters[enemyId] = letters.GetValueOrDefault(enemyId) + 1;
                name += " " + (char)('A' + letters[enemyId] - 1);
            }
            _enemies.Add(new Battler(_db, FirstEnemy + i, isActor: false, enemyId, name, enemy.Hp, enemy.Mp, enemy.Hp, enemy.Mp,
                [enemy.Attack, enemy.Defense, enemy.Mind, enemy.Agility], enemy.CriticalRate));
        }
    }

    public IReadOnlyList<Battler> Actors => _actors;

    public IReadOnlyList<Battler> Enemies => _enemies;

    public Battler this[int index] => index < FirstEnemy ? _actors[index] : _enemies[index - FirstEnemy];

    /// <summary>The turn being played or next (from 1).</summary>
    public int Turn { get; private set; } = 1;

    public BattleOutcome Outcome { get; private set; }

    public int FailedEscapes { get; private set; }

    public List<BattleEvent> Events { get; } = [];

    /// <summary>Where each turn's end began in <see cref="Events"/> (its state messages name the battler itself as the user).</summary>
    public List<int> TurnEnds { get; } = [];

    /// <summary>Called after every action and after the end of a turn (the engine's Battle_Snapshot).</summary>
    public Action<BattleModel>? AfterAction { get; set; }

    public IEnumerable<Battler> All => _actors.Concat(_enemies);

    /// <summary>The switches that are on (enemy actions and battle events read them, both set them).</summary>
    public HashSet<int> Switches { get; }

    /// <summary>Variables battle events changed or read (16-bit values; missing ones are 0).</summary>
    public Dictionary<int, int> Variables { get; }

    public int Variable(int id) => Variables.GetValueOrDefault(id);

    /// <summary>The enemies appear.</summary>
    public void Start()
    {
        foreach (var enemy in _enemies)
        {
            Events.Add(new Appears(enemy.Index));
        }
    }

    /// <summary>
    /// Plays one turn. <paramref name="commands"/> holds one command per actor (party order); actors
    /// that are down or cannot act are skipped, so their entries may be null.
    /// </summary>
    public void PlayTurn(IReadOnlyList<ActorCommand?> commands, bool escape = false)
    {
        StartTurn();
        if (Outcome != BattleOutcome.None)
        {
            throw new InvalidOperationException("The battle is over.");
        }
        var plans = new Dictionary<Battler, object>();
        if (escape)
        {
            if (TryEscape())
            {
                return;
            }
        }
        else
        {
            foreach (var actor in _actors.Where(a => a.Present && !a.Restricted))
            {
                var command = commands[actor.Index] ?? throw new ArgumentException($"{actor.Name} needs a command.", nameof(commands));
                plans[actor] = command;
                actor.Defending |= command.Kind == ActorCommandKind.Defend;
            }
        }
        foreach (var enemy in _enemies.Where(e => e.Present && !e.Restricted))
        {
            var action = ChooseAction(enemy);
            plans[enemy] = action;
            enemy.Defending |= action.Kind == EnemyActionKind.Defend;
        }

        var order = plans.Keys.Select(b => (Battler: b, Speed: Speed(b))).ToList()
            .OrderByDescending(e => e.Speed).ThenBy(e => e.Battler.Index).Select(e => e.Battler).ToList();
        foreach (var battler in order)
        {
            if (Outcome != BattleOutcome.None)
            {
                break;
            }
            if (!battler.Present || battler.Restricted)
            {
                continue;
            }
            if (plans[battler] is ActorCommand command)
            {
                Act(battler, command);
            }
            else
            {
                Act(battler, (EnemyAction)plans[battler]);
            }
            CheckEnd();
            AfterAction?.Invoke(this);
        }
        if (Outcome == BattleOutcome.None)
        {
            TurnEnds.Add(Events.Count);
            EndOfTurn();
            CheckEnd();
            AfterAction?.Invoke(this);
        }
        foreach (var battler in All)
        {
            battler.Defending = false;
        }
        Turn++;
    }

    // --- battle events ------------------------------------------------------------------------

    /// <summary>
    /// The battle event pages of this turn (once; <see cref="PlayTurn"/> calls it if needed): before
    /// the party chooses, so the battle may be over afterwards.
    /// </summary>
    public void StartTurn()
    {
        if (Outcome != BattleOutcome.None || _started == Turn)
        {
            return;
        }
        _started = Turn;
        for (var p = 0; p < _pages.Count; p++)
        {
            if (!Holds(_pages[p]))
            {
                continue;
            }
            Events.Add(new PageRuns(p + 1));
            RunPage(_pages[p]);
            if (Outcome == BattleOutcome.None)
            {
                CheckEnd();
            }
            AfterAction?.Invoke(this);
            if (Outcome != BattleOutcome.None)
            {
                return;
            }
        }
    }

    private bool Holds(TroopPage page)
    {
        if (page.TurnA > 0 && Turn != page.TurnA &&
            !(page.TurnB > 0 && Turn > page.TurnA && (Turn - page.TurnA) % page.TurnB == 0))
        {
            return false;
        }
        if (page.EnemySlot > 0 && (page.EnemySlot > _enemies.Count || _enemies[page.EnemySlot - 1] is not { Present: true } enemy ||
            (long)enemy.Hp * 100 > (long)enemy.MaxHp * page.EnemyHpPercent))
        {
            return false;
        }
        return page.Switch == 0 || Switches.Contains(page.Switch);
    }

    private void RunPage(TroopPage page)
    {
        foreach (var command in page.Commands)
        {
            if (Outcome != BattleOutcome.None)
            {
                return;
            }
            switch (command)
            {
                case ShowText text:
                    Events.Add(new Says(text.Text));
                    break;
                case SetSwitch set when set.Value == SwitchValue.On || (set.Value == SwitchValue.Toggle && !Switches.Contains(set.Id)):
                    Switches.Add(set.Id);
                    break;
                case SetSwitch set:
                    Switches.Remove(set.Id);
                    break;
                case SetVariable set:
                {
                    var operand = set.Operand;
                    var value = operand.Kind switch
                    {
                        OperandKind.Variable => Variable(operand.Value),
                        OperandKind.Random => operand.Value + _random.Below((ushort)(operand.Max - operand.Value + 1)),
                        _ => operand.Value,
                    };
                    var old = Variable(set.Id);
                    Variables[set.Id] = (short)(set.Operation switch
                    {
                        VariableOperation.Add => old + value,
                        VariableOperation.Subtract => old - value,
                        _ => value,
                    });
                    break;
                }
                case ChangeBattlerHp hp:
                    foreach (var target in Targets(hp.Side, hp.Slot))
                    {
                        if (hp.Operation == ChangeOperation.Add)
                        {
                            Restore(target, SkillStat.Hp, hp.Amount);
                        }
                        else
                        {
                            Damage(target, hp.Amount);
                        }
                    }
                    break;
                case ChangeBattlerState state:
                    foreach (var target in Targets(state.Side, state.Slot))
                    {
                        ChangeStates(target, state.Operation == ChangeOperation.Add ? [state.State] : null,
                            state.Operation == ChangeOperation.Remove ? [state.State] : null);
                    }
                    break;
                case EndBattle:
                    Outcome = BattleOutcome.Escaped;
                    break;
            }
        }
    }

    /// <summary>The present battlers of a side's slot (0 = all), in index order, checked one after the other.</summary>
    private IEnumerable<Battler> Targets(BattlerSide side, int slot)
    {
        var (list, from, to) = side == BattlerSide.Party
            ? (_actors, slot == 0 ? 0 : slot - 1, slot == 0 ? _actors.Count : slot)
            : (_enemies, slot == 0 ? 0 : slot - 1, slot == 0 ? _enemies.Count : slot);
        for (var i = from; i < to && i < list.Count; i++)
        {
            if (list[i].Present)
            {
                yield return list[i];
            }
        }
    }

    private int Speed(Battler battler)
    {
        var agility = battler.Value(Parameter.Agility);
        return agility + _random.Below(agility / 4 + 1);
    }

    private bool TryEscape()
    {
        static int Average(IEnumerable<Battler> list)
        {
            var present = list.Where(b => b.Present).ToList();
            return present.Count == 0 ? 0 : present.Sum(b => b.Value(Parameter.Agility)) / present.Count;
        }
        var (party, enemies) = (Average(_actors), Average(_enemies));
        var chance = party + enemies == 0 ? 50 : party * 100 / (party + enemies);
        chance = Math.Clamp(chance + EscapeStep * FailedEscapes, 0, 100);
        if (_random.Chance(chance))
        {
            Events.Add(new PartyEscaped());
            Outcome = BattleOutcome.Escaped;
            return true;
        }
        FailedEscapes++;
        Events.Add(new EscapeFailed());
        return false;
    }

    // --- enemy decisions ----------------------------------------------------------------------

    /// <summary>The action an enemy picks this turn (Wait if none is possible).</summary>
    internal EnemyAction ChooseAction(Battler enemy)
    {
        var record = _db.Enemy(enemy.Id)!;
        var possible = record.Actions.Where(a => Possible(enemy, a)).ToList();
        if (possible.Count == 0)
        {
            return new EnemyAction { Kind = EnemyActionKind.Wait };
        }
        if (possible.Count == 1)
        {
            return possible[0];
        }
        var pick = _random.Below(possible.Sum(a => a.Rating));
        foreach (var action in possible)
        {
            if (pick < action.Rating)
            {
                return action;
            }
            pick -= action.Rating;
        }
        return possible[^1];
    }

    private bool Possible(Battler enemy, EnemyAction action)
    {
        if (action.Kind == EnemyActionKind.Skill && (_db.Skill(action.Skill) is not { } skill || enemy.Mp < skill.MpCost))
        {
            return false;
        }
        return action.Condition switch
        {
            EnemyActionCondition.Turns => Turn == action.ConditionA
                || (action.ConditionB > 0 && Turn > action.ConditionA && (Turn - action.ConditionA) % action.ConditionB == 0),
            EnemyActionCondition.HpBelow => enemy.Hp * 100 <= enemy.MaxHp * action.ConditionA,
            EnemyActionCondition.Switch => Switches.Contains(action.ConditionA),
            _ => true,
        };
    }

    // --- actions ------------------------------------------------------------------------------

    private void Act(Battler actor, ActorCommand command)
    {
        switch (command.Kind)
        {
            case ActorCommandKind.Attack:
                Events.Add(new Attacks(actor.Index));
                Attack(actor, Chosen(command.Target, Opponents(actor)));
                break;
            case ActorCommandKind.Defend:
                Events.Add(new Defends(actor.Index));
                break;
            case ActorCommandKind.Skill:
                UseSkill(actor, _db.Skill(command.Skill) ?? throw new ArgumentException($"Skill {command.Skill} does not exist."),
                    command.Skill, command.Target);
                break;
            case ActorCommandKind.Item:
                UseItem(actor, command.Item, command.Target);
                break;
        }
    }

    private void Act(Battler enemy, EnemyAction action)
    {
        switch (action.Kind)
        {
            case EnemyActionKind.Attack:
                Events.Add(new Attacks(enemy.Index));
                Attack(enemy, Drawn(Opponents(enemy)));
                break;
            case EnemyActionKind.Defend:
                Events.Add(new Defends(enemy.Index));
                break;
            case EnemyActionKind.Skill:
                UseSkill(enemy, _db.Skill(action.Skill)!, action.Skill, target: -1);
                break;
            case EnemyActionKind.Escape:
                enemy.Escaped = true;
                enemy.States.Clear();
                Events.Add(new RanAway(enemy.Index));
                break;
        }
    }

    private List<Battler> Opponents(Battler battler) => [.. (battler.IsActor ? _enemies : _actors).Where(b => b.Present)];

    private List<Battler> Allies(Battler battler) => [.. (battler.IsActor ? _actors : _enemies).Where(b => b.Present)];

    /// <summary>An actor's chosen target, or the first present one if it is gone.</summary>
    private Battler? Chosen(int index, List<Battler> candidates) =>
        candidates.FirstOrDefault(b => b.Index == index) ?? candidates.FirstOrDefault();

    /// <summary>An enemy's target: drawn among the present candidates.</summary>
    private Battler? Drawn(List<Battler> candidates) => candidates.Count == 0 ? null : candidates[_random.Below(candidates.Count)];

    private void Attack(Battler user, Battler? target)
    {
        if (target is null)
        {
            return;
        }
        var difference = user.Value(Parameter.Agility) - target.Value(Parameter.Agility);
        if (!_random.Chance(Math.Clamp(90 + difference / 4, 50, 100)))
        {
            Events.Add(new Missed(user.Index, target.Index));
            return;
        }
        var critical = _random.Chance(user.CriticalRate);
        var damage = Vary(Math.Max(0, user.Value(Parameter.Attack) / 2 - target.Value(Parameter.Defense) / 4), 20);
        if (critical)
        {
            damage *= 2;
            Events.Add(new CriticalHit(user.Index, target.Index));
        }
        if (target.Defending)
        {
            damage /= 2;
        }
        Damage(target, Math.Clamp(damage, 1, MaxDamage));
    }

    /// <summary>An amount varied by ±<paramref name="percent"/> %.</summary>
    private int Vary(int amount, int percent)
    {
        var v = (int)((long)amount * percent / 100);
        return v == 0 ? amount : amount - v + _random.Below(2 * v + 1);
    }

    private void UseSkill(Battler user, Skill skill, int skillId, int target)
    {
        Events.Add(new UsesSkill(user.Index, skillId));
        if (user.Mp < skill.MpCost)
        {
            Events.Add(new NoEffect(user.Index));
            return;
        }
        user.Mp -= skill.MpCost;
        List<Battler> targets = skill.Target switch
        {
            SkillTarget.Enemy => user.IsActor ? [.. Single(Chosen(target, Opponents(user)))] : [.. Single(Drawn(Opponents(user)))],
            SkillTarget.AllEnemies => Opponents(user),
            SkillTarget.Ally => user.IsActor ? [.. Single(Chosen(target, Allies(user)))] : [.. Single(Drawn(Allies(user)))],
            SkillTarget.AllAllies => Allies(user),
            _ => [user],
        };
        foreach (var t in targets)
        {
            if (t.Present)
            {
                ApplySkill(user, t, skill);
            }
        }
    }

    private static IEnumerable<Battler> Single(Battler? battler) => battler is null ? [] : [battler];

    private void ApplySkill(Battler user, Battler target, Skill skill)
    {
        if (skill.Kind == SkillKind.Switch)
        {
            Switches.Add(skill.Switch);
            Events.Add(new SwitchTurnedOn(skill.Switch));
            return;
        }
        if (!_random.Chance(skill.HitRate))
        {
            Events.Add(new Missed(user.Index, target.Index));
            return;
        }
        var effect = false;
        if (skill.Kind is SkillKind.Damage or SkillKind.Recovery)
        {
            var damage = skill.Kind == SkillKind.Damage;
            var amount = Vary(SkillAmount(user, target, skill, damage), skill.Variance * 5);
            if (damage)
            {
                if (target.Defending)
                {
                    amount /= 2;
                }
                amount = Math.Min(amount, MaxDamage);
                if (skill.Stat == SkillStat.Hp && amount > 0)
                {
                    Damage(target, amount);
                    effect = true;
                }
                else if (skill.Stat == SkillStat.Mp && Math.Min(amount, target.Mp) is var loss && loss > 0)
                {
                    target.Mp -= loss;
                    Events.Add(new Damaged(target.Index, loss, SkillStat.Mp));
                    effect = true;
                }
            }
            else
            {
                effect = Restore(target, skill.Stat, amount);
            }
        }
        if (target.Present)
        {
            effect |= ChangeStates(target, skill.AddStates, skill.RemoveStates);
        }
        if (!effect)
        {
            Events.Add(new NoEffect(target.Index));
        }
    }

    /// <summary>The amount of a damage or recovery skill before variance.</summary>
    internal static int SkillAmount(Battler user, Battler target, Skill skill, bool damage)
    {
        long amount = skill.Power + user.Value(Parameter.Attack) * skill.AttackInfluence / 20 + user.Value(Parameter.Mind) * skill.MindInfluence / 40;
        if (damage)
        {
            amount -= target.Value(Parameter.Defense) * skill.AttackInfluence / 40 + target.Value(Parameter.Mind) * skill.MindInfluence / 80;
        }
        return (int)Math.Clamp(amount, 0, MaxDamage);
    }

    /// <summary>Adds and removes states in id order (the engine keeps them as bit masks).</summary>
    private bool ChangeStates(Battler target, List<int>? add, List<int>? remove)
    {
        var changed = false;
        foreach (var id in (add ?? []).Distinct().Order())
        {
            if (_db.State(id) is not null && target.AddState(id))
            {
                Events.Add(new StateAdded(target.Index, id));
                changed = true;
            }
        }
        foreach (var id in (remove ?? []).Distinct().Order())
        {
            if (target.RemoveState(id))
            {
                Events.Add(new StateRemoved(target.Index, id));
                changed = true;
            }
        }
        return changed;
    }

    private bool Restore(Battler target, SkillStat stat, int amount)
    {
        var gain = stat == SkillStat.Hp ? Math.Min(amount, target.MaxHp - target.Hp) : Math.Min(amount, target.MaxMp - target.Mp);
        if (gain <= 0)
        {
            return false;
        }
        if (stat == SkillStat.Hp)
        {
            target.Hp += gain;
        }
        else
        {
            target.Mp += gain;
        }
        Events.Add(new Recovered(target.Index, gain, stat));
        return true;
    }

    private void UseItem(Battler user, int itemId, int target)
    {
        Events.Add(new UsesItem(user.Index, itemId));
        if (_db.Item(itemId) is not { Kind: ItemKind.Medicine } item || _state.Items[itemId] == 0)
        {
            Events.Add(new NoEffect(user.Index));
            return;
        }
        _state.ChangeItems(itemId, -1);
        var targets = item.Target == ItemTarget.All ? Allies(user) : [.. Single(Chosen(target, Allies(user)))];
        foreach (var t in targets)
        {
            var hp = Restore(t, SkillStat.Hp, item.Hp + (int)((long)t.MaxHp * item.HpPercent / 100));
            var mp = Restore(t, SkillStat.Mp, item.Mp + (int)((long)t.MaxMp * item.MpPercent / 100));
            if (!hp && !mp)
            {
                Events.Add(new NoEffect(t.Index));
            }
        }
    }

    /// <summary>HP damage; at 0 the battler falls and loses its states, otherwise states may end by the hit.</summary>
    private void Damage(Battler target, int amount)
    {
        target.Hp = Math.Max(0, target.Hp - amount);
        Events.Add(new Damaged(target.Index, amount));
        if (target.Down)
        {
            target.States.Clear();
            Events.Add(new Fell(target.Index));
            return;
        }
        foreach (var slot in target.States.ToList())
        {
            if (_db.State(slot.Id) is { DamageRecovery: > 0 } state && _random.Chance(state.DamageRecovery))
            {
                target.RemoveState(slot.Id);
                Events.Add(new StateRemoved(target.Index, slot.Id));
            }
        }
    }

    // --- end of turn and of the battle --------------------------------------------------------

    private void EndOfTurn()
    {
        foreach (var battler in All.Where(b => b.Present))
        {
            foreach (var slot in battler.States.ToList())
            {
                var state = _db.State(slot.Id)!;
                if (state.HpPerTurn != 0)
                {
                    var amount = Math.Max(1, (int)((long)battler.MaxHp * Math.Abs(state.HpPerTurn) / 100));
                    if (state.HpPerTurn < 0)
                    {
                        var loss = Math.Min(amount, battler.Hp - 1);         // leaves at least 1 HP
                        if (loss > 0)
                        {
                            battler.Hp -= loss;
                            Events.Add(new Damaged(battler.Index, loss));
                        }
                    }
                    else
                    {
                        Restore(battler, SkillStat.Hp, amount);
                    }
                }
                slot.Turns++;
                if (state.RecoveryTurns > 0 && slot.Turns >= state.RecoveryTurns && _random.Chance(state.RecoveryChance))
                {
                    battler.RemoveState(slot.Id);
                    Events.Add(new StateRemoved(battler.Index, slot.Id));
                }
            }
        }
    }

    private void CheckEnd()
    {
        if (_actors.All(a => a.Down))
        {
            Outcome = BattleOutcome.Defeat;
        }
        else if (_enemies.All(e => !e.Present))
        {
            Outcome = BattleOutcome.Victory;
        }
    }

    /// <summary>
    /// After the battle: the victory with its rewards and level-ups, or the defeat; the actors' HP, MP
    /// and states go back into the game state (fallen actors get 1 HP; states that end after battle
    /// are removed).
    /// </summary>
    public void Finish()
    {
        if (Outcome == BattleOutcome.Victory)
        {
            Events.Add(new Won());
            var defeated = _enemies.Where(e => e.Down).Select(e => _db.Enemy(e.Id)!).ToList();
            var (exp, gold) = (defeated.Sum(e => e.Exp), defeated.Sum(e => e.Gold));
            if (exp > 0)
            {
                Events.Add(new GainedExp(exp));
            }
            if (gold > 0)
            {
                _state.Gold = Math.Min(DatabaseData.MaxGold, _state.Gold + gold);
                Events.Add(new FoundGold(gold));
            }
            foreach (var enemy in defeated.Where(e => e.DropItem != 0 && _db.Item(e.DropItem) is not null))
            {
                if (_random.Chance(enemy.DropChance))
                {
                    _state.ChangeItems(enemy.DropItem, 1);
                    Events.Add(new FoundItem(enemy.DropItem));
                }
            }
            CopyBack();
            foreach (var actor in _actors.Where(a => !a.Down))
            {
                var level = _state.Actor(actor.Id).Level;
                if (exp > 0 && _state.ChangeExp(actor.Id, exp) > 0)
                {
                    var now = _state.Actor(actor.Id).Level;
                    Events.Add(new LevelUp(actor.Index, now));
                    foreach (var skill in _state.Learn(actor.Id, level, now))
                    {
                        Events.Add(new Learned(actor.Index, skill));
                    }
                }
            }
        }
        else
        {
            if (Outcome == BattleOutcome.Defeat)
            {
                Events.Add(new Lost());
            }
            CopyBack();
        }
    }

    private void CopyBack()
    {
        foreach (var actor in _actors)
        {
            var a = _state.Actor(actor.Id);
            (a.Hp, a.Mp) = (Math.Max(1, actor.Hp), actor.Mp);
            a.States.Clear();
            a.States.AddRange(actor.States.Select(s => s.Id).Where(id => _db.State(id) is { AfterBattle: false }));
        }
    }
}
