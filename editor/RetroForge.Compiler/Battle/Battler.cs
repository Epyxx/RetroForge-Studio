// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>A state on a battler and the turns it has lasted.</summary>
public sealed class BattlerState(int id)
{
    public int Id { get; } = id;

    public int Turns { get; set; }
}

/// <summary>
/// An actor or enemy in a battle. Indexes: actors 0-3 (party order), enemies from
/// <see cref="BattleModel.FirstEnemy"/> (troop order).
/// </summary>
public sealed class Battler
{
    private readonly DatabaseData _db;
    private readonly int[] _base = new int[6];

    internal Battler(DatabaseData db, int index, bool isActor, int id, string name, int hp, int mp, int maxHp, int maxMp,
        IEnumerable<int> parameters, int criticalRate)
    {
        _db = db;
        (Index, IsActor, Id, Name, Hp, Mp, MaxHp, MaxMp, CriticalRate) = (index, isActor, id, name, hp, mp, maxHp, maxMp, criticalRate);
        var values = parameters.ToArray();
        for (var p = (int)Parameter.Attack; p <= (int)Parameter.Agility; p++)
        {
            _base[p] = values[p - (int)Parameter.Attack];
        }
    }

    public int Index { get; }

    public bool IsActor { get; }

    /// <summary>Actor id or enemy id.</summary>
    public int Id { get; }

    public string Name { get; }

    public int Hp { get; set; }

    public int Mp { get; set; }

    public int MaxHp { get; }

    public int MaxMp { get; }

    public int CriticalRate { get; }

    /// <summary>The states in id order.</summary>
    public List<BattlerState> States { get; } = [];

    /// <summary>Defends this turn (damage is halved).</summary>
    public bool Defending { get; set; }

    /// <summary>An enemy that ran away.</summary>
    public bool Escaped { get; set; }

    public bool Down => Hp == 0;

    /// <summary>Still in the fight: not down and not gone.</summary>
    public bool Present => !Down && !Escaped;

    /// <summary>A state keeps it from acting.</summary>
    public bool Restricted => States.Any(s => _db.State(s.Id)?.Restriction == StateRestriction.CannotAct);

    public bool Has(int stateId) => States.Any(s => s.Id == stateId);

    /// <summary>Attack to Agility with the states' percentages applied one after the other (in id order), within 0-999.</summary>
    public int Value(Parameter parameter)
    {
        var value = _base[(int)parameter];
        foreach (var state in States)
        {
            value = value * (_db.State(state.Id)?.Percent(parameter) ?? 100) / 100;
        }
        return Math.Clamp(value, 0, 999);
    }

    /// <summary>Adds a state it does not have yet (keeps the id order); false if it had it.</summary>
    internal bool AddState(int stateId)
    {
        if (Has(stateId))
        {
            return false;
        }
        var at = States.FindIndex(s => s.Id > stateId);
        States.Insert(at < 0 ? States.Count : at, new BattlerState(stateId));
        return true;
    }

    internal bool RemoveState(int stateId) => States.RemoveAll(s => s.Id == stateId) > 0;

    public override string ToString() => $"{Name} ({Hp}/{MaxHp} HP)";
}
