// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The battle rules of <see cref="BattleModel"/>, one rule per test, with scripted random numbers.</summary>
public sealed class BattleModelTests
{
    /// <summary>
    /// Random numbers from a script: Below returns the next value, Chance compares the next value
    /// (a roll of 0-99) with the percentage. Every draw is recorded as "B&lt;count&gt;" or "C&lt;percent&gt;".
    /// Draws without an open outcome take nothing, like the engine.
    /// </summary>
    private sealed class ScriptedRandom(params int[] values) : IBattleRandom
    {
        private readonly Queue<int> _values = new(values);

        public List<string> Calls { get; } = [];

        public int Below(int count)
        {
            if (count <= 1)
            {
                return 0;
            }
            Calls.Add($"B{count}");
            var value = _values.Count > 0 ? _values.Dequeue() : 0;
            Assert.InRange(value, 0, count - 1);
            return value;
        }

        public bool Chance(int percent)
        {
            if (percent >= 100 || percent <= 0)
            {
                return percent >= 100;
            }
            Calls.Add($"C{percent}");
            return (_values.Count > 0 ? _values.Dequeue() : 0) < percent;
        }
    }

    private const int Potion = 1, Fire = 1, Strike = 2, Heal = 3, Sting = 4, Drain = 5, Nap = 6, Wave = 7;
    private const int Poison = 1, Sleep = 2, Weak = 3, Guard = 4;
    private const int Slime = 1, Bat = 2, Snake = 3;

    /// <summary>
    /// Alex (Attack 40, Defense 20, Mind 30, Agility 20, 100 HP, 30 MP) and Bo (20, 10, 40, 12; 80 HP,
    /// 50 MP); skills, states, a slime (50 HP, Attack 30, Defense 8, Mind 10, Agility 20, waits), a
    /// bat (Agility 80) and a snake with several actions; troop 1 = two slimes, 2 = slime and bat,
    /// 3 = the snake.
    /// </summary>
    private static DatabaseData Db()
    {
        static ActorParameters Fixed(int hp, int mp, int atk, int def, int mind, int agi) => new()
        {
            MaxHp = new(hp, hp), MaxMp = new(mp, mp), Attack = new(atk, atk), Defense = new(def, def), Mind = new(mind, mind), Agility = new(agi, agi),
        };
        var db = new DatabaseData
        {
            Actors =
            [
                new Actor { Name = "Alex", CriticalRate = 0, Exp = { Base = 15, Increase = 10 }, Parameters = Fixed(100, 30, 40, 20, 30, 20),
                    Skills = [new LearnedSkill { Level = 1, Skill = Fire }, new LearnedSkill { Level = 2, Skill = Heal }] },
                new Actor { Name = "Bo", CriticalRate = 0, Exp = { Base = 15, Increase = 10 }, Parameters = Fixed(80, 50, 20, 10, 40, 12) },
            ],
            Items = [new Item { Name = "Potion", Kind = ItemKind.Medicine, Hp = 50 }],
            Skills =
            [
                new Skill { Name = "Fire", MpCost = 4, Power = 20, MindInfluence = 4 },
                new Skill { Name = "Strike", Power = 5, AttackInfluence = 10 },
                new Skill { Name = "Heal", Kind = SkillKind.Recovery, Target = SkillTarget.Ally, Use = SkillUse.Both, MpCost = 3, Power = 30, MindInfluence = 3, RemoveStates = [Poison] },
                new Skill { Name = "Sting", MpCost = 2, Power = 6, AddStates = [Poison] },
                new Skill { Name = "Drain", Stat = SkillStat.Mp, Power = 10 },
                new Skill { Name = "Nap", Kind = SkillKind.States, HitRate = 60, AddStates = [Sleep] },
                new Skill { Name = "Wave", Target = SkillTarget.AllEnemies, Power = 10, Variance = 2 },
            ],
            States =
            [
                new State { Name = "Poison", HpPerTurn = -10, RecoveryTurns = 2, RecoveryChance = 50, ActorMessage = "{name} is poisoned!", RecoveredMessage = "{name} feels better." },
                new State { Name = "Sleep", Restriction = StateRestriction.CannotAct, DamageRecovery = 100, AfterBattle = true },
                new State { Name = "Weak", AttackPercent = 50 },
                new State { Name = "Guard", DefensePercent = 200, HpPerTurn = 5 },
            ],
            Enemies =
            [
                new Enemy { Name = "Slime", Hp = 50, Mp = 0, Attack = 30, Defense = 8, Mind = 10, Agility = 20, Exp = 10, Gold = 7, DropItem = Potion, DropChance = 50, Actions = [] },
                new Enemy { Name = "Bat", Hp = 30, Attack = 20, Defense = 4, Mind = 4, Agility = 80, Exp = 4, Gold = 3, Actions = [] },
                new Enemy
                {
                    Name = "Snake", Hp = 50, Mp = 10, Attack = 24, Defense = 6, Mind = 6, Agility = 2, Exp = 8, Gold = 5,
                    Actions =
                    [
                        new EnemyAction { Rating = 5 },
                        new EnemyAction { Kind = EnemyActionKind.Skill, Skill = Sting, Condition = EnemyActionCondition.Turns, ConditionA = 2, ConditionB = 3, Rating = 3 },
                        new EnemyAction { Kind = EnemyActionKind.Defend, Condition = EnemyActionCondition.HpBelow, ConditionA = 30, Rating = 2 },
                        new EnemyAction { Kind = EnemyActionKind.Escape, Condition = EnemyActionCondition.Switch, ConditionA = 7, Rating = 10 },
                    ],
                },
            ],
            Troops =
            [
                new Troop { Name = "Slimes", Members = [new TroopMember { Enemy = Slime }, new TroopMember { Enemy = Slime, X = 8 }] },
                new Troop { Name = "Mixed", Members = [new TroopMember { Enemy = Slime }, new TroopMember { Enemy = Bat, X = 8 }] },
                new Troop { Name = "Snake", Members = [new TroopMember { Enemy = Snake }] },
            ],
            StartParty = [1, 2],
        };
        return db;
    }

    private static (BattleModel Battle, GameState State, ScriptedRandom Random) Battle(int troop, int[] values, Action<GameState>? setup = null,
        Func<int, bool>? switchOn = null)
    {
        var state = GameState.NewGame(Db());
        setup?.Invoke(state);
        var random = new ScriptedRandom(values);
        return (new BattleModel(state, troop, random, switchOn), state, random);
    }

    private const int SlimeA = BattleModel.FirstEnemy, SlimeB = BattleModel.FirstEnemy + 1, TheBat = BattleModel.FirstEnemy + 1;

    [Fact]
    public void Random_numbers_follow_the_engine_xorshift()
    {
        var random = new EngineRandom();
        ushort[] expected = [0xD30F, 0xF1A5, 0x1734, 0xFF72, 0x1751, 0x318E, 0x03F5, 0xF009];   // x ^= x << 7; x ^= x >> 9; x ^= x << 8
        Assert.Equal(expected, Enumerable.Range(0, 8).Select(_ => random.Next()));
        Assert.Equal(0, random.Below(1));
        Assert.True(random.Chance(100));
        Assert.False(random.Chance(0));
        Assert.Equal(8, random.Draws);                                   // certain outcomes draw nothing
        Assert.Equal(new EngineRandom(0xF009).Next() % 7, random.Below(7));
        Assert.Equal(9, random.Draws);
    }

    /// <summary>
    /// The engine draws the same numbers: an autorun event stores eight raw random numbers (the
    /// whole range −32768..32767 is the raw number + $8000), one below 7 and one from 10 to 109
    /// into variables. Every raw number is also the generator's state, so each must follow from
    /// the one before; the first must be among the first draws after the reset seed.
    /// </summary>
    [Fact]
    public void Engine_random_numbers_match_the_model_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = StarterGameTests.WithoutGame(InstrumentTests.WithoutAudio(ProjectTemplate.Create(
            Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory("engine-random"), "Random", "Random.rfproj"), "Random")));
        folder.Project.TitleScreen.Skip = true;
        const int Done = 10;
        static SetVariable Draw(int id, int min, int max) =>
            new() { Id = id, Operation = VariableOperation.Set, Operand = new Operand { Kind = OperandKind.Random, Value = min, Max = max } };
        folder.Maps["map001"].Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Draws", X = 1, Y = 1,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Autorun,
                        Commands = [.. Enumerable.Range(1, 8).Select(i => Draw(i, short.MinValue, short.MaxValue)), Draw(9, 0, 6), Draw(10, 10, 109),
                            new SetSwitch { Id = Done }],
                    },
                    new EventPage { Conditions = new EventConditions { Switch = Done } },
                ],
            },
        ];
        folder.Save();
        var result = new RetroForge.Compiler.Build.BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));

        var run = EngineBuildTests.RunScript(toolchain, result, "party_test.lua", $"EXPECTED = {{ done = {Done}, actors = 0 }}\n");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var vars = Convert.FromHexString(run.Output.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("VARS ", StringComparison.Ordinal))[5..]);
        int Variable(int id) => vars[id * 2] | vars[id * 2 + 1] << 8;

        var raw = Enumerable.Range(1, 8).Select(i => (ushort)(Variable(i) ^ 0x8000)).ToList();
        for (var i = 1; i < raw.Count; i++)
        {
            Assert.Equal(new EngineRandom(raw[i - 1]).Next(), raw[i]);
        }
        Assert.Equal(new EngineRandom(raw[^1]).Below(7), Variable(9));
        var nine = new EngineRandom(raw[^1]);
        nine.Next();
        Assert.Equal(10 + nine.Below(100), Variable(10));
        var fromReset = new EngineRandom();
        Assert.Contains(raw[0], Enumerable.Range(0, 64).Select(_ => fromReset.Next()));
    }

    [Fact]
    public void An_attack_hits_by_agility_and_varies_by_20_percent()
    {
        // speeds: Alex, Bo, Slime A, Slime B; Alex hits (roll 10 < 90 %), variance roll 6
        var (battle, _, random) = Battle(1, [0, 0, 0, 0, 10, 6, 99]);
        battle.PlayTurn([ActorCommand.Attack(SlimeA), ActorCommand.Attack(SlimeB)]);

        // damage = 40 / 2 − 8 / 4 = 18, v = 18 × 20 / 100 = 3: 18 − 3 + 6 = 21; Bo misses (roll 99)
        Assert.Equal(["B6", "B4", "B6", "B6", "C90", "B7", "C88"], random.Calls);   // Bo: 90 + (12 − 20) / 4 = 88 %
        Assert.Equal(29, battle[SlimeA].Hp);
        Assert.Equal<BattleEvent>([new Attacks(0), new Damaged(SlimeA, 21), new Attacks(1), new Missed(1, SlimeB)], battle.Events);
    }

    [Fact]
    public void The_hit_chance_stays_within_50_and_100_percent()
    {
        var (battle, _, random) = Battle(2, [0, 0, 0, 0, 99, 99], s => s.Database.Enemies[Bat - 1].Agility = 300);
        battle.PlayTurn([ActorCommand.Attack(TheBat), ActorCommand.Defend]);
        Assert.Contains("C50", random.Calls);                           // 90 + (20 − 300) / 4 = 20 → 50 %
        Assert.Contains(new Missed(0, TheBat), battle.Events);

        var (strong, _, sure) = Battle(1, [0, 0, 0, 0, 0], s => s.Database.Actors[0].Parameters.Agility = new(60, 60));
        strong.PlayTurn([ActorCommand.Attack(SlimeA), ActorCommand.Defend]);
        Assert.DoesNotContain(sure.Calls, c => c.StartsWith('C'));     // 90 + 40 / 4 = 100 %: no draw
    }

    [Fact]
    public void A_critical_hit_doubles_and_defending_halves_the_damage()
    {
        // Alex 10 % critical hits; the slime defends (its only action) although it acts after Alex
        var (battle, _, random) = Battle(3, [5, 0, 3, 3],
            s =>
            {
                s.Database.Actors[0].CriticalRate = 10;
                s.Database.Enemies[Snake - 1].Actions = [new EnemyAction { Kind = EnemyActionKind.Defend }];
                s.Party.Remove(2);
            });
        battle.PlayTurn([ActorCommand.Attack(SlimeA)]);

        // 40 / 2 − 6 / 4 = 19, v = 3: 19 − 3 + 3 = 19, critical × 2 = 38, defending / 2 = 19
        Assert.Equal(["B6", "C94", "C10", "B7"], random.Calls);         // 90 + (20 − 2) / 4 = 94 %
        Assert.Equal<BattleEvent>([new Attacks(0), new CriticalHit(0, SlimeA), new Damaged(SlimeA, 19), new Defends(SlimeA)], battle.Events);
    }

    [Fact]
    public void Skills_follow_their_formulas()
    {
        var (battle, _, random) = Battle(1, []);
        battle.PlayTurn([ActorCommand.UseSkill(Fire, SlimeA), ActorCommand.UseSkill(Strike, SlimeB)]);
        // Fire: 20 + Mind 30 × 4 / 40 − target Mind 10 × 4 / 80 = 23; Strike: 5 + 40 × 10 / 20 − 8 × 10 / 40 = 23
        // (Bo's Attack is 20: 5 + 20 × 10 / 20 − 2 = 13)
        Assert.Equal((27, 37), (battle[SlimeA].Hp, battle[SlimeB].Hp));
        Assert.Equal(26, battle[0].Mp);                                // Fire costs 4 MP
        Assert.DoesNotContain(random.Calls, c => c.StartsWith('C'));   // hit rate 100 %, no variance: no draws

        var (heal, _, _) = Battle(1, [], s => s.Actor(2).Hp = 20);
        heal.PlayTurn([ActorCommand.UseSkill(Heal, 1), ActorCommand.Defend]);
        Assert.Contains(new Recovered(1, 32), heal.Events);             // 30 + 30 × 3 / 40 = 32

        var (drain, _, _) = Battle(3, [], s => s.Party.Remove(2));
        drain.PlayTurn([ActorCommand.UseSkill(Drain, SlimeA)]);
        Assert.Contains(new Damaged(SlimeA, 10, SkillStat.Mp), drain.Events);
        Assert.Equal(0, drain[SlimeA].Mp);                             // the snake had 10 MP

        var (broke, _, _) = Battle(1, [], s => s.Actor(1).Mp = 3);
        broke.PlayTurn([ActorCommand.UseSkill(Fire, SlimeA), ActorCommand.Defend]);
        Assert.Contains(new NoEffect(0), broke.Events);                // not enough MP
        Assert.Equal(50, broke[SlimeA].Hp);
    }

    [Fact]
    public void Skills_for_all_enemies_vary_and_miss_per_target()
    {
        // Wave: power 10, variance 2 (±10 %: v = 1) on both slimes; Nap hits with 60 %
        var (battle, _, random) = Battle(1, [0, 0, 0, 0, 2, 0, 59, 60]);
        battle.PlayTurn([ActorCommand.UseSkill(Wave), ActorCommand.UseSkill(Nap, SlimeA)]);
        Assert.Equal(["B6", "B4", "B6", "B6", "B3", "B3", "C60"], random.Calls);
        Assert.Equal((39, 41), (battle[SlimeA].Hp, battle[SlimeB].Hp)); // 10 − 1 + 2 = 11, 10 − 1 + 0 = 9
        Assert.Contains(new StateAdded(SlimeA, Sleep), battle.Events);
    }

    [Fact]
    public void States_change_parameters_hurt_each_turn_and_wear_off()
    {
        var (battle, _, random) = Battle(3, [0, 0, 0, 0, 0, 0, 0, 0, 10], s => s.Party.Remove(2));
        Assert.Equal(40, battle[0].Value(Parameter.Attack));
        battle[0].States.Add(new BattlerState(Weak));
        Assert.Equal(20, battle[0].Value(Parameter.Attack));            // Weak: 50 %

        battle.PlayTurn([ActorCommand.UseSkill(Sting, SlimeA)]);         // the snake is poisoned
        Assert.Contains(new StateAdded(SlimeA, Poison), battle.Events);
        Assert.Contains(new Damaged(SlimeA, 5), battle.Events);         // end of turn: 50 × 10 / 100
        Assert.DoesNotContain("C50", random.Calls);                     // 1 turn < 2 recovery turns

        battle.PlayTurn([ActorCommand.Defend]);
        Assert.Contains("C50", random.Calls);                           // after 2 turns: 50 % per turn (roll 10)
        Assert.Equal(new StateRemoved(SlimeA, Poison), battle.Events[^1]);

        var (low, _, _) = Battle(3, [], s => s.Party.Remove(2));
        low[SlimeA].Hp = 3;
        low[SlimeA].States.Add(new BattlerState(Poison));
        low.PlayTurn([ActorCommand.Defend]);
        Assert.Equal(1, low[SlimeA].Hp);                                // poison leaves 1 HP
    }

    [Fact]
    public void Sleepers_skip_their_turn_and_wake_up_when_hit()
    {
        var (battle, _, random) = Battle(3, [], s => s.Party.Remove(2));
        battle[SlimeA].States.Add(new BattlerState(Sleep));
        battle.PlayTurn([ActorCommand.Attack(SlimeA)]);
        Assert.Equal(["B6", "C94", "B7"], random.Calls);                // the sleeping snake neither decides nor draws a speed; waking takes no draw (100 %)
        Assert.Contains(new StateRemoved(SlimeA, Sleep), battle.Events); // woken by the hit (100 %)
        Assert.DoesNotContain(battle.Events, e => e is Attacks { User: SlimeA });
    }

    [Fact]
    public void Falling_clears_the_states()
    {
        var (battle, _, _) = Battle(1, []);
        battle[SlimeA].Hp = 5;
        battle[SlimeA].States.Add(new BattlerState(Weak));
        battle.PlayTurn([ActorCommand.UseSkill(Fire, SlimeA), ActorCommand.Defend]);
        Assert.Contains(new Fell(SlimeA), battle.Events);
        Assert.Empty(battle[SlimeA].States);
    }

    [Fact]
    public void Actions_run_by_speed_and_actors_win_ties()
    {
        // speeds: Alex 20 + 0, Bo 12 + 3 = 15, Slime A 20 + 0 (tie with Alex), Slime B 20 + 5 = 25
        var (battle, _, _) = Battle(1, [0, 3, 0, 5], s => s.Database.Enemies[Slime - 1].Actions = [new EnemyAction { Kind = EnemyActionKind.Defend }]);
        battle.PlayTurn([ActorCommand.Defend, ActorCommand.Defend]);
        Assert.Equal<BattleEvent>([new Defends(SlimeB), new Defends(0), new Defends(SlimeA), new Defends(1)], battle.Events);
    }

    [Fact]
    public void Enemies_choose_by_condition_and_rating()
    {
        var (battle, _, random) = Battle(3, [], s => s.Party.Remove(2));
        battle.PlayTurn([ActorCommand.Defend]);                          // turn 1: only the attack is possible
        Assert.DoesNotContain(random.Calls, c => c == "B8");

        var turn2 = Battle(3, [0, 0, 0, 6], s => s.Party.Remove(2));   // turn 1: speed, hit, variance; turn 2: the choice
        turn2.Battle.PlayTurn([ActorCommand.Defend]);                     // turn 1
        turn2.Battle.PlayTurn([ActorCommand.Defend]);                     // turn 2: attack (5) or Sting (3): roll 6 → Sting
        Assert.Contains("B8", turn2.Random.Calls);
        Assert.Contains(new UsesSkill(SlimeA, Sting), turn2.Battle.Events);
        Assert.Equal(8, turn2.Battle[SlimeA].Mp);

        var weak = Battle(3, [6], s => s.Party.Remove(2));
        weak.Battle[SlimeA].Hp = 15;                                     // 30 %: Defend (2) joins the attack (5)
        weak.Battle.PlayTurn([ActorCommand.Defend]);
        Assert.Equal("B7", weak.Random.Calls[0]);
        Assert.Contains(new Defends(SlimeA), weak.Battle.Events);

        var flee = Battle(3, [9], s => s.Party.Remove(2), switchOn: id => id == 7);
        flee.Battle.PlayTurn([ActorCommand.Defend]);                      // switch 7: Escape (10) joins: roll 9 → attack 5 .. escape 10
        Assert.Contains(new RanAway(SlimeA), flee.Battle.Events);
        Assert.Equal(BattleOutcome.Victory, flee.Battle.Outcome);
        flee.Battle.Finish();
        Assert.DoesNotContain(flee.Battle.Events, e => e is GainedExp);  // an enemy that ran away gives nothing

        var empty = Battle(3, [], s => { s.Party.Remove(2); s.Database.Enemies[Snake - 1].Mp = 0; });
        empty.Battle.PlayTurn([ActorCommand.Defend]);
        empty.Battle.PlayTurn([ActorCommand.Defend]);                     // turn 2: Sting needs 2 MP: only the attack
        Assert.DoesNotContain("B8", empty.Random.Calls);
    }

    [Fact]
    public void Escaping_depends_on_agility_and_gets_easier()
    {
        // party Agility (20 + 12) / 2 = 16, slimes 20: 16 × 100 / 36 = 44 %
        var (battle, _, random) = Battle(1, [50, 0, 0, 50, 0]);
        battle.PlayTurn([null, null], escape: true);
        Assert.Equal("C44", random.Calls[0]);
        Assert.Equal(new EscapeFailed(), battle.Events[0]);
        Assert.DoesNotContain(battle.Events, e => e is Attacks { User: < BattleModel.FirstEnemy });   // the actors lost the turn
        battle.PlayTurn([null, null], escape: true);
        Assert.Contains("C59", random.Calls);                           // + 15 % per failure
        Assert.Equal(BattleOutcome.Escaped, battle.Outcome);
        Assert.Equal(new PartyEscaped(), battle.Events[^1]);
    }

    [Fact]
    public void Victory_gives_exp_gold_drops_levels_and_skills()
    {
        var (battle, state, random) = Battle(1, [0, 0, 0, 0, 0, 0, 0, 0, 30, 70], s => s.Actor(2).Hp = 80);
        battle[SlimeA].Hp = battle[SlimeB].Hp = 1;
        battle.PlayTurn([ActorCommand.Attack(SlimeA), ActorCommand.Attack(SlimeA)]);   // Bo's target is gone: Slime B
        Assert.Equal(BattleOutcome.Victory, battle.Outcome);
        Assert.Contains(new Fell(SlimeB), battle.Events);
        battle.Finish();

        Assert.Equal(["C50", "C50"], random.Calls[^2..]);                // drops in troop order: rolls 30 (yes), 70 (no)
        Assert.Equal(14, state.Gold);
        Assert.Equal(1, state.Items[Potion]);
        Assert.Equal((2, 20), (state.Actor(1).Level, state.Actor(1).Exp));  // 20 EXP ≥ 15: level 2
        Assert.Equal<BattleEvent>(
            [new Won(), new GainedExp(20), new FoundGold(14), new FoundItem(Potion), new LevelUp(0, 2), new Learned(0, Heal), new LevelUp(1, 2)],
            battle.Events.SkipWhile(e => e is not Won));
        Assert.Equal([Fire, Heal], state.Actor(1).Skills);
    }

    [Fact]
    public void After_the_battle_fallen_actors_have_1_HP_and_battle_states_end()
    {
        var (battle, state, _) = Battle(1, []);
        battle[1].Hp = 0;
        battle[0].States.Add(new BattlerState(Poison));
        battle[0].States.Add(new BattlerState(Sleep));
        battle[SlimeA].Hp = battle[SlimeB].Hp = 0;
        battle.PlayTurn([ActorCommand.Defend, null]);
        battle.Finish();
        Assert.Equal(1, state.Actor(2).Hp);
        Assert.Equal(0, state.Actor(2).Exp);                             // fallen actors gain no EXP
        Assert.Equal([Poison], state.Actor(1).States);                   // sleep ends after battle
    }

    [Fact]
    public void The_party_loses_when_everybody_falls()
    {
        var (battle, _, _) = Battle(3, [0, 0, 0], s => { s.Party.Remove(2); s.Actor(1).Hp = 1; });
        battle.PlayTurn([ActorCommand.Defend]);
        Assert.Equal(BattleOutcome.Defeat, battle.Outcome);
        battle.Finish();
        Assert.Equal(new Lost(), battle.Events[^1]);
    }

    [Fact]
    public void Items_restore_and_are_used_up()
    {
        var (battle, state, _) = Battle(1, [], s => { s.ChangeItems(Potion, 1); s.Actor(2).Hp = 10; });
        battle.PlayTurn([ActorCommand.UseItem(Potion, 1), ActorCommand.UseItem(Potion, 1)]);
        Assert.Contains(new Recovered(1, 50), battle.Events);
        Assert.Equal(0, state.Items[Potion]);
        Assert.Equal(new NoEffect(1), battle.Events.SkipWhile(e => e is not UsesItem { User: 1 }).ElementAt(1));   // none left
    }

    [Fact]
    public void Enemies_with_the_same_name_get_letters_and_messages_use_the_terms()
    {
        var (battle, _, _) = Battle(1, []);
        Assert.Equal(["Slime A", "Slime B"], battle.Enemies.Select(e => e.Name));
        var mixed = Battle(2, []).Battle;
        Assert.Equal(["Slime", "Bat"], mixed.Enemies.Select(e => e.Name));

        var db = Db();
        string? Text(BattleEvent e) => BattleText.Message(battle, db, e);
        Assert.Equal("Slime A appears!", Text(new Appears(SlimeA)));
        Assert.Equal("Alex attacks!", Text(new Attacks(0)));
        Assert.Equal("Slime B takes 21 damage!", Text(new Damaged(SlimeB, 21)));
        Assert.Equal("Bo loses 4 MP!", Text(new Damaged(1, 4, SkillStat.Mp)));
        Assert.Equal("Alex recovers 32 HP!", Text(new Recovered(0, 32)));
        Assert.Equal("Alex is poisoned!", Text(new StateAdded(0, Poison)));
        Assert.Null(Text(new StateAdded(SlimeA, Sleep)));                // the state has no message
        Assert.Equal("Alex is now Lv 2!", Text(new LevelUp(0, 2)));
        Assert.Equal("Gained 20 EXP.", Text(new GainedExp(20)));
        Assert.Equal("Found 14 G.", Text(new FoundGold(14)));
        Assert.Equal("Alex learns Heal!", Text(new Learned(0, Heal)));
        Assert.Equal("Slime A is defeated!", Text(new Fell(SlimeA)));
    }

    [Fact]
    public void Exp_moves_the_level_like_the_engine()
    {
        var state = GameState.NewGame(Db());
        state.Database.Actors[0].Parameters.MaxHp = new ParameterCurve(100, 1080);    // +20 per level up to 50
        state.Actor(1).Hp = 90;
        Assert.Equal(2, state.ChangeExp(1, 40));                         // 15, then 15 + 25 = 40: level 3
        Assert.Equal((3, 130), (state.Actor(1).Level, state.Actor(1).Hp));   // HP grow with the maximum (+40)
        Assert.Equal(-2, state.ChangeExp(1, -40));
        Assert.Equal((1, 90), (state.Actor(1).Level, state.Actor(1).Hp));
        state.ChangeExp(1, 99_999_999);
        Assert.Equal((50, ExpCurve.MaxTotal), (state.Actor(1).Level, state.Actor(1).Exp));
        Assert.Equal([Fire], state.Actor(1).Skills);                     // a new game knows Fire; EXP alone teaches nothing
    }
}
