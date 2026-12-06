// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using static System.FormattableString;

namespace RetroForge.Core.Project;

/// <summary>Checks of the battle entries of the database: skills, states, enemies and troops.</summary>
internal static class BattleValidator
{
    /// <summary>Characters of a state message (one line of the battle window).</summary>
    public const int MaxMessageLength = 40;

    public static void CheckSkill(DatabaseData db, int id, Skill skill, List<DatabaseProblem> problems)
    {
        var where = Invariant($"Database, skill {id} ({skill.Name})");
        void Error(string message) => problems.Add(new DatabaseProblem($"{where}: {message}."));
        void Warning(string message) => problems.Add(new DatabaseProblem($"{where}: {message}.", IsWarning: true));

        DatabaseValidator.CheckName(skill.Name, Error);
        CheckDescription(skill.Description, Error);
        if (skill.MpCost is < 0 or > Skill.MaxCost)
        {
            Error(Invariant($"the MP cost {skill.MpCost} is outside 0-{Skill.MaxCost}"));
        }
        if (skill.Kind is SkillKind.Damage or SkillKind.Recovery)
        {
            if (skill.Power is < 0 or > Skill.MaxPower)
            {
                Error(Invariant($"the power {skill.Power} is outside 0-{Skill.MaxPower}"));
            }
            if (skill.AttackInfluence is < 0 or > Skill.MaxInfluence || skill.MindInfluence is < 0 or > Skill.MaxInfluence)
            {
                Error(Invariant($"the Attack and Mind influences ({skill.AttackInfluence}, {skill.MindInfluence}) must be within 0-{Skill.MaxInfluence}"));
            }
            if (skill.Variance is < 0 or > Skill.MaxVariance)
            {
                Error(Invariant($"the variance {skill.Variance} is outside 0-{Skill.MaxVariance}"));
            }
            if (skill.Power == 0 && skill.AttackInfluence == 0 && skill.MindInfluence == 0)
            {
                Warning(skill.Kind == SkillKind.Damage ? "it does no damage (power and influences are 0)" : "it restores nothing (power and influences are 0)");
            }
        }
        if (skill.Kind == SkillKind.Damage && skill.Use != SkillUse.Battle)
        {
            Error("a damage skill can only be used in battle");
        }
        if (skill.Use != SkillUse.Battle && skill.Target is SkillTarget.Enemy or SkillTarget.AllEnemies)
        {
            Error("a skill used in the menu needs an ally, all allies or the user as its target");
        }
        if (skill.HitRate is < 0 or > 100)
        {
            Error(Invariant($"the hit rate {skill.HitRate} % is outside 0-100 %"));
        }
        foreach (var (list, verb) in new[] { (skill.AddStates, "adds"), (skill.RemoveStates, "removes") })
        {
            foreach (var state in (list ?? []).Where(s => db.State(s) is null))
            {
                Error(Invariant($"{verb} state {state}, which does not exist"));
            }
        }
        if (skill.Kind == SkillKind.States && (skill.AddStates?.Count ?? 0) + (skill.RemoveStates?.Count ?? 0) == 0)
        {
            Warning("it adds and removes no states");
        }
        if (skill.Kind == SkillKind.Switch && skill.Switch is < 1 or > SystemData.MaxSwitches)
        {
            Error(Invariant($"a switch skill needs a switch (1-{SystemData.MaxSwitches})"));
        }
        if (skill.Animation != 0 && db.Animation(skill.Animation) is null)
        {
            Error(Invariant($"animation {skill.Animation} does not exist"));
        }
    }

    /// <summary>How far a cell's middle may be from the animation's middle (the engine keeps offsets in signed bytes).</summary>
    public const int MaxOffset = 112;

    /// <summary>
    /// An animation: its sheet (a grid of 32 × 32 cells, at most 16), the speed, the frames (each
    /// cell of the sheet, at most 8 crossing any line: the PPU shows 34 sprite tiles per line) and
    /// the timings.
    /// </summary>
    public static void CheckAnimation(int id, BattleAnimation animation, Func<string, (int Width, int Height)?>? imageSize,
        List<DatabaseProblem> problems)
    {
        var where = Invariant($"Database, animation {id} ({animation.Name})");
        void Error(string message) => problems.Add(new DatabaseProblem($"{where}: {message}."));

        DatabaseValidator.CheckName(animation.Name, Error);
        var cells = BattleAnimation.MaxCells;
        if (animation.Sheet is not { Length: > 0 } sheet)
        {
            Error("it has no sheet of cells");
        }
        else if (imageSize?.Invoke(sheet) is { } size)
        {
            if (size.Width % BattleAnimation.CellSize != 0 || size.Height % BattleAnimation.CellSize != 0)
            {
                Error(Invariant($"the sheet {sheet} is {size.Width}×{size.Height} pixels; it must be a grid of {BattleAnimation.CellSize}×{BattleAnimation.CellSize} cells"));
            }
            cells = size.Width / BattleAnimation.CellSize * (size.Height / BattleAnimation.CellSize);
            if (cells > BattleAnimation.MaxCells)
            {
                Error(Invariant($"the sheet {sheet} has {cells} cells; at most {BattleAnimation.MaxCells} fit into the sprite memory"));
            }
        }
        if (animation.Speed is < 1 or > BattleAnimation.MaxSpeed)
        {
            Error(Invariant($"the speed {animation.Speed} is outside 1-{BattleAnimation.MaxSpeed} frames"));
        }
        if (animation.Frames.Count is < 1 or > BattleAnimation.MaxFrames)
        {
            Error(Invariant($"it has {animation.Frames.Count} frames; it needs 1-{BattleAnimation.MaxFrames}"));
        }
        for (var f = 0; f < animation.Frames.Count; f++)
        {
            var frame = animation.Frames[f];
            if (frame.Cells.Count > BattleAnimation.MaxCellsPerFrame)
            {
                Error(Invariant($"frame {f + 1} shows {frame.Cells.Count} cells; at most {BattleAnimation.MaxCellsPerFrame}"));
            }
            foreach (var cell in frame.Cells.Where(c => c.Cell < 0 || c.Cell >= Math.Min(cells, BattleAnimation.MaxCells)))
            {
                Error(Invariant($"frame {f + 1} shows cell {cell.Cell}, which the sheet does not have"));
            }
            foreach (var cell in frame.Cells.Where(c => c.X is < -MaxOffset or > MaxOffset || c.Y is < -MaxOffset or > MaxOffset))
            {
                Error(Invariant($"frame {f + 1}: the cell at ({cell.X}, {cell.Y}) is farther than {MaxOffset} pixels from the middle"));
            }
            if (BattleAnimation.BusiestLine(frame) is var (line, count) && count > BattleAnimation.MaxCellsPerLine)
            {
                Error(Invariant($"frame {f + 1}: {count} cells cross the line {line} pixels from the middle; the PPU shows at most {BattleAnimation.MaxCellsPerLine} there (34 sprite tiles per line), the others would flicker or vanish"));
            }
        }
        if (animation.Timings.Count > BattleAnimation.MaxTimings)
        {
            Error(Invariant($"it has {animation.Timings.Count} timings; at most {BattleAnimation.MaxTimings}"));
        }
        foreach (var timing in animation.Timings)
        {
            if (timing.Frame < 0 || timing.Frame >= animation.Frames.Count)
            {
                Error(Invariant($"a timing is at frame {timing.Frame + 1}, which does not exist"));
            }
            if (timing.Red is < 0 or > 31 || timing.Green is < 0 or > 31 || timing.Blue is < 0 or > 31)
            {
                Error(Invariant($"the flash color ({timing.Red}, {timing.Green}, {timing.Blue}) must be within 0-31 each"));
            }
            if (timing.Duration is < 1 or > AnimationTiming.MaxFlashFrames)
            {
                Error(Invariant($"a flash takes {timing.Duration} frames; it needs 1-{AnimationTiming.MaxFlashFrames}"));
            }
        }
    }

    public static void CheckState(DatabaseData db, int id, State state, List<DatabaseProblem> problems)
    {
        var where = Invariant($"Database, state {id} ({state.Name})");
        void Error(string message) => problems.Add(new DatabaseProblem($"{where}: {message}."));
        void Warning(string message) => problems.Add(new DatabaseProblem($"{where}: {message}.", IsWarning: true));

        DatabaseValidator.CheckName(state.Name, Error);
        if (state.Priority is < 0 or > State.MaxPriority)
        {
            Error(Invariant($"the priority {state.Priority} is outside 0-{State.MaxPriority}"));
        }
        foreach (var parameter in new[] { Parameter.Attack, Parameter.Defense, Parameter.Mind, Parameter.Agility })
        {
            if (state.Percent(parameter) is < 0 or > State.MaxPercent)
            {
                Error(Invariant($"{db.Terms[parameter]} {state.Percent(parameter)} % is outside 0-{State.MaxPercent} %"));
            }
        }
        if (state.HpPerTurn is < -100 or > 100 || state.HpOnMap is < -100 or > 100)
        {
            Error(Invariant($"the HP changes ({state.HpPerTurn} % per turn, {state.HpOnMap} % on the map) must be within -100..100 %"));
        }
        if (state.Steps is < 0 or > State.MaxSteps)
        {
            Error(Invariant($"the steps {state.Steps} are outside 0-{State.MaxSteps}"));
        }
        else if (state.HpOnMap != 0 && state.Steps == 0)
        {
            Warning("the HP change on the map needs a number of steps");
        }
        if (state.RecoveryTurns is < 0 or > State.MaxTurns)
        {
            Error(Invariant($"the recovery turns {state.RecoveryTurns} are outside 0-{State.MaxTurns}"));
        }
        if (state.RecoveryChance is < 0 or > 100 || state.DamageRecovery is < 0 or > 100)
        {
            Error(Invariant($"the recovery chances ({state.RecoveryChance} % per turn, {state.DamageRecovery} % on a hit) must be within 0-100 %"));
        }
        foreach (var (text, label) in new[] { (state.ActorMessage, "actor message"), (state.EnemyMessage, "enemy message"), (state.RecoveredMessage, "recovery message") })
        {
            if (text.Length > MaxMessageLength)
            {
                Error(Invariant($"the {label} has {text.Length} characters; at most {MaxMessageLength} fit on one line"));
            }
            foreach (var unknown in DatabaseValidator.Placeholders(text).Where(p => p != "name").Distinct())
            {
                Error($"the {label} contains {{{unknown}}}; it may use {{name}}");
            }
        }
    }

    public static void CheckEnemy(DatabaseData db, int id, Enemy enemy, Func<string, bool>? fileExists,
        Func<string, (int Width, int Height)?>? imageSize, List<DatabaseProblem> problems)
    {
        var where = Invariant($"Database, enemy {id} ({enemy.Name})");
        void Error(string message) => problems.Add(new DatabaseProblem($"{where}: {message}."));
        void Warning(string message) => problems.Add(new DatabaseProblem($"{where}: {message}.", IsWarning: true));

        DatabaseValidator.CheckName(enemy.Name, Error);
        if (enemy.Battler is not { Length: > 0 } battler)
        {
            Error("it has no battler picture");
        }
        else if (fileExists is not null && !fileExists(battler))
        {
            Error($"battler picture not found: {battler}");
        }
        else if (imageSize?.Invoke(battler) is var (width, height))
        {
            if (width % 8 != 0 || height % 8 != 0 || width > Enemy.MaxBattlerWidth || height > Enemy.MaxBattlerHeight)
            {
                Error(Invariant($"the battler picture is {width}×{height} pixels; it must be at most {Enemy.MaxBattlerWidth}×{Enemy.MaxBattlerHeight} with sides in multiples of 8"));
            }
        }
        if (enemy.Hp is < 1 or > Enemy.MaxHp || enemy.Mp is < 0 or > Enemy.MaxMp)
        {
            Error(Invariant($"{db.Terms.MaxHp} {enemy.Hp} and {db.Terms.MaxMp} {enemy.Mp} must be within 1-{Enemy.MaxHp} and 0-{Enemy.MaxMp}"));
        }
        foreach (var parameter in new[] { Parameter.Attack, Parameter.Defense, Parameter.Mind, Parameter.Agility })
        {
            if (enemy.ValueOf(parameter) is < 0 or > Enemy.MaxParameter)
            {
                Error(Invariant($"{db.Terms[parameter]} {enemy.ValueOf(parameter)} is outside 0-{Enemy.MaxParameter}"));
            }
        }
        if (enemy.CriticalRate is < 0 or > 100)
        {
            Error(Invariant($"the critical hit chance {enemy.CriticalRate} % is outside 0-100 %"));
        }
        if (enemy.Exp is < 0 or > Enemy.MaxReward || enemy.Gold is < 0 or > Enemy.MaxReward)
        {
            Error(Invariant($"the rewards ({enemy.Exp} {db.Terms.Exp}, {enemy.Gold} {db.Terms.Currency}) must be within 0-{Enemy.MaxReward:N0}"));
        }
        if (enemy.DropItem != 0 && db.Item(enemy.DropItem) is null)
        {
            Error(Invariant($"it drops item {enemy.DropItem}, which does not exist"));
        }
        if (enemy.DropChance is < 0 or > 100)
        {
            Error(Invariant($"the drop chance {enemy.DropChance} % is outside 0-100 %"));
        }
        if (enemy.Actions.Count > Enemy.MaxActions)
        {
            Error(Invariant($"it has {enemy.Actions.Count} actions; at most {Enemy.MaxActions} are supported"));
        }
        if (enemy.Actions.Count == 0)
        {
            Warning("it has no actions and only waits");
        }
        for (var i = 0; i < enemy.Actions.Count; i++)
        {
            CheckAction(db, i + 1, enemy.Actions[i], Error);
        }
    }

    private static void CheckAction(DatabaseData db, int number, EnemyAction action, Action<string> error)
    {
        var what = Invariant($"action {number}");
        if (action.Kind == EnemyActionKind.Skill && db.Skill(action.Skill) is null)
        {
            error(Invariant($"{what} uses skill {action.Skill}, which does not exist"));
        }
        if (action.Rating is < 1 or > EnemyAction.MaxRating)
        {
            error(Invariant($"{what} has the rating {action.Rating}; it must be within 1-{EnemyAction.MaxRating}"));
        }
        switch (action.Condition)
        {
            case EnemyActionCondition.Turns when action.ConditionA is < 1 or > 999 || action.ConditionB is < 0 or > 999:
                error(Invariant($"{what}: turn {action.ConditionA} and every {action.ConditionB} turns must be within 1-999 and 0-999"));
                break;
            case EnemyActionCondition.HpBelow when action.ConditionA is < 1 or > 100:
                error(Invariant($"{what}: HP at most {action.ConditionA} % must be within 1-100 %"));
                break;
            case EnemyActionCondition.Switch when action.ConditionA is < 1 or > SystemData.MaxSwitches:
                error(Invariant($"{what} needs a switch (1-{SystemData.MaxSwitches})"));
                break;
        }
    }

    public static void CheckTroop(DatabaseData db, int id, Troop troop, Func<string, (int Width, int Height)?>? imageSize,
        List<DatabaseProblem> problems)
    {
        var where = Invariant($"Database, troop {id} ({troop.Name})");
        void Error(string message) => problems.Add(new DatabaseProblem($"{where}: {message}."));

        DatabaseValidator.CheckName(troop.Name, Error);
        if (troop.Members.Count == 0)
        {
            Error("it has no enemies");
        }
        if (troop.Members.Count > Troop.MaxMembers)
        {
            Error(Invariant($"it has {troop.Members.Count} enemies; at most {Troop.MaxMembers} are supported"));
        }
        var boxes = new List<(int Member, string Name, int X, int Y, int W, int H)>();
        for (var i = 0; i < troop.Members.Count; i++)
        {
            var member = troop.Members[i];
            if (db.Enemy(member.Enemy) is not { } enemy)
            {
                Error(Invariant($"member {i + 1} is enemy {member.Enemy}, which does not exist"));
                continue;
            }
            var (columns, rows) = enemy.Battler is { Length: > 0 } battler && imageSize?.Invoke(battler) is var (w, h) ? (w / 8, h / 8) : (1, 1);
            if (member.X < 0 || member.Y < 0 || member.X + columns > Troop.AreaColumns || member.Y + rows > Troop.AreaRows)
            {
                Error(Invariant($"{enemy.Name} (member {i + 1}) at cell ({member.X}, {member.Y}) does not fit into the battle area of {Troop.AreaColumns}×{Troop.AreaRows} cells"));
            }
            foreach (var other in boxes.Where(b => member.X < b.X + b.W && b.X < member.X + columns && member.Y < b.Y + b.H && b.Y < member.Y + rows))
            {
                Error(Invariant($"{enemy.Name} (member {i + 1}) overlaps {other.Name} (member {other.Member}); enemies need cells of their own"));
            }
            boxes.Add((i + 1, enemy.Name, member.X, member.Y, columns, rows));
        }
        var pages = troop.Pages ?? [];
        if (pages.Count > TroopPage.MaxPages)
        {
            Error(Invariant($"it has {pages.Count} battle event pages; at most {TroopPage.MaxPages} are supported"));
        }
        for (var i = 0; i < pages.Count; i++)
        {
            CheckPage(db, troop, i + 1, pages[i], message => Error(Invariant($"battle event page {i + 1}: {message}")));
        }
    }

    /// <summary>A battle event page: its conditions and its commands (only those a battle can run).</summary>
    private static void CheckPage(DatabaseData db, Troop troop, int number, TroopPage page, Action<string> error)
    {
        if (page.TurnA is < 0 or > TroopPage.MaxTurn || page.TurnB is < 0 or > TroopPage.MaxTurn)
        {
            error(Invariant($"turn {page.TurnA} and every {page.TurnB} turns must be within 0-{TroopPage.MaxTurn}"));
        }
        else if (page.TurnA == 0 && page.TurnB > 0)
        {
            error("\"every n turns\" needs a first turn");
        }
        if (page.EnemySlot < 0 || page.EnemySlot > troop.Members.Count)
        {
            error(Invariant($"the HP condition names enemy {page.EnemySlot}; the troop has {troop.Members.Count}"));
        }
        else if (page.EnemySlot > 0 && page.EnemyHpPercent is < 0 or > 100)
        {
            error(Invariant($"the HP condition {page.EnemyHpPercent} % is outside 0-100 %"));
        }
        if (page.Switch is < 0 or > SystemData.MaxSwitches)
        {
            error(Invariant($"the condition names switch {page.Switch}, which does not exist (1-{SystemData.MaxSwitches})"));
        }
        for (var c = 0; c < page.Commands.Count; c++)
        {
            var at = Invariant($"command {c + 1}");
            switch (page.Commands[c])
            {
                case Comment or ShowText or EndBattle:
                    break;
                case SetSwitch set when set.Id is < 1 or > SystemData.MaxSwitches:
                    error(Invariant($"{at}: switch {set.Id} does not exist (1-{SystemData.MaxSwitches})"));
                    break;
                case SetSwitch:
                    break;
                case SetVariable set:
                    if (set.Id is < 1 or > SystemData.MaxVariables)
                    {
                        error(Invariant($"{at}: variable {set.Id} does not exist (1-{SystemData.MaxVariables})"));
                    }
                    if (set.Operation is not (VariableOperation.Set or VariableOperation.Add or VariableOperation.Subtract))
                    {
                        error($"{at}: a battle can set, add and subtract; {set.Operation.ToString().ToLowerInvariant()} is not possible");
                    }
                    CheckBattleOperand(set.Operand, at, error);
                    break;
                case ChangeBattlerHp hp:
                    CheckBattler(troop, hp.Side, hp.Slot, at, error);
                    if (hp.Amount is < 1 or > ChangeBattlerHp.MaxAmount)
                    {
                        error(Invariant($"{at}: {hp.Amount} HP is outside 1-{ChangeBattlerHp.MaxAmount}"));
                    }
                    break;
                case ChangeBattlerState state:
                    CheckBattler(troop, state.Side, state.Slot, at, error);
                    if (state.State < 1 || state.State > Math.Min(db.States.Count, MaxBattleStates))
                    {
                        error(Invariant($"{at}: state {state.State} does not exist"));
                    }
                    break;
                case var other:
                    error($"{at}: {Words(other.GetType().Name)} cannot run in a battle");
                    break;
            }
        }
    }

    /// <summary>States a battler can have (the engine keeps them as bits of a double word).</summary>
    public const int MaxBattleStates = 32;

    private static void CheckBattleOperand(Operand operand, string at, Action<string> error)
    {
        switch (operand.Kind)
        {
            case OperandKind.Constant when operand.Value is < short.MinValue or > short.MaxValue:
                error(Invariant($"{at}: {operand.Value} is outside -32768..32767 (variables are 16-bit)"));
                break;
            case OperandKind.Variable when operand.Value is < 1 or > SystemData.MaxVariables:
                error(Invariant($"{at}: variable {operand.Value} does not exist (1-{SystemData.MaxVariables})"));
                break;
            case OperandKind.Random when operand.Value > operand.Max || operand.Value < short.MinValue || operand.Max > short.MaxValue:
                error(Invariant($"{at}: a random number from {operand.Value} to {operand.Max} needs a minimum at most the maximum, both within -32768..32767"));
                break;
            case OperandKind.Constant or OperandKind.Variable or OperandKind.Random:
                break;
            default:
                error($"{at}: a battle can use a number, a variable or a random number, not {Words(operand.Kind.ToString())}");
                break;
        }
    }

    private static void CheckBattler(Troop troop, BattlerSide side, int slot, string at, Action<string> error)
    {
        var count = side == BattlerSide.Party ? DatabaseData.MaxPartySize : troop.Members.Count;
        if (slot < 0 || slot > count)
        {
            error(side == BattlerSide.Party
                ? Invariant($"{at}: party member {slot} does not exist (1-{count}, 0 = the whole party)")
                : Invariant($"{at}: enemy {slot} does not exist (1-{count}, 0 = all enemies)"));
        }
    }

    /// <summary>"ShowChoices" → "show choices".</summary>
    private static string Words(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? " " + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    private static void CheckDescription(string description, Action<string> error)
    {
        if (description.Length > DatabaseValidator.MaxDescriptionLength)
        {
            error(Invariant($"the description has {description.Length} characters; at most {DatabaseValidator.MaxDescriptionLength} fit on one line"));
        }
        if (description.Contains('\n'))
        {
            error("the description must be one line");
        }
    }
}
